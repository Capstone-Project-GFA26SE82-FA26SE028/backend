# Tích điểm theo số điện thoại và nhà hàng

## Đầu vào và dữ liệu cũ

API và route giữ nguyên. Customer chuẩn hóa các cách nhập hợp lệ về số 10 chữ số bắt đầu bằng 0: `912345678`, `0912345678`, `+84 912 345 678` đều là `0912345678`. Cho phép dấu cách, dấu chấm, dấu gạch và ngoặc. Số thiếu độ dài, chữ, mã quốc gia sai, chữ số ngoài ASCII và số bắt đầu bằng 00 trả 400. FE lưu số thu ngân và tra điểm khách dùng cùng quy tắc.

Việc tra cứu luôn giữ phạm vi nhà hàng. Nếu chỉ tồn tại hồ sơ 9 số cũ, BE dùng lại CustomerId và sổ điểm của hồ sơ đó; response hiện số chuẩn, không sửa số đã lưu hay chuyển điểm. Nếu cả hồ sơ 9 và 10 số (hoặc nhiều hồ sơ trùng) cùng tồn tại trong nhà hàng, trả 409 yêu cầu đối soát, không tự chọn một hồ sơ hoặc gộp điểm. GetById vẫn cho đọc hồ sơ cũ để đối soát.

Nhập hoặc lưu số điện thoại không cộng điểm. Hóa đơn phải gắn khách hợp lệ trước khi chốt thanh toán. Không tự cộng bù hóa đơn lịch sử.

## Giao nhận yêu cầu tích điểm

BillingDb có bảng mới `LoyaltySettlementOutbox`, khóa chính BillId. Khi hóa đơn có khách chuyển từ chưa thanh toán sang Paid và có giao dịch thanh toán đã xác minh được theo dõi trong cùng DbContext, Billing lưu yêu cầu cùng SaveChanges/transaction thanh toán. Tiền mặt, PayOS và phiếu thu gộp/trả hộ dùng chung điểm ghi nhận này. Hóa đơn trả một phần chưa Paid không phát sinh yêu cầu tích điểm.

Không đưa hóa đơn Paid cũ vào hàng đợi lúc startup hoặc upgrade. SQL không có câu lệnh INSERT SELECT để cộng bù; upgrade chỉ tạo bảng rỗng. Bill/Payment và outbox cùng rollback nếu lưu giao dịch lỗi.

Lượt gọi nhanh sau thanh toán giữ nguyên để thường có điểm ngay. Worker Billing chạy mỗi 10 giây, lấy tối đa 20 yêu cầu đang đến hạn. Mỗi yêu cầu được claim nguyên tử bằng token với thời hạn 2 phút. Sau lỗi, thử lại theo backoff 30 giây đến tối đa 15 phút, không đánh dấu hoàn thành giả; sau container restart vẫn đọc lại được. Worker gọi Earn và Commit bằng phương thức RPC có truyền lỗi, không dùng phương thức best effort nuốt lỗi. Chỉ đánh dấu CompletedAt khi cả hai bước thành công. Token ngăn worker hết hạn ghi đè kết quả của worker mới.

LastErrorCode chỉ lưu tên loại lỗi, không lưu API key, token hoặc nội dung request. Không có API công khai cho chỉnh hàng đợi. Trạng thái pending của hàng đợi không thay đổi thanh toán đã Paid.

## Chống trùng và giữ điểm

Customer khóa giao dịch SQL Server theo BillId rồi CustomerId. Gửi lại cùng hóa đơn và số tiền trả cùng kết quả; đổi CustomerId hoặc số tiền của hóa đơn đã tích điểm bị từ chối 409. Ghi điểm, giữ điểm, chốt và hủy giữ điểm dùng thứ tự khóa thống nhất. Các hóa đơn khác nhau không thể cùng giữ vượt số điểm của một khách.

Việc tạo khách mới được khóa theo nhà hàng và số chuẩn hóa. Khóa này không tự sửa hoặc hợp nhất hồ sơ cũ. Khóa SQL được kiểm tra bằng ca nhiều DbContext trên SQL Server, không dùng SQLite để kết luận về khóa SQL Server.

