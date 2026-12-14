# Quản lý nhà hàng, khu vực và bàn

QR bàn UC_ADM_10 đã được bổ sung ở [qr-management.md](qr-management.md), gồm tạo/tạo lại, PNG và resolve để lấy đúng mã bàn.

Phạm vi đợt này: UC_ADM_11, UC_ADM_07, UC_ADM_08, UC_ADM_09. Chỉ dùng model/schema hiện có theo yêu cầu người dùng; không có migration hoặc script thay đổi database. Menu, kho, QR và luồng phục vụ chưa nằm trong đợt triển khai này.

## Khởi chạy và xác thực

Chạy đồng thời Identity.API, Restaurant.API và ApiGateway. Restaurant dùng connection string trong User Secrets đã cấu hình; database phải có schema Restaurant hiện tại.

- Gateway local: http://localhost:5000/swagger.
- Restaurant local: https://localhost:5002, HTTP/2.
- Restaurant gọi Identity qua cấu hình GrpcServices:Identity để xác minh token, phiên còn hiệu lực, tài khoản active và vai trò Admin.
- Danh sách mã vai trò Admin lấy từ UserManagement:AdminRoleIds của Identity. Không hardcode tên vai trò trong Restaurant hoặc chỉ tin role do client gửi.
- Đăng nhập qua Gateway bằng tài khoản Admin, dùng access token với nút Authorize trong Swagger.
- RPC AccessGrpc.RequireAdmin được bổ sung cho Identity; phải build/chạy bản Identity mới cùng Gateway và Restaurant.
- Nếu Identity không hoạt động, API quản lý không cấp quyền và trả lỗi dịch vụ; không bỏ qua kiểm tra phiên.

Docker: điền RESTAURANT_DB_CONNECTION trong .env, sau đó chạy:

```powershell
docker compose up -d --build identity restaurant gateway
```

Compose cho phép chọn trực tiếp restaurant dù service thuộc profile services. Gateway dùng địa chỉ http://restaurant:5002; Restaurant dùng http://identity:5001. Không cần copy JWT secret sang Restaurant.

## API qua Gateway

Tất cả endpoint yêu cầu Admin và trả envelope ResponseDTO. GetAll trả result gồm items, totalCount, page, pageSize. Query chung: search, page (mặc định 1), pageSize (mặc định 20, tối đa 100). Khu vực/bàn hỗ trợ restaurantId, isActive; bàn thêm areaId.

| Method | Route | Chức năng |
| --- | --- | --- |
| GET / POST | /api/restaurants | Danh sách / tạo hồ sơ nhà hàng |
| GET / PUT | /api/restaurants/{id} | Chi tiết / cập nhật hồ sơ và giờ hoạt động |
| GET / POST | /api/areas | Danh sách / tạo khu vực |
| GET / PUT / DELETE | /api/areas/{id} | Chi tiết / cập nhật / xóa khu vực chưa có bàn |
| PATCH | /api/areas/{id}/status | Bật/tắt khu vực |
| GET / POST | /api/tables | Danh sách / tạo bàn |
| GET / PUT | /api/tables/{id} | Chi tiết / cập nhật bàn |
| DELETE | /api/tables/{id}?version=... | Xóa bàn chưa có lịch sử, QR hoặc đặt bàn |
| PATCH | /api/tables/{id}/status | Bật/tắt bàn |
| PATCH | /api/tables/{id}/area | Gán/chuyển khu vực của bàn |

Lỗi: 400 dữ liệu không hợp lệ, 401 phiên/token không hợp lệ, 403 không phải Admin, 404 không tìm thấy, 409 xung đột nghiệp vụ hoặc version cũ, 503/504 dịch vụ phụ thuộc không sẵn sàng/quá hạn.

## Ví dụ tạo dữ liệu theo thứ tự

POST /api/restaurants:

```json
{
  "restaurantName": "Nhà hàng A",
  "address": "Địa chỉ nhà hàng",
  "hotline": "0901234567",
  "taxCode": null,
  "logoUrl": null,
  "timeZone": "Asia/Ho_Chi_Minh",
  "openingHours": [
    { "dayOfWeek": 1, "openAt": "08:00", "closeAt": "22:00" }
  ]
}
```

POST /api/areas (thay restaurantId bằng ID thật từ kết quả trên):

