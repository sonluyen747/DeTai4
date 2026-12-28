# Đề tài 04 • Bếp Nhà

Ứng dụng đặt món và theo dõi bếp. Bốn dịch vụ C# chạy độc lập trên .NET 10. OrderApi và Notification sử dụng ASP.NET Core Minimal API. KitchenWorker và Outbox chạy BackgroundService. Web dùng HTML, CSS và JavaScript qua Nginx.

## Chạy trên Windows

Mở Docker Desktop ở chế độ Linux containers. Tại thư mục chứa DeTai4.slnx, chạy trong PowerShell:

```powershell
docker compose config --quiet
docker compose up -d --build
docker compose ps -a
```

Mở [Bếp Nhà](http://localhost:8080). Chờ [API](http://localhost:3000/health) và [Notification](http://localhost:3001/health) trả ok. Container migrate kết thúc với mã 0 là bình thường. RabbitMQ Management tại http://localhost:15672 dùng app / app theo mặc định. Xem log với `docker compose logs -f api outbox worker notification`. Dừng bằng `docker compose down` để giữ dữ liệu.

Bản chuyển đổi dùng lại project Compose detai4, postgres-data, rabbit-data, schema và tên hàng đợi. Chờ bếp xử lý xong đơn đang chạy trước khi thay phiên bản. Giữ mật khẩu cũ nếu dùng lại volume. Không dùng down -v. Tệp compose.yaml cũ phải được thay bằng docker-compose.yml. Git patch thực hiện việc này. Những thư mục dist và node_modules cũ không tham gia build.

Cấu hình mặc định nằm trong docker-compose.yml. Có thể sao chép .env.example thành .env để chỉnh cổng ngoài, thời gian chờ, thời gian nấu, chu kỳ đọc outbox và số lần thử. Dùng mật khẩu demo gồm chữ và số để tương thích URI. Các biến ConnectionStrings__Orders, AMQP_URL, API_URL và ASPNETCORE_HTTP_PORTS được truyền riêng cho từng container. Mỗi dịch vụ có Dockerfile riêng, build context là thư mục gốc.

## Tài khoản và phân quyền

- Khách chưa đăng nhập có thể xem thực đơn và chọn món vào giỏ. Chọn **Đăng nhập → Chưa có tài khoản? Đăng ký** để tạo tài khoản khách. Tên đăng nhập gồm 3–32 chữ Latin không dấu, số, dấu chấm, gạch dưới hoặc gạch ngang. Mật khẩu dài 8–128 ký tự. Đăng ký xong, giỏ vẫn còn để xác nhận đặt món.
- Khách đã đăng nhập chỉ xem, theo dõi và hủy đơn đang chờ của chính mình. Tên người nhận trên đơn không quyết định quyền truy cập.
- Đăng nhập bằng tên **admin** và giá trị ADMIN_PASSWORD từ tệp .env để xem bảng quản trị. Nhấn thẻ trạng thái để lọc đơn, chọn một đơn để xem chi tiết hoặc hủy khi còn chờ. Có thể thêm món, sửa giá và bỏ chọn **Đang bán** để ngưng bán. Các đơn trước đó giữ nguyên tên và giá lúc đặt.
- Lần đầu tải dự án về máy khác, tạo .env từ .env.example nếu chưa có tệp này và đặt ADMIN_PASSWORD riêng dài 10–128 ký tự trước khi chạy Compose. Không đưa .env lên GitHub. Nếu chưa cấu hình, API không khởi tạo admin mới. Khi đổi mật khẩu, chạy lại docker compose up -d --build để thay mật khẩu và thu hồi phiên quản trị cũ.
- Migration 002_accounts.sql bổ sung tài khoản, phiên đăng nhập và quyền sở hữu đơn. Những đơn cũ chưa xác định được chủ chỉ hiển thị cho quản trị viên. Mật khẩu được băm bằng ASP.NET Core Identity. Cookie HttpOnly có hạn 8 giờ. Dùng hai cửa sổ thường và ẩn danh nếu muốn demo hai vai trò cùng lúc.

## Kiến trúc

```mermaid
flowchart LR
  Web[Web qua Nginx] -->|REST| API[OrderApi]
  API -->|Đơn và outbox cùng giao dịch| DB[(PostgreSQL)]
  DB --> Relay[Outbox]
  Relay -->|Confirm và mandatory| MQ[RabbitMQ]
  MQ -->|kitchen.orders| K[KitchenWorker]
  K -->|Trạng thái và outbox| DB
  MQ -->|notifications.events| N[Notification]
  N -->|Kiểm tra mã đơn| API
  N -->|SSE| Web
```

- API tạo Pending v1, lưu tên và giá từng món tại thời điểm đặt. Hủy và bắt đầu nấu cùng yêu cầu trạng thái Pending trong UPDATE. Chỉ một bên có thể tăng version và ghi sự kiện. Hủy thành công tạo Cancelled v2.
- Outbox khóa bản ghi chưa gửi theo sequence. Pending gửi tới bếp và mọi thay đổi gửi qua exchange orders.events. Chỉ đánh dấu gửi sau khi RabbitMQ xác nhận định tuyến. Phát lại có thể xảy ra nếu mất kết nối trước commit.
- Một worker, prefetch 1, ACK thủ công. Đơn Preparing v2 tiếp tục từ preparing_at, đơn Ready v3 và Cancelled được bỏ qua. Lỗi lặp lại chuyển kitchen.dead, sự kiện sai định dạng chuyển notifications.dead. Khi mất kết nối, dịch vụ thử kết nối lại.
- Notification lọc theo UUID. Trình duyệt lấy snapshot khi mở lại SSE, bỏ sự kiện cũ và kiểm tra API mỗi 5 giây. Nếu HTTP 503 làm EventSource đóng hẳn, trình duyệt thử mở lại sau 2,5 giây.
- Demo một instance mỗi dịch vụ. Danh sách hiển thị tối đa 200 đơn gần nhất trong phạm vi được phép. Notification chuyển cookie đến API để kiểm tra quyền trước khi mở SSE và trước khi gửi dữ liệu.

## API và demo

GET /menu, POST /orders, GET /orders, GET /orders/{id}, POST /orders/{id}/cancel trên cổng 3000. GET /events/orders/{id} trên cổng 3001. Qua Nginx thêm /api trước REST. Mã lỗi 400 cho dữ liệu sai, 404 cho đơn không tồn tại, 409 khi không thể hủy. Lỗi có error.code và error.message.

```powershell
$headers = @{'X-Bep-Request'='1'}
$auth = @{username=('demo'+[Guid]::NewGuid().ToString('N').Substring(0,8)); password=[Guid]::NewGuid().ToString('N')} | ConvertTo-Json
Invoke-RestMethod http://localhost:3000/auth/register -Method Post -Headers $headers -ContentType application/json -Body $auth -SessionVariable session
$body = '{"customerName":"Son","items":[{"menuItemId":1,"quantity":2}]}'
$order = Invoke-RestMethod http://localhost:3000/orders -Method Post -Headers $headers -WebSession $session -ContentType application/json -Body $body
Invoke-RestMethod "http://localhost:3000/orders/$($order.id)" -WebSession $session
```

POST /auth/register, POST /auth/login, GET /auth/me và POST /auth/logout quản lý phiên. Mọi POST/PUT cần header X-Bep-Request với giá trị 1. Cookie phiên phải đi cùng các yêu cầu đơn hàng và SSE. API trả 401 nếu thiếu phiên, 403 khi khách truy cập quản trị, 404 khi tra cứu đơn của người khác. GET và POST /admin/menu, PUT /admin/menu/{id} dành cho quản trị viên. Dữ liệu món gồm name, description, category, price và available.

Đặt hai đơn liên tiếp trên web. Hủy đơn thứ hai trong lúc đơn đầu đang chế biến. Đợi đơn đầu Sẵn sàng, tải lại và tra cứu theo UUID. Thử tắt rồi mở mạng để kiểm tra kết nối lại. Khi demo khôi phục, dùng docker compose restart worker trong lúc Preparing và kiểm tra Ready v3. Dùng docker compose stop rabbitmq rồi start rabbitmq để kiểm tra outbox.

## Kiểm thử với .NET 10 SDK

```powershell
dotnet build DeTai4.slnx
dotnet run --project Checks
# Sau khi Docker sẵn sàng, dùng cấu hình thời gian mặc định
dotnet run --project Checks -- http://localhost:8080/
dotnet run --project Checks -- http://localhost:8080/ --roles
```

Chế độ --roles tạo hai tài khoản và một đơn để kiểm tra quyền truy cập chéo, SSE và đăng xuất. Lệnh không có --roles tạo một tài khoản và hai đơn thử trong database đang chạy, kiểm tra REST, hủy khi Pending, 409 khi Preparing và SSE đến Ready. Chạy lúc bếp rảnh. Xem TEST-RESULTS.md về phạm vi đã xác minh.
