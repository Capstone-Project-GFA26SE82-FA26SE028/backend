# URL quay về từ PayOS

`returnUrl` và `cancelUrl` là trang giao diện cho trình duyệt. Webhook là API nhận thông báo từ PayOS. Cấu hình trên máy đang chạy Docker:

```dotenv
PAYOS_RETURN_URL=https://dinelink.online/payment/success
PAYOS_CANCEL_URL=https://dinelink.online/payment/cancel
PAYOS_WEBHOOK_BASE_URL=https://api.dinelink.online
```

Gateway và Billing dùng cùng hai biến return/cancel. Billing tự tạo đường dẫn webhook theo nhà hàng: `/api/restaurants/{restaurantId}/payments/payos/webhook`.

Nếu đổi domain API, admin nhà hàng cần lưu lại cấu hình PayOS bằng bộ khóa hiện tại để cập nhật URL webhook đã lưu, rồi đối chiếu URL trong kênh PayOS. Sửa return/cancel không tự thay địa chỉ webhook bên nhà cung cấp.

## Cấu hình đã lưu và link cũ

Khi cấu hình theo nhà hàng chứa URL không hợp lệ, localhost hoặc URL trỏ về API, Billing dùng URL giao diện từ cấu hình máy chủ. Quy tắc được dùng khi đọc/lưu cấu hình, tạo QR thử từ bộ khóa đã lưu và tạo link thanh toán thật. URL HTTPS giao diện riêng hợp lệ của nhà hàng vẫn được giữ.

Nếu cấu hình máy chủ cũng không có URL giao diện hợp lệ, thao tác tạo link trả lỗi cấu hình rõ ràng. Thông tin xác thực vẫn dùng được để kiểm tra/đối soát giao dịch đã có; lỗi đường dẫn giao diện không được chặn bước xác minh tiền.

Link PayOS đã phát hành giữ nguyên URL ở phía nhà cung cấp. Gateway bổ sung hai endpoint công khai để tương thích:

- `GET /payment/success` chuyển tiếp HTTP 302 sang `PAYOS_RETURN_URL`.
- `GET /payment/cancel` chuyển tiếp HTTP 302 sang `PAYOS_CANCEL_URL`.

Gateway giữ `code`, `id`, `cancel`, `status`, `orderCode`, không nhận địa chỉ chuyển tiếp tùy ý từ query. Tham số trùng bị từ chối. URL sai cấu hình hoặc tạo vòng lặp được chặn. Phản hồi không được cache.

Đây chỉ là điều hướng. Truy cập `success`, `cancel`, hoặc sửa `status=PAID` trên URL không làm hóa đơn/đơn hàng đổi trạng thái, không cộng điểm và không hủy giao dịch. Trạng thái thanh toán vẫn được xác minh qua luồng PayOS hiện có. Frontend đọc lại trạng thái đơn từ backend.

## Triển khai

Sau khi cập nhật code và `.env` trên VPS, recreate **Gateway và Billing**, giữ nguyên project và các file Compose đang dùng. Với bộ demo Sen Việt:

```bat
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.demo.yaml up -d --no-deps --build gateway billing
```

Không xóa database/volume và không sửa khóa PayOS chỉ để khắc phục lỗi chuyển hướng. Việc rebuild không cập nhật code trên VPS nếu code mới chưa được đưa lên đó.

Kiểm tra sau triển khai bằng trình duyệt hoặc GET trong CMD:

```bat
curl.exe -s -o NUL -D - "https://api.dinelink.online/payment/cancel?code=00&cancel=true&status=CANCELLED&orderCode=123"
```

Kết quả cần là HTTP 302, `Location` trỏ tới `https://dinelink.online/payment/cancel` và giữ các tham số tương ứng. Thử lại cả đường dẫn `success`. Tiếp theo thử nút Hủy trên một link PayOS thử mới, mở trang đơn và đối chiếu trạng thái backend. Không dùng query trên URL làm bằng chứng giao dịch.
