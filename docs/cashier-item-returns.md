# Bỏ món tính nhầm và trả món chưa dùng tại Tạm tính

Áp dụng cho một bàn hoặc nhiều bàn qua API `joint-bills`. Một bàn gửi một phiên duy nhất. Không đổi API hóa đơn một bàn cũ; nếu đã lập bằng luồng cũ, Hủy lập trước rồi dùng Tạm tính dưới đây.

Thu ngân đang mở đúng ca và được phân công tại nhà hàng được bỏ/trả số lượng. Không cần quản lý bật quyền trả theo món; không yêu cầu chọn lô. Giữ lịch sử đơn, tác vụ bếp và bill cũ; “bỏ món” ở đây là bỏ phần tính tiền, không xóa bản ghi đơn hoặc tự phục hồi nguyên liệu đã chế biến.

## Tạm tính và lập hóa đơn

`POST /api/restaurants/{restaurantId}/joint-bills/preview`

```json
{
  "primarySessionId": "<session UUID>",
  "tableSessionIds": ["<session UUID>"],
  "cashShiftId": "<cash shift UUID>",
  "returns": [
    {
      "orderItemId": "<order item UUID>",
      "quantity": 2,
      "kind": "Unused",
      "reason": "Khách trả 2 lon"
    }
  ]
}
```

- `kind: "Unused"` (mặc định): nhân viên đã kiểm tra và nhận lại hàng; backend ghi nhập lại từ phân bổ xuất kho lịch sử có thể xác minh. FE không chọn lô hay gửi nguyên liệu/giá vốn.
- `kind: "NotServed"`: ghi dư, quên mang ra hoặc miễn thu phần chưa phục vụ. Giảm tiền, không tự biến món đã chế biến thành nguyên liệu; giữ chi phí đã tiêu hao. Món chưa xuất kho không phát sinh nhập kho.
- `reason` tùy chọn, tối đa 1.000 ký tự. `quantity` là số nguyên không âm, không vượt số còn tính tiền sau hủy món; mỗi `orderItemId` xuất hiện một lần. Gửi `0` hoặc bỏ dòng khỏi `returns` để bỏ lựa chọn trả tại Tạm tính.
- Gửi **toàn bộ danh sách** số lượng trả mong muốn mỗi lần xem lại. Không cộng dồn theo lần gọi.
- Tạm tính không lưu bill, không khóa món và không ghi kho. `phoneNumber`, `confirmLoyaltyCustomer`, `voucherCode` dùng như contract hiện tại. Giảm giá, VAT, phí và tổng tính lại từ số lượng thực thu.

`preview.items[]` giữ `quantity` là số lượng nguồn; thêm `returnedQuantity`, `billableQuantity`, `maxReturnQuantity`, `returnReason`. Ví dụ `10 / 2 / 8 / 10`. `billableLineTotal` tính theo 8. `preview.bill.items[].quantity` là 8 để in và thu tiền; `item.orderedQuantity`, `item.returnedQuantity`, `item.returnKind`, `item.returnReason` giữ bằng chứng nguồn.

Lập bằng `POST /api/restaurants/{restaurantId}/joint-bills`, header `Idempotency-Key: <UUID>`, body giống Tạm tính và thêm `previewToken` mới nhất. Gửi lại cùng khóa và nội dung không tạo bill/nhập kho lần hai. Khóa cũ với số lượng trả khác trả `409 IdempotencyConflict`. Nguồn thay đổi trả `409 PreviewChanged` và tạm tính mới; thu ngân xem lại rồi xác nhận với khóa mới. Không lập bill thu tiền nếu toàn bộ số lượng bị bỏ/trả (`NoBillableItems`); không tạo giao dịch PayOS 0 đồng.

Sau khi lập, số lượng được khóa. `canEditReturns` chỉ `true` tại Tạm tính; `returnStatus` lần lượt là `Draft`, `Pending`, `Committed`, `ReversalPending`, `Voided` (hoặc `None` khi không có trả món). Phiếu in, thu tiền mặt, PayOS và tích điểm dùng tổng mới, theo luồng hiện có.

`item.stockReturnStatus`: `NotCommitted` tại Tạm tính; `Restocked` khi đã ghi kho; `NotApplicable` cho `NotServed`; `NotRestocked` nếu thiếu bằng chứng xuất kho/giá vốn lịch sử. Trường hợp cuối vẫn cho giảm tiền, không bịa số nhập hoặc lấy công thức hiện tại để ghi kho. Kho đối soát riêng nếu cần. Giá vốn chỉ giảm phần đã thực sự ghi nhập lại.

