# Hóa đơn chung cho nhiều phiên bàn

Realtime và cách tải lại tạm tính: [Contract Bàn & hóa đơn](cashier-realtime.md).

## Phạm vi

Chọn các **phiên phục vụ**, không chuyển món giữa bàn, không gộp phiên phục vụ. Một hóa đơn Bill chứa các BillLine có TableSessionRef và OriginalTableRef gốc. Một Payment và một khoản thu quỹ tiền mặt khi thu thành công. Điểm được quyết toán theo BillId duy nhất. Sau khi xác minh thu đủ tiền, backend tự đóng mọi phiên của hóa đơn chung và giải phóng bàn. Nếu đóng phiên lỗi, bill vẫn Paid và backend tự thử lại phần chưa hoàn tất; không cần waiter kết thúc thủ công.

Các API cũ cho hóa đơn một bàn và chuyển/gộp bàn phục vụ được giữ nguyên. API payment-collections cũ vẫn phục vụ trả hộ/phân bổ giữa nhiều hóa đơn; không dùng để thu thêm một hóa đơn chung mới.

## Header và quy ước

Tất cả API yêu cầu `Authorization: Bearer <staff-token>`. Gửi `X-Restaurant-Id` trùng restaurantId trong URL. Chỉ thu ngân được phân công và đang mở đúng ca của hóa đơn được thao tác.

Envelope: `statusCode`, `isSuccess`, `message`, `result`. Dữ liệu dưới đây nằm trong `result`. Không dùng số tiền FE tự cộng để thu tiền. Tiền VND, tổng phải trả làm tròn đến đồng theo quy tắc Billing hiện có; VAT/phí và phân bổ dòng giữ số lẻ nội bộ.

## 1. Xem tạm tính

`POST /api/restaurants/{restaurantId}/joint-bills/preview`

```json
{
  "primarySessionId": "<phiên T06>",
  "tableSessionIds": ["<phiên T06>", "<phiên T03>"],
  "cashShiftId": "<ca đang mở>",
  "phoneNumber": null,
  "confirmLoyaltyCustomer": false,
  "voucherCode": null
}
```

Từ 1 đến 20 phiên khác nhau. `primarySessionId` luôn được tính kể cả khi không lặp lại trong mảng. Nếu nhiều thẻ bàn cùng chỉ một sessionId (do waiter gộp bàn), gửi cùng sessionId; BE tự bỏ trùng. Không gửi tableId thay sessionId. Danh sách `tables` trong mỗi phiên giữ các bàn vật lý đang thuộc phiên đó.

Không tạo Bill, BillCheckout hoặc khóa gọi món. Có thể thay danh sách bàn rồi gọi lại. Số điện thoại đầy đủ được xác thực/tra hoặc tạo hồ sơ Customer tại đúng nhà hàng; không đặt trước điểm hoặc voucher ở bước này.

Response chính:

```json
{
  "httpStatus": 200,
  "code": null,
  "jointBillId": null,
  "checkoutId": null,
  "billId": null,
  "status": "Preview",
  "preview": {
    "restaurantId": "<id>",
    "previewToken": "<hash BE tính>",
    "customerRef": null,
    "requiresCustomerConfirmation": false,
    "sessionCustomerRefs": [],
    "sessions": [
      {
        "tableSessionId": "<phiên T06>",
        "tables": [{"tableId":"<id>","tableCode":"T06","areaId":"<id>","areaName":"Sảnh"}],
        "customerRef": null,
        "subTotal": 100000,
        "discountAmount": 0,
        "vatAmount": 10000,
        "serviceAmount": 0,
        "totalAmount": 110000,
        "items": []
      }
    ],
    "bill": {
      "items": [],
      "subTotal": 100000,
      "discountAmount": 0,
      "vatRateSnapshot": 0.1,
      "serviceRateSnapshot": 0,
      "vatAmount": 10000,
      "serviceAmount": 0,
      "roundingAdjustment": 0,
      "totalAmount": 110000,
      "currency": "VND"
    }
  },
  "canPrint": false,
  "canPay": false,
  "canRecall": false,
  "canCancel": false
}
```

Ví dụ số tiền trên chỉ minh họa cấu trúc của một phiên. Response thực tế trả đủ các phiên đã chọn và BillDTO đầy đủ.

