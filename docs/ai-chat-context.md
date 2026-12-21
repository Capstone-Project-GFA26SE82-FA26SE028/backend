# Chatbot tư vấn theo dữ liệu nhà hàng

Giữ model hiện tại `gemini-3.1-flash-lite`. Thay đổi này sửa cách tìm dữ liệu, dựng câu trả lời và đóng gói ngữ cảnh; không huấn luyện lại trọng số model.

## Dữ liệu và câu trả lời

Trợ lý dùng [300 câu hỏi mẫu của khách](ai-chat-question-examples.md) để nhận ra các câu thường gặp. Khi một câu khớp và cần gọi mô hình, trợ lý gửi hướng dẫn xử lý cùng món được tham chiếu, điều kiện còn hiệu lực và dữ liệu hiện tại. Câu hỏi món đắt nhất trên toàn thực đơn dùng giá hiện tại của các món đang phục vụ. Câu hỏi best seller chung dùng số phần được gọi trong 30 ngày qua của nhà hàng, kèm giá hiện tại và tình trạng đặt món.

Mỗi yêu cầu vẫn phải có phiên khách QR hợp lệ. AI đọc thực đơn qua Catalog trong phạm vi nhà hàng đã xác thực, rồi đọc lại món được chọn trước khi trả lời. Không truy vấn trực tiếp database của service khác và không truyền token phiên/GUID khách sang Gemini.

- Giá, tình trạng món, mô tả, nhóm món và so sánh giá của hai món đã xác định: trả lời trực tiếp từ Catalog, không gọi model.
- Chào hỏi/cảm ơn đơn giản: không đọc toàn bộ thực đơn và không gọi model.
- Tư vấn mở hoặc câu hỏi phức tạp: chọn tập món liên quan, gọi Gemini một lần để phân loại/chọn mã món; BE kiểm tra mã, giá và tình trạng trước khi trả lời.
- Mô tả chưa có trong Catalog: thông báo thiếu, không tự tạo nội dung.
- “Gợi ý món khác”: loại các món đã trình bày khỏi gợi ý tiếp theo, giữ giới hạn giá từng món, sở thích và điều kiện loại món trong ngữ cảnh ký bảo vệ. Nếu hết lựa chọn phù hợp thì báo rõ. Giới hạn giá từng món không phải cam kết tổng hóa đơn hoặc thực đơn nhóm đã gồm thuế/phí.

Tìm ứng viên hỗ trợ tiếng Việt có dấu/không dấu, từ ngắn như “bò” và nhóm đồ uống. Không mặc định gửi các dòng đầu thực đơn chỉ vì thứ tự ID. Trả lời tùy loại câu hỏi thay vì luôn dùng cùng mẫu tên–giá–tình trạng; phần gợi ý có thể dùng mô tả thật của nhà hàng.

Mô tả thực đơn không phải xác nhận an toàn dị ứng, chế độ ăn hay thành phần đầy đủ. Khi dữ liệu không đủ, chatbot vẫn hướng dẫn hỏi nhân viên; không đưa bảo đảm an toàn dựa trên tên món.

Mô tả seed hiện còn các câu giới thiệu chung. Cải thiện câu chữ không tạo ra thành phần/cách chế biến/đặc điểm mà Catalog chưa có; cần nhà hàng bổ sung mô tả thực tế để phần tư vấn chi tiết có nguồn.

## Ngữ cảnh và token

Giữ giới hạn ứng viên hiện tại (8), tối đa 3 gợi ý và lịch sử người dùng có giới hạn. Gemini nhận bảng món dạng `[key, name, category, price, canOrder, description]` và trạng thái hội thoại gọn. Prompt được rút ngắn, giữ các quy tắc về ngôn ngữ, tham chiếu món, ngân sách, dữ liệu không đáng tin và dị ứng. Không gửi toàn bộ database, lịch sử thanh toán hay chi phí nội bộ.

Đo bằng API `countTokens` của Gemini trên cùng câu hỏi và 8 món từ seed Sen Việt: **928 → 712 input token**, giảm **23,28%**. Đây là một ca so sánh có kiểm soát, không phải mức giảm trung bình hoặc toàn bộ chi phí mỗi lượt. Output, schema/thinking overhead và các câu hỏi khác có thể khác. Các nhánh trả lời trực tiếp dùng **0 lượt generateContent**.

Thông số đo nằm ở `TestResults/AIChatTokenComparison.json`; test HTTP kiểm tra dữ liệu request gửi Gemini trong `ClientContractTests` và không đưa API key vào body. Log `GeminiUsage` hiện có cho biết số token khi model thực sự sinh kết quả; không log key hoặc toàn bộ hội thoại.

Đã thử 7 câu qua Gateway → AI → Restaurant/Catalog thật trên SQL Server Docker và Gemini: 5 câu đi nhánh trực tiếp, 2 câu gọi model. Hai lần generateContent ghi nhận lần lượt 763/778 prompt token và 48/79 output token. Đây là số đo của các ca thử đó. Câu hỏi và câu trả lời đã bỏ token phiên nằm tại `TestResults/AIChatLive.json`.

## Cấu hình và triển khai

BE dùng `Gemini:Endpoint`, không phải `Gemini:BaseUrl`. Endpoint là `https://generativelanguage.googleapis.com`, không thêm `/v1beta` vì client tự ghép đường dẫn. Giữ API key trên server trong `.env`/cấu hình riêng, không đưa vào FE hoặc Git. Không đổi model trong đợt này.

Sau khi đưa code mới lên VPS, dùng đúng các file Compose đang triển khai. Ví dụ bộ demo Sen Việt có AI:

```bat
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.override.yaml -f compose.demo.yaml up -d --no-deps --build ai
```

Không cần reset database. Endpoint chat và response hiện tại được giữ nguyên. Healthcheck kiểm tra khả năng truy cập model; khi nghiệm thu vẫn phải gọi chat thực tế, không kết luận generateContent hoạt động chỉ từ trạng thái healthy.