```json
{
  "restaurantId": "11111111-1111-1111-1111-111111111111",
  "areaCode": "TANG1",
  "areaName": "Tầng 1",
  "serviceType": "DineIn",
  "spaceType": "Indoor"
}
```

POST /api/tables (thay areaId bằng ID thật):

```json
{
  "areaId": "22222222-2222-2222-2222-222222222222",
  "tableCode": "B01",
  "capacity": 4,
  "positionX": 10,
  "positionY": 20
}
```

Kết quả bàn có version (Base64). PUT, PATCH status/area và DELETE phải gửi version mới nhất. DELETE truyền version được URL-encode qua query string. Khi nhận 409, tải lại bàn trước khi thao tác tiếp.

PATCH /api/tables/{id}/area:

```json
{
  "areaId": "33333333-3333-3333-3333-333333333333",
  "version": "VERSION_TU_KET_QUA_GET"
}
```

PATCH /api/tables/{id}/status:

```json
{
  "isActive": false,
  "version": "VERSION_TU_KET_QUA_GET"
}
```

Khu vực dùng body status chỉ cần isActive.

## Ràng buộc và giới hạn theo model hiện tại

- Không thêm email nhà hàng, mô tả khu vực, tên/ghi chú bàn vì model chưa có. Logo hiện là URL, không phải chức năng upload/kiểm tra nội dung ảnh.
- Bàn bắt buộc có AreaId nên phải chọn khu vực đang hoạt động ngay khi tạo. Không có trạng thái bàn chưa gán khu vực trong schema này.
- Mã khu vực duy nhất trong một nhà hàng; mã bàn duy nhất trong một nhà hàng, kể cả ở hai khu vực khác nhau. Kiểm tra không phân biệt hoa/thường và bỏ khoảng trắng hai đầu.
- Không chuyển khu vực hoặc bàn sang nhà hàng khác.
- Không xóa khu vực còn bất kỳ bàn nào. Khu vực có thể ngừng hoạt động nếu không còn phiên mở; bàn trong khu vực vẫn giữ trạng thái quản lý riêng. Luồng mở phiên/QR về sau phải kiểm tra cả trạng thái bàn và khu vực.
- Không xóa bàn có lịch sử phiên, QR hoặc đặt bàn; dùng ngừng sử dụng để bảo toàn dữ liệu.
- Không sửa/chuyển/ngừng sử dụng bàn còn liên kết với phiên chưa đóng. Kiểm tra cả phiên cũ chưa đóng sau khi chuyển bàn để tránh ảnh hưởng nghiệp vụ còn treo.
- Đơn hàng nằm ở Ordering, không truy cập chéo database. Hiện kiểm tra bảo vệ dựa vào phiên chưa đóng ở Restaurant. Khi triển khai đóng phiên phải bắt buộc xử lý hết order/thanh toán trước khi đặt ClosedAt; chưa có kiểm tra RPC trực tiếp sang Ordering trong nhóm chức năng này.
- Ghi dữ liệu trong transaction Serializable; Table dùng rowversion có sẵn. Cần kiểm thử thêm SQL Server thật cho khóa, deadlock và rowversion. Không tự tạo index hoặc thay đổi schema.
- Ngày hoạt động dùng 0 = Chủ nhật đến 6 = Thứ bảy. Phiên bản này nhận tối đa một khoảng giờ trong cùng ngày; openAt < closeAt; danh sách giờ trong PUT thay thế toàn bộ danh sách cũ. Ca qua đêm/nhiều khoảng giờ mỗi ngày cần yêu cầu bổ sung.
- ServiceType và SpaceType dùng chuỗi bắt buộc tối đa 50 ký tự theo model; chưa áp đặt danh mục enum chưa được chốt. Bàn mới có CleaningStatus = Clean.
- Chưa bổ sung Audit Log nghiệp vụ liên service; không coi log lỗi kỹ thuật là lịch sử thay đổi. Việc tích hợp audit bền vững cho các thao tác bàn/khu vực cần thực hiện cùng luồng Audit Log liên service.

## Kiểm tra

```powershell
dotnet test Tests/Restaurant.Tests/Restaurant.Tests.csproj
dotnet test Tests/Foundation.Tests/Foundation.Tests.csproj
dotnet test Tests/Identity.Tests/Identity.Tests.csproj
```

