# Realtime Bàn & hóa đơn cho Thu ngân

## Kết nối và phạm vi nhà hàng

Dùng hub hiện có **`/api/hubs/restaurant-staff`**, sự kiện **`CashierUpdated`**.
Không có thao tác `JoinRestaurant` từ client. Hub xác thực access token bằng Identity,
kiểm tra tài khoản còn hoạt động và tự đưa kết nối vào nhóm nhà hàng đang gán cho tài khoản.
Tham số `restaurantId` hoặc header do client gửi không thay đổi nhóm này.
Tài khoản không có nhà hàng hợp lệ bị ngắt kết nối.

```ts
const connection = new signalR.HubConnectionBuilder()
  .withUrl(`${apiBaseUrl}/api/hubs/restaurant-staff`, {
    accessTokenFactory: () => auth.getAccessToken(),
  })
  .withAutomaticReconnect()
  .build();

// Đăng ký trước start(). Dùng token đăng nhập thu ngân, không dùng cookie khách QR.
connection.on("CashierUpdated", event => {
  if (event.restaurantId !== activeRestaurantId) return;
  if (event.scope === "orders") {
    if (selectedSessionIds.has(event.tableSessionId)) scheduleReloadPreview();
    scheduleReloadTableBoard();
  }
  if (event.scope === "tables") {
    scheduleReloadTableBoard();
  }
  if (event.scope === "billing") {
    scheduleReloadTableBoard();
    scheduleReloadOpenedBillIfMatching(event.billId);
  }
  if (event.scope === "joint-bills") {
    scheduleReloadTableBoard();
    if (event.jointBillId === openedJointBillId) scheduleReloadJointBill();
    if (event.tableSessionIds.some(id => selectedSessionIds.has(id))) {
      scheduleReloadPreviewOrJointBill();
    }
  }
});
connection.onreconnected(() => reloadCurrentScreen());
await connection.start();
await reloadCurrentScreen();
```

Các hàm reload ở ví dụ do FE triển khai; lấy lại danh sách bàn và API chi tiết/tạm tính đang dùng.
Gộp các lần tải trong khoảng ngắn (ví dụ 200 ms). Bỏ response cũ nếu một request mới hơn
đã hoàn thành. Khi nhà hàng hoặc tài khoản thay đổi, dừng kết nối cũ rồi kết nối lại.
`withAutomaticReconnect()` không tự thử lại lần `start()` đầu tiên bị lỗi; FE cần retry
và hiển thị trạng thái mất kết nối.

## Tự đóng phiên sau khi thanh toán hóa đơn chung

Sau khi xác minh thu đủ tiền mặt hoặc PayOS, backend giữ bill ở `Paid` và tự đóng
mọi phiên đã lưu trong các checkout của nhóm. Phiên phụ chưa có món vẫn được đóng;
một phiên có nhiều bàn do waiter gộp bàn sẽ giải phóng tất cả bàn của phiên đó.

Nếu một phiên đóng lỗi, không hoàn tác payment, không thu lại tiền và không chặn việc
đóng phiên khác. Worker kiểm tra các phiên còn `Open` trong DB theo từng lượt tối đa
50 phiên, chu kỳ 5 giây, rồi xác minh chứng từ tại Billing trước khi đóng. Trạng thái
còn mở là dấu vết retry bền vững sau restart, bao gồm cả bill chung đã Paid từ trước.
Không đóng phiên khi còn thiếu tiền hoặc giao dịch chưa được xác minh.

Khi mỗi phiên đóng thành công, dùng cùng hub và sự kiện `CashierUpdated`:

```json
{
  "eventId": "43b2fe87-24b2-4e53-987e-30c7f5fcead5",
  "restaurantId": "20000000-0000-0000-0000-000000000001",
  "scope": "tables",
  "action": "table_session_closed",
  "tableSessionId": "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
  "tableSessionIds": ["20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c"],
  "tableIds": ["20000000-0000-0000-0000-000000000012"],
  "status": "Closed"
}
```

Sự kiện được ghi cùng giao dịch đóng phiên rồi phát sau commit, có retry qua outbox.
FE tải lại danh sách bàn, ví dụ `GET /api/tables/service?restaurantId=...&page=1&pageSize=100`.
`openSessionIds: []` nghĩa là bàn không còn phiên đang phục vụ; `cleaningStatus` vẫn giữ riêng.
Không lập tức đổi mọi bàn sang Trống chỉ vì nhận `joint_bill_paid`, vì đóng phiên có thể đang retry.
`Closed` trong sự kiện là trạng thái phiên cũ; nếu đã mở phiên mới trên cùng bàn, hiển thị
dữ liệu mới nhất từ API. Webhook/thử lại thanh toán cũ không đóng phiên mới hoặc thu tiền lần hai.
Sau reconnect, vẫn tải lại màn hình như trước. Không cần gọi thêm API để bắt đầu đóng phiên.