Điểm vẫn tính floor(FinalAmount / SpendPerPoint). Hóa đơn dương chưa đủ một điểm được lưu một entry Earn có SignedPoint=0 và EligibleSpend đúng tiền hóa đơn để không mất chi tiêu hoặc xử lý lặp; không làm tròn lên và không tặng điểm. Chính sách quy đổi không bị thay đổi bởi bản sửa này. Giữ điểm dùng cùng TimeProvider cho thời hạn và số khả dụng.

## Triển khai và kiểm tra

Chạy db-init để áp dụng `docker/sql/upgrades/BillingLoyaltySettlementOutbox.sql` trước khi chạy Billing mới; giữ nguyên volume database. Đồng bộ Customer, Billing và frontend. SQL độc lập đã đồng bộ ở `Database-SQLServer/BillingDb.sql` và `upgrades/BillingLoyaltySettlementOutbox.sql`. Không áp dụng thay đổi SQL bằng cách xóa database.

- CustomerPhoneTests: chuẩn hóa, đầu vào sai, hồ sơ cũ, xung đột, chi tiêu dưới ngưỡng và thử lại sai khách/số tiền.
- CustomerPhoneGatewayTests: HTTP Gateway -> gRPC Customer -> repository SQLite thật cho tạo và tra số 9/10/+84; không phát sinh entry điểm do lưu số.
- LoyaltySettlementTests: thanh toán tiền mặt/PayOS/phiếu thu, một outbox cho mỗi BillId, lỗi phụ thuộc rồi phục hồi bằng service mới, lease hết hạn và không cộng bù lịch sử. Provider thanh toán trong các test là giả lập; không gọi PayOS thật.
- LoyaltyCashGatewayTests: HTTP thu tiền mặt qua Gateway và gRPC Billing lưu Paid cùng outbox; gửi lại không nhân đôi yêu cầu. QR đã đóng trong fixture là dữ liệu tổng hợp, không phải chứng cứ chuyển tiền thật.
- LoyaltySqlServerTests: tạo khách đồng thời, Earn/Commit đồng thời và giữ điểm từ hai hóa đơn trên SQL Server riêng. Script CI Test-UnicodeDockerBootstrap.ps1 -VerifyEf chạy các ca này với database TestLoyalty_<GUID>, xóa đúng database test sau khi xong.
- Bootstrap CI kiểm tra bảng mới, upgrade chạy lặp, không tạo công việc lịch sử; bộ report Docker vẫn chạy độc lập để phát hiện hồi quy.

Các môi trường kiểm thử là dữ liệu tạm. Không thay điểm, gộp khách hoặc thanh toán hóa đơn thật trên máy người dùng/VPS. Cần deploy mới để website sử dụng bản sửa; không suy ra CI GitHub đã xanh chỉ từ kiểm thử local.

## Kết quả kiểm chứng 06/12/2026

- Backend Release: 1.769 đạt, 0 lỗi, 115 bỏ qua, tổng 1.884; các ca SQL bỏ qua trong lượt solution không được tính là đạt.
- Test-UnicodeDockerBootstrap.ps1 -VerifyEf: exit 0, 112/112 kiểm tra EF/Unicode và 3/3 kiểm tra đồng thời Customer trên SQL Server thật đạt; nâng cấp outbox chạy lặp và không thêm công việc lịch sử đạt. Database/container kiểm thử đã được dọn.
- Test-RestaurantReports.ps1: 19/19 nhóm chạy đạt, 72 HTTP checks, cleanupSucceeded=true. Mức nghiệm thu 12 Covered/7 Partial của báo cáo giữ nguyên; không dùng kết quả này để khẳng định mọi tiêu chí BM04 hoặc provider thật đã được kiểm chứng.
- HTTP tạo/tra khách 9/10/+84 qua Gateway và Customer đạt; HTTP thanh toán tiền mặt qua Gateway/Billing đạt. Kiểm thử lỗi ghi outbox rollback giao dịch thanh toán và retry sau lỗi phụ thuộc đạt. Provider tiền trong fixture là giả lập; không phát sinh giao dịch PayOS thật.
- FE build và ESLint các file thay đổi đạt; 9 ca chạy hàm chuẩn hóa FE trên Node đạt. Chưa kiểm thử trình duyệt trên website production hoặc xác nhận remote GitHub Actions.

BE chưa commit/push, tên nhánh đề xuất fix/customer-loyalty-phone. Các thay đổi report và obj/ đang có sẵn trong FE được giữ nguyên, không thuộc bản sửa tích điểm.