Restaurant.Tests kiểm tra HTTP Gateway → gRPC Restaurant → BLL → SQLite bằng TestServer. Quyền Identity được giả lập trong test luồng; test riêng của IdentityManagementAccess kiểm tra chuyển token và không cấp quyền khi Identity từ chối/mất kết nối. SQLite mô phỏng version trong test, không thay thế kiểm thử rowversion và khóa của SQL Server.


## Đặt bàn: khách gửi yêu cầu, nhân viên liên hệ và xác nhận

Khách đăng nhập tài khoản customer, không chọn khu vực/bàn. POST /api/reservations nhận:

```json
{
  "restaurantId": "20000000-0000-0000-0000-000000000001",
  "contactName": "Khách đặt bàn",
  "phone": "0900000000",
  "partySize": 4,
  "startAt": "2026-11-26T14:00:00+07:00"
}
```

Thời gian trên chỉ minh họa định dạng, không dùng nguyên ngày/giờ để kiểm thử: phải chọn giờ thuộc ngày hiện tại theo múi giờ nhà hàng, cách thời điểm gửi ít nhất 30 phút và còn đủ thời lượng trước giờ đóng cửa. Không nhận ngày mai hoặc dùng khoảng 24 giờ lăn. Backend kiểm tra nhà hàng, giờ mở cửa, thông tin liên hệ, số khách và thời gian; không yêu cầu nhà hàng đã có khu vực/bàn để tiếp nhận Pending. Nhà hàng chưa có giờ mở cửa hợp lệ vẫn bị từ chối, không tự đặt giờ giả.

Phản hồi 201: status=Pending, requestedAreaId=null, assignedAreaId=null, assignedTableIds=[]. requestedAreaId của request cũ còn được chấp nhận về mặt DTO/wire để tương thích nhưng bị bỏ qua khi tạo; khách không được gán khu vực qua trường này. Bản ghi cũ giữ nguyên giá trị sẵn có sau nâng cấp.

Waiter/cashier đăng nhập và có phân công hoạt động tại nhà hàng:
1. `GET /api/reservations?status=Pending&page=1&pageSize=100` nhận yêu cầu trong phạm vi được phân công.
2. Nhân viên kiểm tra khả năng tiếp nhận và gọi điện cho khách. Không có bước chọn khu vực hay gán bàn trong quy trình xác nhận; hệ thống không tự gọi điện hoặc tự kiểm chứng cuộc gọi.
3. `POST /api/reservations/{id}/confirm` không cần body, chuyển Pending sang Confirmed và ghi người duyệt/thời điểm duyệt. Giữ kiểm tra quyền, nhà hàng, giờ mở cửa, hạn duyệt và khóa chống duyệt hai lần. Không kiểm tra sức chứa hay giữ lịch của một bàn cụ thể.
4. Bản ghi mới vẫn có `requestedAreaId=null`, `assignedAreaId=null`, `assignedTableIds=[]`. Các trường chỉ định còn trong response để đọc dữ liệu lịch sử; `hasConsistentAssignment=false` nghĩa là chưa có liên kết bàn, không phải xác nhận thất bại. Payload `tableIds` cũ ở bước confirm bị bỏ qua và không tạo liên kết bàn.
5. `PUT /api/reservations/{id}` chỉ nhận `{"startAt":"..."}` để đổi giờ. Không nhận `tableIds`; dữ liệu có trường thừa trả 400. Bản ghi cũ có bàn được giữ nguyên liên kết, vẫn kiểm tra lịch/địa điểm của những bàn đó khi đổi giờ; không cho đổi bàn qua API này.
6. `POST /api/reservations/{id}/check-in` ghi nhận CheckedIn trong khung giờ cho phép dù không có bàn chỉ định. Không tạo phiên bàn, không gán bàn. Bản ghi lịch sử có bàn vẫn kiểm tra các liên kết cũ. Từ chối, hủy, Expired/NoShow và thông báo realtime giữ nguyên quy tắc hiện có.

Frontend cần bỏ popup chọn khu vực/bàn khi duyệt; hiển thị thông tin liên hệ, số khách, giờ đến và thao tác xác nhận/từ chối sau khi nhân viên liên hệ. Không chặn yêu cầu/xác nhận khi danh sách khu vực hoặc bàn rỗng. API availability vẫn là công cụ riêng cho nhân viên đọc lịch cũ, không phải điều kiện bắt buộc để xác nhận. Lượt này chỉ sửa backend.