`preview.bill.items` xếp món phiên chính trước, rồi các phiên chọn thêm. Mỗi dòng giữ `tableSessionRef`, `originalTableRef`, `sourceTableCode`, `orderItemRef`, tên món/options, quantity, đơn giá, lineTotal, trạng thái trong `item.status`. `preview.sessions[].items` là các dòng nguồn cùng trạng thái phục vụ. FE nối bảng bằng `preview.bill.items`, hiển thị `sourceTableCode`; không đổi bàn giao món.

`preview.sessions` có tiền từng phiên sau phân bổ. Phần chênh lệch làm tròn tổng hóa đơn được đưa vào phiên cuối để tổng tiền các phiên khớp đúng Bill.totalAmount.

## 2. Lập hóa đơn chung

`POST /api/restaurants/{restaurantId}/joint-bills`

Header `Idempotency-Key: <UUID>` bắt buộc. Body như preview, thêm `previewToken` của lần xem gần nhất. Dùng lại **cùng key, cùng body** khi mạng lỗi; không sinh key mới khi chưa biết kết quả.

BE kiểm tra lại phạm vi, ca, các phiên, đơn chờ xác nhận, nguồn món, tiền, khách và voucher. Khi thay đổi: **HTTP 409**, `isSuccess: false`, `result.code: "PreviewChanged"`, có `result.preview` mới. FE thay bảng và tổng bằng preview mới, yêu cầu thu ngân xem lại; lần xác nhận mới dùng key mới và token mới.

Khi thành công, `status: "Prepared"`, có `jointBillId`, `billId`, `checkoutId` và BillDTO. Lưu cả ba ID theo response; không tự suy ra quan hệ giữa chúng. Danh sách phiên và món đã cố định. Dữ liệu hóa đơn và các đặt chỗ Billing được ghi theo nhóm trong giao dịch; Ordering khóa cả nhóm trong một giao dịch riêng.

Mất kết nối giữa hai dịch vụ có thể để trạng thái `Preparing` hoặc `Cancelling`. Đây là trạng thái cần tiếp tục, không phải một hóa đơn đã thu tiền. Gọi lại cùng yêu cầu hoặc tiếp tục hủy theo jointBillId; không tự mở gọi món khi chưa được BE xác nhận.

`GET /api/restaurants/{restaurantId}/joint-bills/{jointBillId}` lấy trạng thái và dữ liệu hiện tại, gồm thay đổi voucher/SĐT sau khi lập.

### Danh sách Thu ngân sau khi tải lại trang

`GET /api/restaurants/{restaurantId}/payment-requests/incoming` và `/paid` được bổ sung `jointBillId` và `tableSessionIds` trên từng dòng. Một nhóm trả đúng một dòng, `tables` chứa đủ các bàn, totalAmount chỉ tính một lần. Nếu jointBillId có giá trị, FE mở GET joint-bills/{id}, không gọi prepare-at-counter riêng cho từng bàn. Lọc tên bàn/khu vực trước phân trang vẫn xét cả các bàn thành viên. Sau Cancelled, nhóm biến mất khỏi danh sách incoming; các phiên vẫn có thể mở riêng qua danh sách bàn của Restaurant.

## 3. Số nhận điểm và voucher

Trên tạm tính: gửi `phoneNumber` đầy đủ 10 chữ số, bắt đầu 0. Mã bàn 3 chữ số không phải số nhận điểm. Nếu các phiên có nhiều CustomerRef khác nhau, preview báo `requiresCustomerConfirmation`; thu ngân chọn một số và gửi `confirmLoyaltyCustomer: true` khi lập. Không tự chọn số của phiên đầu.

Một khách đã gắn ở các phiên có thể được giữ làm khách nhận điểm. Phần ưu đãi hạng được tính từ hồ sơ tại đúng nhà hàng. Chỉ cộng điểm sau xác minh thanh toán thành công, theo một BillId, không cộng theo từng bàn.

Trước khi in, dùng API hiện có:

- `POST /api/bills/{billId}/customer` body `{"phoneNumber":"0901234567"}` hoặc customerId.
- `POST /api/bills/{billId}/voucher` body `{"voucherCode":"SAVE"}`.
- `DELETE /api/bills/{billId}/voucher/{voucherId}` bỏ voucher.
- Sau cập nhật, GET lại joint-bill để lấy đủ bảng bàn/món và tổng mới.

Voucher áp lên phần món hợp lệ chưa bị hủy của hóa đơn chung, theo phạm vi và quy tắc voucher hiện tại. Tạm tính chỉ kiểm tra; khi lập mới đặt lượt voucher và kiểm tra lại giới hạn trong transaction. Không áp một voucher riêng lặp lại cho từng bàn.

