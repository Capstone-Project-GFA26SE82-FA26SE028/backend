# Hủy lập hóa đơn một bàn

## API

```http
POST /api/table-sessions/{tableSessionId}/checkout/{checkoutId}/cancel-bill
Authorization: Bearer <cashier-access-token>
X-Restaurant-Id: <restaurantId>
```

Không cần body hoặc Idempotency-Key mới. `checkoutId` là mã checkout đã lập bill,
lấy từ response chuẩn bị bill hoặc danh sách Bàn & hóa đơn. Thử lại bằng **cùng URL**
nếu mất response hoặc nhận `CancellationPending`. Không gọi endpoint hủy checkout cũ.

Chỉ thu ngân được phân công đúng nhà hàng, đang đứng ca hoạt động tại quầy của checkout,
được hủy lập bill một bàn. Bill thuộc hóa đơn chung phải dùng API hủy hóa đơn chung hiện có.

HTTP 200 khi hoàn tất:

```json
{
  "statusCode": 200,
  "isSuccess": true,
  "message": "Thành công.",
  "result": {
    "checkoutId": "f2e3b516-b623-490b-a5b5-facfa9439491",
    "tableSessionId": "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
    "billId": "068455f1-8657-419c-9e92-e7f02145b884",
    "status": "Cancelled",
    "billStatus": "Cancelled",
    "checkoutStatus": "Released",
    "orderingReopened": true,
    "canPreview": true,
    "canCreateJointBill": true
  }
}
```

Bill cũ và các dòng món, số tiền, phiếu in, lịch sử giao dịch vẫn được giữ để đối soát.
Chỉ chuyển bill sang `Cancelled`, hủy các lượt voucher còn `Reserved`, trả giữ điểm,
giải phóng checkout và khóa gọi món. Không đổi đơn, số lượng món, bàn phục vụ,
trạng thái bếp/phục vụ hoặc đóng phiên bàn.

Gửi lại URL sau khi thành công không hủy lại khóa của bill mới. Nếu phiên đã được lập bill
khác trong lúc đó, vẫn trả trạng thái hủy của bill cũ nhưng `canPreview` và
`canCreateJointBill` là false. Các cờ là ảnh chụp lúc đọc, API lập bill vẫn kiểm tra lại đồng thời.

## PayOS và bước khôi phục

Backend kiểm tra quyền và khóa phiên/bill trước khi xét giao dịch. Nếu có PayOS đang mở,
backend tự gọi xác minh/hủy, sau đó khóa và đọc lại trạng thái đã lưu:

- Đã xác minh QR đóng và chưa nhận tiền: tiếp tục hủy bill.
- Đã nhận tiền trước hoặc trong lúc hủy QR: giữ kết quả thanh toán; trả `AlreadyPaid`.
- Không xác minh được, giao dịch đang xử lý, nhiều giao dịch chưa rõ hoặc cần đối soát:
  trả `PendingReconciliation`. Không coi timeout là chưa nhận tiền.

Các thao tác thu tiền, tạo QR và hủy lập sử dụng khóa phiên/bill hiện có để không cùng
chốt thành công. Không thu tiền trên bill đã `Cancelled`.

Hủy bill gồm nhiều dịch vụ nên có trạng thái khôi phục bền vững:

| Trạng thái | Bill | Checkout | FE |
| --- | --- | --- | --- |
| Chưa bắt đầu hủy | `Unpaid` | `Prepared` / `Presented` | Có thể yêu cầu hủy lập |
| Đang hoàn tất hủy | `Cancelled` | `ReleasePending`, chưa có `ReleasedAt` | Chưa trở về tạm tính; thử lại cùng URL |
| Hủy hoàn tất | `Cancelled` | `Released`, có `ReleasedAt` | Tải lại danh sách bàn và tạm tính |
| Đã nhận tiền | `Paid` hoặc có chứng cứ nhận tiền | Không giải phóng để lập lại | Chặn hủy, tải lại kết quả thanh toán |

Nếu Customer hoặc Ordering lỗi sau khi bill đã được đánh dấu hủy, giữ reservation của
Billing cho đến khi các bước trả giữ điểm và mở khóa Ordering hoàn tất. API trả HTTP 503,
`result.status = "CancellationPending"`. Không tự tạo bill mới khi gặp trạng thái này.

## Mã lỗi

Response lỗi dùng envelope hiện có. Mã nghiệp vụ nằm ở **`result.status`**,
HTTP status nằm ở `statusCode`. Không phân nhánh theo chuỗi thông báo.