## Payload món thay đổi

```json
{
  "eventId": "136d421f-0498-42da-88b2-668f33821ff2",
  "restaurantId": "10000000-0000-0000-0000-000000000001",
  "scope": "orders",
  "action": "order_created",
  "tableSessionId": "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
  "tableSessionIds": ["20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c"],
  "orderId": "d180ead5-19c0-4359-9266-474b6fad6419",
  "jointBillId": null,
  "billId": null,
  "status": "PendingConfirmation",
  "occurredAt": "2026-12-08T08:00:00+00:00"
}
```

| Action | Khi phát |
| --- | --- |
| `order_created` | Khách gửi đơn hoặc nhân viên tạo đơn thành công |
| `order_confirmed` | Đơn được xác nhận |
| `item_cancelled` | Trạng thái/số lượng hủy món đã lưu |
| `order_cancelled` | Đơn bị hủy, khi thay đổi không đồng thời được phân loại là hủy món |
| `order_items_updated` | Thay đổi món/trạng thái phục vụ khác |

`status` là trạng thái **đơn**, không phải trạng thái từng món. Một đơn bị hủy toàn bộ
có thể phát `item_cancelled` với `status: Cancelled`. FE tải API để lấy trạng thái từng dòng,
không suy ra tổng tiền hoặc thao tác hợp lệ từ action.

### Món chờ xác nhận trong tạm tính

`POST /api/restaurants/{restaurantId}/joint-bills/preview` bổ sung:

- `result.canCreate`: được lập hóa đơn hay chưa.
- `result.code`: `PendingOrders`, `NoBillableItems`, `LoyaltyConfirmationRequired` hoặc null.
- `result.preview.pendingOrderCount`: số đơn chờ xác nhận.
- `result.preview.items[]`: danh sách hiển thị gồm món tính tiền và món chờ xác nhận,
  theo thứ tự phiên chính trước, các phiên thêm sau.

```json
{
  "tableSessionId": "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
  "originalTableId": "50000000-0000-0000-0000-000000000006",
  "sourceTableCode": "T06",
  "orderItemId": "f6ad7c5d-46f5-44dd-b721-37b72da251df",
  "orderStatus": "PendingConfirmation",
  "item": {
    "orderId": "d180ead5-19c0-4359-9266-474b6fad6419",
    "itemId": "60000000-0000-0000-0000-000000000001",
    "name": "Phở bò",
    "status": "PendingConfirmation",
    "baseUnitPrice": 85000,
    "options": []
  },
  "quantity": 1,
  "unitPrice": 85000,
  "billableLineTotal": null,
  "isBillable": false
}
```

`item.status` là trạng thái món; `orderStatus` là trạng thái đơn. `unitPrice` gồm giá option.
Món chưa đủ điều kiện có `isBillable: false`, `billableLineTotal: null`.
FE hiển thị nhãn chờ xác nhận, không cộng chúng vào tổng.
Các trường cũ `preview.bill.items`, `preview.bill.totalAmount` và phân bổ từng phiên
vẫn chỉ chứa phần đủ điều kiện tính tiền. `preview.sessions[].pendingItems` cũng có
snapshot món chờ cho FE đang dùng cấu trúc theo phiên.

Preview không khóa gọi món. Khi Lập hóa đơn, tiếp tục gửi `previewToken` đã được thu ngân
xem lại. Token thay đổi khi danh sách/số lượng/giá hoặc phần đơn chờ thay đổi.
Token cũ trả HTTP 409 `PreviewChanged` kèm tạm tính mới, chưa tạo hóa đơn.
Nếu token hiện tại vẫn còn đơn chờ, trả HTTP 409 `PendingOrders`.
Không tự động lấy token mới để lập ngay mà bỏ bước kiểm tra lại của thu ngân.

## Payload hóa đơn chung

