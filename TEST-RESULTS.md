# DeTai4 — Kiểm thử phân quyền

- Biên dịch sáu project .NET 10 với Npgsql và RabbitMQ.Client thật, không lỗi hoặc cảnh báo.
- 26/26 kiểm tra trong chế độ --roles đạt. Có kiểm tra quyền khách chưa đăng nhập, đăng ký, từ chối truy cập quản trị, cô lập danh sách và chi tiết đơn, từ chối hủy hoặc mở SSE cho đơn của người khác, đăng xuất và đăng nhập lại.
- Kiểm tra Chrome với API thật và PostgreSQL tạm. Quản trị viên thêm món, ngưng bán, lọc và hủy đơn thành công. Đăng xuất ở một tab làm tab quản trị thứ hai quay về màn hình khách. Khách trên màn hình 390 × 844 giữ được giỏ khi đăng ký, đặt và hủy đơn của mình. API từ chối món đã ngưng bán.
- Chạy migration hai lần trên cơ sở dữ liệu thử thành công. Dữ liệu Docker hiện có không bị thay đổi trong kiểm thử.

Phiên kiểm thử dùng PostgreSQL 19 tạm, OrderApi và Notification chạy bằng .NET, proxy HTTP cục bộ thay Nginx. Không truy cập được Docker Engine. Chưa chạy lại toàn bộ luồng RabbitMQ, KitchenWorker, chuyển Preparing → Ready và SSE thành công với tài khoản sau thay đổi này. Xem README để chạy cả hai chế độ Checks trên Docker.