```json
{
  "statusCode": 409,
  "isSuccess": false,
  "message": "Chờ đối soát PayOS. Chưa thể hủy lập hóa đơn.",
  "result": { "status": "PendingReconciliation", "amount": null }
}
```

| HTTP | `result.status` | Xử lý FE |
| --- | --- | --- |
| 409 | `AlreadyPaid` | Không hủy; tải lại bill/kết quả thanh toán |
| 409 | `PendingReconciliation` | Hiển thị chờ đối soát; không trở về tạm tính |
| 409 | `PendingCashHandover` | Có tiền mặt chờ bàn giao, chưa được hủy lập |
| 409 | `CollectionReserved` | Hủy phiếu trả hộ/gộp chưa thu trước |
| 409 | `JointBillReserved` | Dùng API hủy hóa đơn chung |
| 409 | `BillNotPrepared` | Checkout chưa có bill được lập |
| 409 | `InvalidBillSnapshot` | Bill không thuộc riêng phiên này; tải lại dữ liệu |
| 409 | `ConcurrentChange` | Dữ liệu thay đổi đồng thời; tải lại rồi thử lại |
| 503 | `CancellationPending` | Bill đang hủy; thử lại cùng checkout ID |
| 401 / 403 | Có thể không có mã nghiệp vụ | Đăng nhập/kiểm tra nhà hàng, quầy và ca đang đứng |
| 404 | Có thể không có mã nghiệp vụ | Không tìm thấy checkout/bill trong phạm vi được phép |

Lỗi xác thực hoặc validation khác có thể không có `result.status`; FE vẫn xử lý theo HTTP status.

## Luồng T01 trả luôn T02

1. T01 có bill `Unpaid`, checkout `Prepared` hoặc `Presented`: hiện nút **Hủy lập hóa đơn**
   cho thu ngân đúng quầy/ca. Nút là yêu cầu kiểm tra, không đảm bảo chắc chắn hủy được QR.
2. Gọi API trên; nếu có QR không cần gọi hủy QR thủ công.
3. Chỉ khi HTTP 200 và `orderingReopened = true`, tải lại danh sách bàn. Nếu `canPreview = true`,
   mở lại Tạm tính cho T01. Không áp response cũ lên một bill mới đã được mở sau đó.
4. Chọn T01 + T02, gọi `POST /api/restaurants/{restaurantId}/joint-bills/preview`.
   Kiểm tra lại SĐT và voucher; không tự chuyển lựa chọn voucher từ bill cũ vào bill mới.
5. Gọi API lập hóa đơn chung bằng previewToken mới và Idempotency-Key mới.
   Nếu nguồn thay đổi, vẫn xử lý `PreviewChanged` như hiện tại.

**Thu hồi phiếu** tiếp tục dùng `POST .../checkout/{checkoutId}/recall`: giữ nguyên bill,
giữ phiên/món đã khóa để sửa và in lại. Không dùng Thu hồi để thêm/bỏ bàn.
**Hủy lập hóa đơn** kết thúc bill cũ để lập bill mới; không dùng cho bill đã thu tiền.

## Realtime

Dùng lại `/api/hubs/restaurant-staff`, sự kiện `CashierUpdated`, tự đăng ký nhóm nhà hàng
từ access token thu ngân. Payload bổ sung scope `billing`:

```json
{
  "eventId": "2bb46b80-7a12-4029-8b4b-77e4fa452c97",
  "restaurantId": "20000000-0000-0000-0000-000000000001",
  "scope": "billing",
  "action": "bill_cancelled",
  "billId": "068455f1-8657-419c-9e92-e7f02145b884",
  "jointBillId": null,
  "tableSessionId": "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
  "tableSessionIds": ["20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c"],
  "status": "Cancelled",
  "occurredAt": "2026-12-08T08:00:00+00:00"
}
```

`bill_cancelling` / `Cancelling`: đang hoàn tất giải phóng, chưa tách về tạm tính.
`bill_cancelled` / `Cancelled`: đã giải phóng thành công. Cả hai được ghi cùng giao dịch
và chỉ phát sau commit. FE tải lại bàn và bill đang mở, không tự suy ra trạng thái mới từ
thứ tự nhận sự kiện. Khử trùng theo eventId và tải lại sau reconnect như contract realtime hiện có.

Không cần thay đổi schema. Các HTTP route và protobuf RPC cũ giữ nguyên; bổ sung RPC
`BillCheckoutGrpc.CancelBill` và trường `can_preview` vào `BillCheckoutInfo`.
