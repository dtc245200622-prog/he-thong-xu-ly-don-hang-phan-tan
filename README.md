# Hệ thống xử lý đơn hàng và thông báo trạng thái phân tán

Triển khai **Đề tài 01** với kiến trúc phân tán gồm các service chạy độc lập, giao tiếp bất đồng bộ qua **RabbitMQ**, lưu trữ bền vững trên **SQL Server** (kết hợp **Transactional Outbox** để đảm bảo không mất sự kiện), và đẩy thông báo thời gian thực đến trình duyệt qua **SignalR**.

## 1. Kiến trúc hệ thống

```mermaid
flowchart LR
    Client["Web Client<br/>(localhost:5100)"]
    OrderApi["Order API<br/>(localhost:5001)<br/>+ Outbox Publisher"]
    SqlServer[("SQL Server<br/>(localhost:1433)")]
    RabbitMQ[["RabbitMQ<br/>(5672 / UI: 15672)"]]
    Worker["Order Worker<br/>+ Outbox Publisher"]
    Notify["Notification Service<br/>(localhost:5002)<br/>SignalR Hub"]

    Client -->|"POST /orders, GET /orders"| OrderApi
    OrderApi -->|"Save Order + Outbox"| SqlServer
    OrderApi -->|"Publish order.created"| RabbitMQ
    RabbitMQ -->|"Consume order.created.queue"| Worker
    Worker <-->|"Read / Update Status + Outbox"| SqlServer
    Worker -->|"Publish order.status.changed"| RabbitMQ
    RabbitMQ -->|"Consume order.status.changed"| Notify
    Notify -->|"SignalR /hubs/orders"| Client
```

### Luồng trạng thái đơn hàng

```text
Pending -> Processing -> Completed
                      -> Failed
```

## 2. Cấu trúc thư mục

```text
├── docker-compose.yml                  # Chạy toàn bộ hệ thống bằng Docker
├── OrderSystem.sln
├── client/                             # Web Dashboard (HTML/CSS/JS + SignalR)
│   ├── index.html
│   ├── styles.css
│   ├── app.js
│   ├── config.js
│   └── Dockerfile
├── src/
│   ├── OrderSystem.Contracts/          # DTO, Enum, Integration Events, Validator, RabbitMQ helper
│   ├── OrderSystem.Infrastructure/     # EF Core DbContext, Entities, DatabaseInitializer, Outbox Worker
│   ├── OrderSystem.OrderApi/           # REST API tạo & tra cứu đơn hàng (port 5001)
│   ├── OrderSystem.OrderWorker/        # Background Worker xử lý đơn hàng bất đồng bộ
│   └── OrderSystem.NotificationService/# Consumer + SignalR Hub thông báo real-time (port 5002)
└── tests/
    └── OrderSystem.SmokeTest/          # Unit checks + tùy chọn kiểm thử E2E (--e2e)
```

## 3. Điểm nổi bật kỹ thuật

- **Transactional Outbox Pattern**: Khi `OrderApi` tạo đơn hoặc `OrderWorker` chuyển trạng thái, bản ghi `Orders`, `OrderStatusHistories` và `OutboxMessages` được lưu trong cùng một giao dịch cơ sở dữ liệu. Mỗi service có cột `SourceService` riêng (`OrderApi` / `OrderWorker`) để relay không bị xung đột.
- **RabbitMQ Topology bền vững & Dead-Letter Queue (DLQ)**:
  - Topic Exchange: `orders.events`
  - Dead-Letter Exchange: `orders.dlx`
  - Queues:
    - `order.created.queue` → lỗi quá `MaxRetries` hoặc JSON sai sẽ chuyển sang `order.created.dlq`
    - `order.status.changed.notification.queue` → DLQ: `order.status.changed.dlq`
  - Manual ACK/NACK, Persistent delivery mode, Publisher Confirms, Automatic Recovery.
- **Idempotency & Optimistic Concurrency**: Worker bỏ qua đơn hàng đã ở trạng thái kết thúc (`Completed` / `Failed`) để tránh xử lý trùng; bảng `Orders` có cột `RowVersion`.
- **SignalR real-time**: Hub `/hubs/orders` phát sự kiện `OrderStatusChanged` tới toàn bộ client và `OrderStatusChangedForOrder` tới group `order-{orderId}` (qua `JoinOrderGroup` / `LeaveOrderGroup`).

## 4. Cách chạy hệ thống

### Cách 1: Chạy toàn bộ bằng Docker Compose (Khuyên dùng)

Yêu cầu: Docker Desktop đang chạy (RAM tối thiểu khuyến nghị cho SQL Server: 2GB+).

```bash
cp .env.example .env
docker compose up --build -d
```

Sau khi các container sẵn sàng:

| Thành phần | URL |
|---|---|
| Web Client Dashboard | http://localhost:5100 |
| Order API | http://localhost:5001 |
| Order API Health | http://localhost:5001/health |
| Order API OpenAPI | http://localhost:5001/openapi/v1.json |
| Notification Service Health | http://localhost:5002/health |
| SignalR Hub | http://localhost:5002/hubs/orders |
| RabbitMQ Management UI | http://localhost:15672 (`guest` / `guest`) |

Dừng hệ thống:

```bash
docker compose down
```

### Cách 2: Chạy local bằng .NET SDK 10

