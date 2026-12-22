# Kiểm tra bản C# .NET 10

Đã biên dịch Shared, Notification và Checks bằng SDK 10.0.404 với RabbitMQ.Client 7.2.0. Cả 12 kiểm tra đầu vào và định dạng sự kiện đều đạt. Docker Compose đọc được cấu hình gồm tám dịch vụ.

Không có Npgsql trong cache và không truy cập được NuGet tại phiên chuyển đổi. Đã kiểm tra biên dịch trên bản sao tạm dùng DbProviderFactories thay cho lời gọi khởi tạo NpgsqlConnection. Bước đó chỉ kiểm tra cú pháp và kiểu dữ liệu phần còn lại. Mã giao dùng Npgsql thật.

Chưa xác minh build đầy đủ, kết nối PostgreSQL, RabbitMQ, giao diện, xử lý khi khởi động lại hay kiểm thử tích hợp C# vì không truy cập được Docker Engine. Xem các lệnh trong README. Kết quả kiểm thử của phiên bản cũ không áp dụng cho bản C#.