Backend chỉ nhập lại theo các lượt chế biến hiện tại của dòng món, không nhập lại phần đã tiêu hao cho lượt làm hỏng/làm lại cũ. Nguồn này được kiểm tra lại sau khi khóa phiên; nếu vừa thay đổi thì trả tạm tính mới. Bếp không làm lại món khi phiên đã khóa thanh toán; cần hủy lập trước.

## Thu hồi và hủy lập

- `POST /api/restaurants/{restaurantId}/joint-bills/{id}/recall`: giữ nguyên bill, bàn, món và số lượng trả. Dùng để sửa ưu đãi/in lại theo luồng hiện có.
- Muốn sửa số lượng trả: `POST /api/restaurants/{restaurantId}/joint-bills/{id}/cancel`. Backend xác minh/chặn hoặc vô hiệu hóa PayOS theo luồng hủy hiện có, lưu bill `Cancelled`, hoàn tác bút toán trả và trả lượt voucher. Chỉ giải phóng phiên khi hoàn tác thành công. FE trở về Tạm tính khi trạng thái `Cancelled`; chọn lại số lượng, lấy token mới, lập bằng khóa mới.
- Nếu kho chưa hoàn tác được (kể cả hàng nhập lại đã xuất cho nghiệp vụ khác), giữ `Cancelling`/`ReversalPending`; chưa cho lập bill mới trên các phiên đó. Thử lại chính URL hủy; không đổi sang Thu hồi để vượt khóa. Bill cũ và cả hai chiều bút toán còn trong lịch sử.
- Hủy trước khi một lời gọi kho chậm hoàn tất cũng để lại dấu hủy tại kho, chặn lời gọi cũ cộng kho muộn.

## Mã lỗi cho FE

Giữ envelope Billing hiện tại: với lỗi nghiệp vụ, đọc mã tại `result.status` (ví dụ `InvalidItemReturn`), còn `message` là thông báo. Riêng phản hồi trả lại tạm tính mới có `result.code = "PreviewChanged"`, `result.status = "PreviewChanged"` và `result.preview`. FE có thể đọc `result.code ?? result.status` khi `isSuccess === false`; không suy trạng thái hóa đơn từ HTTP lỗi.

JSON sai kiểu (ví dụ số lẻ cho `quantity` hoặc UUID sai định dạng) có thể bị Gateway trả HTTP 400 theo validation trước khi gọi Billing. Khi không có mã Billing, FE hiển thị lỗi validation/HTTP tương ứng.

| HTTP / code | Xử lý |
| --- | --- |
| 400 `InvalidItemReturn` | Sửa danh sách trả: mã món, dòng trùng, số nguyên không âm, loại hoặc lý do. |
| 409 `ReturnItemUnavailable` | Món không thuộc phần đã xác nhận của nhóm phiên; tải lại Tạm tính. |
| 409 `ReturnQuantityExceeded` | Số lượng còn lại đã thay đổi hoặc nhập vượt; tải lại và sửa. |
| 409 `NoBillableItems` | Không còn món để lập hóa đơn thu tiền. |
| 409 `PreviewChanged` | Hiện tạm tính mới để xác nhận lại. |
| 409 `IdempotencyConflict` | Khóa đã dùng với nội dung khác; không tự gửi lại khóa đó với số lượng sửa. |
| 409 `BillItemsLocked` | Phải Hủy lập trước khi đổi số lượng; Thu hồi không mở khóa. |
| 503 `ItemReturnPending` | Đang chuẩn bị; thử lại yêu cầu lập với cùng khóa/nội dung hoặc hủy. |
| 503 `ReturnReversalPending` | Chưa hoàn tác kho; giữ màn đang hủy, thử lại thao tác hủy. |
| 409 `AlreadyPaid`, `PaymentInProgress`, `PendingReconciliation` | Dùng trạng thái/lý do PayOS hiện có; không mở sửa hoặc lập lại. |
| 403 `CashShiftRequired` | Thu ngân phải có ca hợp lệ trong nhà hàng. |

Sự kiện hóa đơn và phiên bàn dùng lại `CashierUpdated` tại `/api/hubs/restaurant-staff`; FE tải lại chi tiết theo sự kiện. Lịch sử kho nhận thêm `BillItemReturn` và `ReverseBillItemReturn`, không thay quy tắc FIFO.

Kiểm tra HTTP + SQL thực tế: tạo môi trường cô lập bằng `scripts/Test-DemoSeed.ps1 -KeepEnvironment -SkipJointBills`, sau đó chạy `scripts/Test-ItemReturns.ps1 -ReuseProject <project trong results.json>`. Script từ chối thao tác SQL ngoài project demo cô lập.