1. Khởi chạy SQL Server (`localhost:1433`, mật khẩu mặc định trong `appsettings.json` là `OrderSystem@123!`) và RabbitMQ (`localhost:5672`). Có thể chạy riêng hạ tầng bằng Docker:

```bash
docker compose up -d sqlserver rabbitmq
```

2. Chạy từng service ở các terminal riêng biệt:

```bash
dotnet run --project src/OrderSystem.OrderApi
dotnet run --project src/OrderSystem.OrderWorker
dotnet run --project src/OrderSystem.NotificationService
```

3. Mở `client/index.html` bằng static server bất kỳ (VD: `npx serve client -l 5100` hoặc extension Live Server) và truy cập `http://localhost:5100`.

## 5. API tối thiểu & mở rộng

| Method | Endpoint | Mô tả |
|---|---|---|
| `POST` | `/orders` | Tạo đơn hàng mới (`Pending`), ghi lịch sử & đưa sự kiện `order.created` vào Outbox |
| `GET` | `/orders?status=&search=&page=1&pageSize=20` | Tra cứu danh sách đơn hàng (lọc, tìm kiếm, phân trang) |
| `GET` | `/orders/{id}` | Xem chi tiết đơn hàng, sản phẩm và lịch sử chuyển trạng thái |
| `GET` | `/orders/stats` | Thống kê số lượng đơn theo trạng thái và doanh thu hoàn tất |
| `GET` | `/health` | Kiểm tra trạng thái hoạt động của service |
| `GET` | `/notifications/recent` | (Notification Service) 50 thông báo trạng thái gần nhất |

### Ví dụ request `POST /orders`

```bash
curl -X POST http://localhost:5001/orders \
  -H "Content-Type: application/json" \
  -d '{
    "customerName": "Nguyễn Văn An",
    "customerEmail": "an@example.com",
    "note": "Giao giờ hành chính",
    "items": [
      { "productName": "Bàn phím cơ Keychron K2", "quantity": 1, "unitPrice": 1850000 },
      { "productName": "Chuột không dây", "quantity": 2, "unitPrice": 450000 }
    ]
  }'
```

## 6. Cách kiểm thử cả luồng `Completed` và `Failed`

Worker xử lý bất đồng bộ với độ trễ mô phỏng mặc định `2500ms` (`OrderProcessing__ProcessingDelayMs`) để dễ quan sát trạng thái chuyển trực tiếp trên UI:

- **Luồng `Completed`**: tạo đơn hàng bình thường (hoặc nhấn nút **Mẫu thành công** trên Web Client).
- **Luồng `Failed`**: thoả mãn một trong các điều kiện sau (hoặc nhấn nút **Mẫu thất bại** trên Web Client):
  - Tên sản phẩm chứa `OUT_OF_STOCK`, `FAIL`, `HET_HANG` hoặc `HẾT HÀNG`
  - Số lượng một sản phẩm > `100` (`OrderProcessing__MaxQuantityPerItem`)
  - Email khách hàng kết thúc bằng `@fail.test`
  - Hoặc bật tỷ lệ lỗi ngẫu nhiên bằng biến môi trường `OrderProcessing__RandomFailureRate=0.2`

## 7. Kiểm thử tự động

Chạy unit checks (validator, state machine, JSON serialization, CorrelationId):

```bash
dotnet run --project tests/OrderSystem.SmokeTest
```

Chạy kiểm thử tích hợp end-to-end khi toàn bộ hệ thống đang hoạt động:

```bash
dotnet run --project tests/OrderSystem.SmokeTest -- --e2e
```

## 8. Truy vết phân tán, cấu hình môi trường & khả năng phục hồi

- **Correlation ID (`X-Correlation-ID`)**: `OrderApi` tiếp nhận hoặc tự sinh `X-Correlation-ID`, gắn vào `OrderCreatedEvent`, truyền qua `Outbox` → `RabbitMQ` → `OrderWorker` → `OrderStatusChangedEvent` → `NotificationService` (SignalR), giúp lần vết trọn vẹn một đơn hàng trên log tất cả service.
- **Tách cấu hình môi trường**: toàn bộ mật khẩu, port và tham số xử lý (`SQL_SA_PASSWORD`, `SQL_PORT`, `RABBITMQ_USER`, `RABBITMQ_PASS`, `ORDER_API_PORT`, `NOTIFICATION_PORT`, `WEB_PORT`, `PROCESSING_DELAY_MS`, `MAX_QUANTITY_PER_ITEM`, `RANDOM_FAILURE_RATE`, `OUTBOX_POLL_INTERVAL_MS`) được tách vào `.env.example` / `.env`.
- **Docker Network & Health Checks**: toàn bộ container chạy chung trên bridge network `ordersystem-net` và giao tiếp qua service name (`sqlserver`, `rabbitmq`, `order-api`, `notification-service`). Các service `sqlserver`, `rabbitmq`, `order-api` và `notification-service` đều có healthcheck; `/health` của `NotificationService` phản ánh trực tiếp trạng thái kết nối RabbitMQ (`healthy` / `degraded`).
- **Khả năng phục hồi**: Transactional Outbox đảm bảo không mất sự kiện khi RabbitMQ tạm dừng; consumer dùng retry + DLQ và độ trễ backoff trước khi requeue khi gửi SignalR lỗi tạm thời.
