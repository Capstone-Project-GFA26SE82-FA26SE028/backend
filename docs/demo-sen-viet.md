# Dữ liệu demo Sen Việt

Bộ seed thay mới cả bảy database, chỉ có nhà hàng **Sen Việt** (`20000000-0000-0000-0000-000000000001`). Đây là dữ liệu mô phỏng để bảo vệ đồ án, không phải chứng từ hay giao dịch PayOS thật.

Ngày demo mặc định: **07/12/2026**, múi giờ `Asia/Ho_Chi_Minh`. Có 31 ngày lịch sử trước ngày demo, cùng phiên bàn và yêu cầu đặt bàn để thao tác tiếp. Chọn khoảng báo cáo từ 01/01/2026 đến 07/12/2026 để xem toàn bộ lịch sử. Các giá trị đã thu, doanh thu, VAT, giảm giá và giá vốn phải được đối chiếu theo snapshot lịch sử; không thay bằng Catalog hiện tại.

## Chạy database mới

Giữ `.env` riêng của máy cloud, gồm mật khẩu SQL, JWT, Cloudinary và các khóa nội bộ đang sử dụng. Không chép `.env` lên Git. Nếu Cloudflare đang trỏ Gateway cổng 15000, giữ `GATEWAY_HTTP_PORT=15000`.

Chạy trong CMD tại thư mục backend:

```bat
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.demo.yaml up -d --build
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.demo.yaml ps -a
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.demo.yaml logs --tail 100 db-init
```

Dùng đúng hai file Compose và cùng tên project trong những lần build sau. `compose.demo.yaml` gắn volume mới `backend-senviet-demo-v2-sql-data`, nên dữ liệu cũ không trộn vào bộ demo và volume cũ vẫn còn để khôi phục. `db-init` phải kết thúc với exit code 0. Chỉ `up --build` bằng file Compose cũ sẽ tiếp tục dùng database cũ, vì seed cố ý không ghi đè database đã có dữ liệu.

Đây là hướng dẫn triển khai; quá trình kiểm tra tự động không thay database trên VPS.

## Tài khoản

Mật khẩu demo của tất cả tài khoản: `123`.

| Vai trò | Email |
| --- | --- |
| Admin nhà hàng | `admin@sen-viet.test` |
| Quản lý | `manager@sen-viet.test` |
| Thu ngân chính | `cashier1@sen-viet.test` |
| Thu ngân thứ hai | `cashier2@sen-viet.test` |
| Phục vụ | `waiter1@sen-viet.test`, `waiter2@sen-viet.test` |
| Bếp nóng (`HOT`) | `kitchen1@sen-viet.test`, `kitchen3@sen-viet.test`, `kitchen4@sen-viet.test` |
| Quầy pha chế (`BAR`) | `kitchen2@sen-viet.test`, `kitchen5@sen-viet.test` |
| Bếp nguội (`COLD`) | `kitchen6@sen-viet.test`, `kitchen7@sen-viet.test` |
| Kho | `inventory@sen-viet.test` |
| Admin nền tảng | `platform-admin@sen-viet.test` |

Các tài khoản khách, mã QR dạng token, mã phiên và số lượng bản ghi từng bảng được liệt kê trong [demo-manifest.json](../docker/sql/seed/demo-manifest.json). Thu ngân chính có ca mở mới trong ngày demo. Các ca lịch sử đều đã đóng và có báo cáo quỹ đối chiếu.

## Những luồng có sẵn

- Kho: đơn vị và quy đổi, nguyên liệu, phiếu nhập có tổng tiền từng dòng, lô hàng, xuất chế biến FIFO, xuất hủy, kiểm kê, chênh lệch và số tồn đối chiếu được. Tồn thấp hoặc sắp hết hạn là tín hiệu nghiệp vụ, không phải lỗi dữ liệu.
- Catalog: danh mục, món, giá, tùy chọn, công thức món và tùy chọn. Giá vốn dự kiến lấy từ các lô còn dùng được; giá vốn lịch sử đối chiếu với từng lần xuất FIFO.
- Phục vụ: khu vực, bàn, QR có token đúng định dạng, lịch sử phiên, tác vụ bếp, phục vụ, chuyển bàn và hủy món. Phiên T03 đang mở; mã vào bàn là `567` và đã gắn khách `0901234567`.
- Đặt bàn: yêu cầu cùng ngày demo, không chọn khu vực/bàn. Nhân viên gọi xác nhận; thời lượng dự kiến 120 phút, chờ muộn 15 phút, không có bản ghi khóa bàn.
- Thanh toán: hóa đơn có snapshot món, phân bổ giảm giá/VAT/phí, chứng từ thu tiền mặt, ca quỹ và lịch sử thanh toán mô phỏng. Đơn mang đi có snapshot tài chính đầy đủ.
- Khách hàng: bốn hạng thành viên, chính sách điểm, khách hàng, sổ điểm, đổi điểm và đánh giá. Lịch sử điểm đã ghi sổ; outbox tích điểm mới để trống, tránh đưa lịch sử vào xử lý lại.

Logo, ảnh món, ảnh đại diện và media công thức để trống. Không dựng chứng nhận Cloudinary, biên lai hoàn tiền, hóa đơn điện tử hay khóa PayOS giả. Các bảng đăng nhập, đăng ký nhà hàng, hoàn tiền và phiếu thu trả hộ/gộp sẽ nhận dữ liệu từ thao tác thật khi demo. NULL ở trường chưa phát sinh nghiệp vụ là có chủ đích; rowversion do SQL Server sinh.

Admin cần lưu bộ khóa PayOS hợp lệ trước khi demo tạo QR thanh toán thật. Đường dẫn thanh toán lịch sử dùng miền `example.invalid`, không dùng để trả tiền. QR bàn chưa có ảnh cloud: có thể dùng token trong manifest để mở menu hoặc tạo lại QR bằng tài khoản Admin sau khi cấu hình Cloudinary thật.

Thông báo “lợi nhuận theo món chưa trừ hoàn tiền và chi phí vận hành” mô tả phạm vi chỉ tiêu; không phải cảnh báo thiếu snapshot hoặc giá vốn. Không tắt các kiểm tra báo cáo để che dữ liệu sai.

## Kiểm tra và tái tạo

```powershell
node scratch/generate_seeds.js --date=2026-12-07
node scratch/verify_seeds.js
pwsh -File scripts/Test-DemoSeed.ps1
pwsh -File scripts/Test-UnicodeDockerBootstrap.ps1 -VerifyEf
pwsh -File scripts/Test-RestaurantReports.ps1 -OutputDirectory TestResults/RestaurantReports
dotnet test Backend.sln --configuration Release --no-restore
```

`Test-DemoSeed.ps1` tự tạo project/volume riêng, nạp SQL hai lần, kiểm tra khóa và quan hệ giữa các database, đọc metadata các field, đăng nhập từng vai trò và gọi API báo cáo, kho, giá vốn, nhập kho, quét QR, gắn khách và cookie phiên. Mặc định script dọn môi trường thử của chính nó. Kết quả nằm trong `TestResults/DemoSeed/results.json`.

Đổi ngày sinh seed không tự cập nhật database đã nạp. Muốn nạp một bộ mới khác, chọn volume mới bằng biến `SEN_VIET_DEMO_SQL_VOLUME` và triển khai lại có chủ đích; không xóa volume một cách tự động.