Sau khi in, thay đổi tiền bị chặn bằng `RecallRequired`. Riêng gắn số nhận điểm không đổi tiền được phép cả khi QR đang mở; BE không tự áp thêm ưu đãi hạng sau khi in. Đổi khách đang có giảm theo hạng/đổi điểm cần thu hồi trước vì có thể ảnh hưởng tiền.

## 4. In phiếu, tiền mặt và VietQR

`POST /api/restaurants/{restaurantId}/joint-bills/{id}/print` không có body.

API ghi nhận phát hành phiếu và trả dữ liệu cho FE in; BE không điều khiển máy in. Với chuyển khoản, tạo PayOS QR trước khi gọi print để FE đưa đúng QR vào phiếu:

`POST /api/bills/{billId}/payments/payos`

Header `Idempotency-Key: <UUID riêng cho lần thanh toán>`.

```json
{"checkoutId":"<checkoutId>","cashShiftId":"<ca>"}
```

Dùng QR/checkoutUrl trong response PayOS; API joint-bill không tự tạo hình QR. Trạng thái Prepared cho phép tạo QR để in. Chỉ backend xác minh PayOS mới đánh dấu Paid; không đánh dấu Paid từ URL return/cancel của trình duyệt.

Thu tiền mặt sau khi phát hành phiếu:

`POST /api/bills/{billId}/payments/cash`

Header `Idempotency-Key: <UUID riêng cho khoản tiền mặt>`.

```json
{"checkoutId":"<checkoutId>","cashShiftId":"<ca>","cashReceived":500000}
```

Response giữ contract PaymentDTO hiện có, có amount, cashReceived, changeAmount. Thiếu tiền trả `InsufficientCash` và số còn thiếu; chưa chốt tiền. Hóa đơn chung có thể thu tiền mặt không tạo QR trước. Nếu đã tạo QR, BE tự xác minh/hủy nó trước khi chốt tiền mặt. Nếu PayOS đã nhận tiền, trả `CashReturnRequired` để thu ngân trả lại tiền mặt. Chưa xác minh được trả `PendingReconciliation`.

Sau Paid: một Payment/CashMovement cho tổng thu, toàn bộ BillCheckout liên quan được cập nhật Paid trong cùng transaction Billing. Waiter vẫn kết thúc từng phiên riêng. Không cho sửa tiền, thu hồi hoặc hủy. Có thể lấy dữ liệu hóa đơn đã thu để in lại.

## 5. Thu hồi phiếu tính tiền

`POST /api/restaurants/{restaurantId}/joint-bills/{id}/recall`, không body.

BE xác minh và đóng QR đang mở; chỉ cho sửa khi không nhận tiền và mọi giao dịch không còn xử lý. Trả Prepared, giữ nguyên billId, jointBillId, danh sách phiên và món. Sau thay đổi voucher/ưu đãi, tạo PayOS bằng key mới nếu dùng chuyển khoản, rồi print lại. Không dùng lại QR cũ dù khách còn giữ phiếu cũ.

## 6. Hủy lập hóa đơn để đổi nhóm bàn

`POST /api/restaurants/{restaurantId}/joint-bills/{id}/cancel`, không body. Thử lại cùng URL nếu mạng lỗi.

BE tự xác minh/đóng QR, chặn nếu đã thu hoặc chưa đối soát được. Hóa đơn cũ chuyển Cancelled và giữ đầy đủ dòng món để truy vết; các checkout chuyển Released sau khi Ordering xác nhận mở lại cả nhóm. Voucher chưa dùng được giải phóng. Không xóa đơn/món hoặc thay trạng thái phục vụ.

Chỉ khi nhận `status: "Cancelled"`, FE tách lại thẻ theo phiên hiện có. Bàn đã chung một phiên do waiter gộp vẫn chung phiên, không bị API này tách phục vụ. Xem tạm tính mới, rồi lập hóa đơn mới bằng key mới; không sửa danh sách bàn trên hóa đơn cũ.

## Trạng thái và lỗi cho FE