```json
{
  "eventId": "023bc001-6126-4c4a-82ab-2f8c99ee8cb9",
  "restaurantId": "10000000-0000-0000-0000-000000000001",
  "scope": "joint-bills",
  "action": "joint_bill_printed",
  "jointBillId": "f2e3b516-b623-490b-a5b5-facfa9439491",
  "billId": "f2e3b516-b623-490b-a5b5-facfa9439491",
  "tableSessionId": "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
  "tableSessionIds": [
    "20423fa1-1fc1-46d9-bf16-a4e42ebf9e5c",
    "2179d285-9056-43c7-88e8-c3c8bfa29db6"
  ],
  "status": "Printed",
  "occurredAt": "2026-12-08T08:01:00+00:00"
}
```

| Action | Status dự kiến |
| --- | --- |
| `joint_bill_preparing` | `Preparing`; `billId` có thể null, đang giữ chỗ để lập |
| `joint_bill_created` | `Prepared` |
| `joint_bill_printed` | `Printed` |
| `joint_bill_recalled` | `Prepared` |
| `joint_bill_updated` | `Prepared` hoặc `Printed`; ví dụ đổi khách tích điểm/voucher |
| `joint_bill_cancelling` | `Cancelling`; chưa được tách bàn trên UI |
| `joint_bill_cancelled` | `Cancelled`; các phiên đã được giải phóng |
| `joint_bill_paid` | `Paid`; tiền mặt hoặc PayOS đã xác minh |

`tableSessionId` là phiên chính. `tableSessionIds` gồm tất cả phiên thuộc nhóm,
kể cả sự kiện hủy; mỗi phiên chỉ xuất hiện một lần.
Các cờ `canPrint`, `canPay`, `canRecall`, `canCancel` phải lấy từ API chi tiết mới nhất.
Thay đổi từ một máy thu ngân, webhook hoặc worker đối soát đều đi qua cùng cơ chế lưu sự kiện.

## Đảm bảo lưu và cách phục hồi

Sự kiện được ghi vào `NotificationOutbox` trong cùng giao dịch với thay đổi nghiệp vụ.
Worker Ordering/Billing chỉ đọc dữ liệu đã commit và gửi Gateway để phát SignalR.
Nếu Gateway/SignalR lỗi, giữ sự kiện để thử lại; không tạo thông báo hộp thư từ sự kiện này.
Không thêm bảng hoặc migration.

Đây là thông báo yêu cầu tải lại dữ liệu, có thể nhận trùng hoặc đến khác thứ tự.
FE có thể khử trùng theo `eventId` với bộ nhớ có giới hạn, nhưng không dùng thứ tự nhận
để ghi đè trạng thái nghiệp vụ. Sự kiện cũ đang dùng có thể không có `eventId` hay các trường
mới; vẫn giữ handler cũ. Nhận thêm một sự kiện chung sau thao tác là bình thường.

Worker quét mỗi giây, có backoff khi lỗi. SignalR không giữ hàng đợi riêng cho trình duyệt
đã ngắt mạng: luôn tải lại màn hình khi vào trang/kết nối lại. Việc ghi thành công vào
SignalR không chứng minh một trình duyệt cụ thể đã nhận hoặc xử lý sự kiện.

Docker đã cấu hình `Notifications__GatewayUrl=http://gateway:5000` cho Ordering/Billing.
Khi chạy ngoài Docker, cấu hình `Notifications:GatewayUrl` trỏ Gateway và dùng cùng
`Notifications:ServiceKey` tối thiểu 32 ký tự tại Ordering, Billing và Gateway.
Không đưa service key này vào FE. Endpoint `/api/internal/cashier/realtime` chỉ dành cho worker,
không thay thế xác thực thu ngân.

## Kiểm tra

`scripts/Test-JointBills.ps1` chạy qua Gateway thật trên stack demo Docker cô lập,
mở hai WebSocket thu ngân và xác minh cả hai nhận sự kiện tạo món, lập/in/thu hồi/hủy/
thanh toán hóa đơn chung cùng đúng nhà hàng và đầy đủ hai phiên. Các kiểm thử .NET
kiểm tra previewToken, món chờ, rollback outbox, phân luồng inbox/realtime, retry và khóa nội bộ.

Luồng khách thật có kiểm tra riêng:

```powershell
# Dùng stack demo cô lập do Test-DemoSeed -KeepEnvironment tạo.
./scripts/Test-CashierOrderRealtime.ps1 -ReuseProject demo-seed-xxxxxxxxxx
```

Script này dùng bàn T05 còn trống trên seed mới: khách nhập mã, tạo/cập nhật giỏ,
đặt món chờ xác nhận, nhân viên xác nhận rồi hủy một phần. Kiểm tra SignalR,
API tạm tính chỉ có món chờ, thay đổi tổng tiền và HTTP 409 với token cũ.