Thay đổi này không thêm bảng/cột và không xóa dữ liệu cũ. Triển khai restaurant và gateway từ cùng source bằng cấu hình Docker hiện có, giữ volume database.

Kiểm thử HTTP Gateway trong `ReservationAreaSelectionFlowTests`: customer có đăng nhập, nhà hàng chưa có khu vực/bàn, 12 khách vẫn được waiter xác nhận không cần body; payload chọn bàn cũ không gán bàn; đổi giờ không cần bàn, từ chối tableIds; check-in không tạo phiên; đổi giờ dữ liệu cũ giữ liên kết và chặn lịch trùng. TestServer dùng Identity giả lập và SQLite, không thay thế SQL Server. Các bài SQL Server riêng kiểm tra quyền, hạn duyệt, khóa đồng thời và dữ liệu lịch sử khi có cấu hình môi trường kiểm thử.


### Giới hạn đặt bàn trong ngày

Tạo yêu cầu mới, đổi lịch và xem trước bàn trống chỉ nhận StartAt thuộc ngày hiện tại của Restaurant.TimeZone lưu tại backend. Ngày theo múi giờ của thiết bị hoặc offset client gửi không quyết định điều kiện này; backend chuyển StartAt và thời điểm hiện tại về cùng múi giờ nhà hàng rồi so sánh ngày. Timestamp vẫn lưu UTC như trước.

Đã bỏ MaximumAdvanceDays khỏi ReservationSettings và cấu hình local/Docker; cấu hình cũ đặt 30 ngày không mở lại quyền đặt tương lai. Giữ MinimumAdvanceMinutes=30, DefaultDurationMinutes=120, khoảng giữ bàn và worker hết hạn. Cuối ngày không còn đủ 30 phút chờ + thời lượng trong giờ mở cửa thì từ chối, không tự chuyển sang ngày mai.

Không xóa/hủy hoặc thay thời gian các yêu cầu tương lai đã tồn tại từ trước. Các thao tác không đổi lịch như đọc danh sách, duyệt yêu cầu cũ, check-in/hủy vẫn tuân theo trạng thái/quyền/hạn xử lý hiện có. Khi đổi lịch, mốc mới bắt buộc trong ngày và lỗi phải rollback giữ nguyên lịch cũ. Frontend nên giới hạn lịch chọn ngày hiện tại theo múi giờ nhà hàng; backend vẫn kiểm tra độc lập.

### Thời lượng dự kiến và hạn khách đến

Cấu hình local và Docker dùng `DefaultDurationMinutes=120`, `HoldAfterMinutes=15`. `EndAt=StartAt+120 phút` là giờ kết thúc dự kiến; `HoldUntil=StartAt+15 phút` là hạn ghi nhận khách đến, tính từ giờ hẹn, không cộng vào EndAt. Ví dụ đặt 18:00 thì EndAt dự kiến 20:00, HoldUntil 18:15.

Nhân viên kiểm tra và gọi điện xác nhận; backend không tự gọi điện. Yêu cầu mới không gán bàn/khu vực nên xác nhận không khóa bàn cụ thể. Khách đến trước hạn thì nhân viên check-in, sau đó sắp xếp bàn thực tế theo luồng phục vụ riêng. Nhân viên vẫn được check-in sớm tối đa 30 phút; yêu cầu đặt trước ít nhất 30 phút là điều kiện riêng, không đổi trong đợt này.

Theo cơ chế hết hạn hiện có, từ đúng HoldUntil, yêu cầu vẫn Confirmed mà chưa check-in được đánh dấu NoShow khi worker chạy (hoặc khi gọi check-in quá hạn); không tự gia hạn. Nhân viên nên liên hệ khách trước hạn khi cần xử lý trường hợp đến muộn. CheckedIn không bị chuyển NoShow hay đóng phiên khi đã quá EndAt; 120 phút không phải giới hạn bắt buộc khách kết thúc dùng bữa.

Chỉ yêu cầu mới/được đổi giờ nhận hạn 15 phút. Bản ghi cũ giữ HoldUntil đã lưu, không chạy SQL sửa dữ liệu cũ. Liên kết bàn lịch sử tiếp tục được bảo toàn. Sau triển khai cần recreate Restaurant để nạp cấu hình Docker mới; biến môi trường Reservations__HoldAfterMinutes nếu được đặt riêng cần đồng bộ thành 15.