| Trạng thái | Ý nghĩa / thao tác |
|---|---|
| Preview | Chọn thêm/bỏ phiên, đổi số/voucher, chưa khóa gọi món |
| Preparing | Lập nhóm chưa hoàn tất; thử lại cùng key hoặc hủy |
| Prepared | Đã lập; chỉnh ưu đãi/SĐT, tạo QR, phát hành phiếu |
| Printed | Đã phát hành; thu tiền, gắn SĐT không đổi tiền, thu hồi hoặc hủy |
| Paid | Đã xác minh thu; lấy phiếu, không sửa/thu hồi/hủy |
| Cancelling | Đang xác nhận mở lại nhóm; tiếp tục cancel, chưa tách thẻ |
| Cancelled | Hóa đơn cũ hủy; được lập hóa đơn mới cho các phiên |

Dùng `canPrint`, `canPay`, `canRecall`, `canCancel` để hiển thị thao tác; BE vẫn kiểm tra lại khi nhận lệnh. Các cờ không đảm bảo lần gọi sau thành công nếu có webhook hoặc thu ngân khác vừa thao tác.

| HTTP / code | Xử lý |
|---|---|
| 400 InvalidJointBillRequest / InvalidLoyaltyPhone | Sửa dữ liệu; mã bàn 3 số không nhận điểm |
| 401 / 403 CashShiftRequired | Đăng nhập/kiểm tra phân công và ca thu ngân |
| 409 PreviewChanged | Hiển thị preview mới, thu ngân xem lại rồi xác nhận bằng key mới |
| 409 LoyaltyConfirmationRequired | Chọn và xác nhận một SĐT nhận điểm |
| 409 SessionReserved / JointBillReserved | Tiếp tục hóa đơn hiện có, không lập trùng |
| 409 PendingOrders | Xử lý các đơn chờ xác nhận trước khi lập |
| 409 RecallRequired | Thu hồi phiếu trước khi đổi tiền |
| 409 AlreadyPaid | Lấy lại trạng thái; không hủy hoặc sửa |
| 409 PendingReconciliation | Khóa xác nhận tiền mặt/thay đổi; gọi đối soát PayOS hiện có rồi tải lại |
| 409 CashReturnRequired | PayOS đã nhận tiền, trả lại tiền mặt |
| 409 InsufficientCash | Hiển thị số còn thiếu, chưa ghi nhận thu |
| 409 IdempotencyConflict | Key đã dùng với body khác; kiểm tra kết quả cũ |
| 409 ConcurrentChange / JointBillBusy | Tải lại và thử lại cùng key, không tạo khoản thu mới |
| 503 JointBillPending / 504 | Chưa biết kết quả liên dịch vụ; GET trạng thái/thử lại cùng key |

Lỗi nghiệp vụ thông thường ở `result.status` theo envelope Billing hiện tại. Riêng PreviewChanged trả đầy đủ `result.code` và `result.preview`. `result.code: PaymentInProgress` ở GET báo có giao dịch đang mở; không đồng nghĩa đã thanh toán.

## Triển khai

Chạy upgrade `BillingJointBill.sql` qua db-init của bộ Compose đang dùng, rồi build/recreate Billing, Ordering và Gateway cùng phiên bản. Không reset DB/volume. SQL upgrade dùng cột NULL cho dữ liệu cũ, không sửa hóa đơn lịch sử. Cần triển khai cả ba dịch vụ vì có RPC nhóm phiên mới.

## Kiểm thử tự động

- `dotnet test Backend.sln -c Release`: gồm kiểm thử Gateway, Billing, Ordering và tương thích cũ.
- `pwsh ./scripts/Test-JointBillConcurrency.ps1`: SQL Server riêng, kiểm tra cùng key tạo một hóa đơn, hai nhóm tranh phiên, và thu tiền mặt đua với hủy.
- `pwsh ./scripts/Test-DemoSeed.ps1`: dựng môi trường riêng, xác minh dữ liệu/report/inventory rồi chạy `Test-JointBills.ps1` qua API Gateway thật. Script con kiểm tra in/thu hồi/voucher/hủy/lập lại/thu tiền và đúng một lần cộng điểm.
- `Test-UnicodeDockerBootstrap.ps1 -VerifyEf` và `Test-RestaurantReports.ps1` giữ các kiểm tra CI hiện hành.

Các ca PayOS dùng provider mô phỏng có kiểm soát cho trạng thái pending/không xác minh được/đã nhận tiền. Kiểm tra này không thay thế nghiệm thu chuyển khoản thật với tài khoản PayOS của nhà hàng. API print trả dữ liệu và ghi nhận phát hành; máy in vật lý cần FE tích hợp và nghiệm thu riêng.

Bill m?t b?n ?? l?p c?n [H?y l?p h?a ??n](single-bill-cancellation.md) tr??c khi th?m v?o nh?m b?n m?i.
