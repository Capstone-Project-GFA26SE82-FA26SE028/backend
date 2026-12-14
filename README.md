# Smart Restaurant Backend (APSRP)

Hệ thống Backend cho nền tảng **Quản lý & Đặt món Nhà hàng Thông minh (DineLink / Smart Restaurant)**, được xây dựng theo kiến trúc **Microservices** trên nền tảng **.NET 9**. Toàn bộ lưu lượng từ Web, Mobile (Waiter/Inventory) và QR Guest đi qua một **API Gateway** duy nhất (REST API + Swagger + SignalR Realtime), giao tiếp nội bộ với các domain service qua **gRPC (Protobuf)** và tách biệt cơ sở dữ liệu **SQL Server** theo từng dịch vụ (Database-per-Service).

---

## Mục lục

- [1. Công nghệ sử dụng](#1-công-nghệ-sử-dụng)
- [2. Kiến trúc hệ thống & Microservices](#2-kiến-trúc-hệ-thống--microservices)
- [3. Cấu trúc thư mục](#3-cấu-trúc-thư-mục)
- [4. Yêu cầu môi trường](#4-yêu-cầu-môi-trường)
- [5. Cấu hình biến môi trường](#5-cấu-hình-biến-môi-trường)
- [6. Hướng dẫn khởi chạy với Docker Compose](#6-hướng-dẫn-khởi-chạy-với-docker-compose)
- [7. Tài khoản & Dữ liệu mẫu](#7-tài-khoản--dữ-liệu-mẫu)
- [8. Phát triển & Chạy Local (.NET CLI)](#8-phát-triển--chạy-local-net-cli)
- [9. Kiểm thử & CI/CD](#9-kiểm-thử--cicd)
- [10. Tài liệu kỹ thuật liên quan](#10-tài-liệu-kỹ-thuật-liên-quan)

---

## 1. Công nghệ sử dụng

| Thành phần | Công nghệ / Phiên bản |
| --- | --- |
| **Framework & Runtime** | .NET 9.0, ASP.NET Core |
| **Giao tiếp liên service** | gRPC (`Grpc.AspNetCore`, `Grpc.Net.ClientFactory`, `Google.Protobuf`) |
| **Realtime** | ASP.NET Core SignalR |
| **Cơ sở dữ liệu & ORM** | Microsoft SQL Server 2022, Entity Framework Core 8 (`8.0.24` - Database-First) |
| **Tài liệu API** | Swashbuckle / Swagger OpenAPI (`v1`) |
| **Xác thực & Bảo mật** | JWT Bearer, HttpOnly Guest Access Cookie (QR Session), Data Protection Keys, HMAC Webhook Verification |
| **Tích hợp bên thứ ba** | **PayOS** (Thanh toán QR/Chuyển khoản), **Lalamove** (Giao hàng Sandbox), **Cloudinary** (Lưu trữ ảnh/video), **Google Gemini API / Ollama** (Trợ lý AI) |
| **Container & CI/CD** | Docker, Docker Compose, GitHub Actions |

---

## 2. Kiến trúc hệ thống & Microservices

### Sơ đồ tổng quan

```mermaid
flowchart LR
    Client["Web / Mobile / QR Guest"] -->|HTTP REST & SignalR :5000| GW["ApiGateway"]

    GW -->|gRPC :5001| ID["Identity.API"]
    GW -->|gRPC :5002| RS["Restaurant.API"]
    GW -->|gRPC :5003| CT["Catalog.API"]
    GW -->|gRPC :5004| OR["Ordering.API"]
    GW -->|gRPC :5005| CS["Customer.API"]
    GW -->|gRPC :5006| IV["Inventory.API"]
    GW -->|gRPC :5007| BL["Billing.API"]
    GW -->|gRPC :5008| AI["AI.API"]

    ID --> DB1[("IdentityDb")]
    RS --> DB2[("RestaurantDb")]
    CT --> DB3[("CatalogDb")]
    OR --> DB4[("OrderingDb")]
    CS --> DB5[("CustomerDb")]
    IV --> DB6[("InventoryDb")]
    BL --> DB7[("BillingDb")]

    AI -.->|gRPC Read| RS
    AI -.->|gRPC Read| CT
    AI -.->|gRPC Read| OR
    AI -->|HTTPS| Gemini["Gemini API / Ollama"]
    BL -->|HTTPS| PayOS["PayOS"]
    OR -->|HTTPS| Lalamove["Lalamove"]
    CT & RS & ID -->|HTTPS| Cloud["Cloudinary"]
```

### Danh sách các Service

| Service | Thư mục nguồn | Cổng (Docker) | Database | Chức năng chính |
| --- | --- | --- | --- | --- |
| **API Gateway** | `Services/api_gateway/ApiGateway` | `5000` (HTTP) | — | Điểm truy cập duy nhất cho client, Swagger UI, ánh xạ REST ↔ gRPC, phát sự kiện SignalR Realtime. |
| **Identity Service** | `Services/identity_service` | `5001` (gRPC) | `IdentityDb` | Đăng nhập, JWT, quản lý phiên, người dùng, avatar, vai trò (RBAC), audit log, chuyển nhân sự (`StaffTransfer`), thông báo hệ thống. |
| **Restaurant Service** | `Services/restaurant_service` | `5002` (gRPC) | `RestaurantDb` | Hồ sơ & đăng ký nhà hàng, logo, khu vực, bàn, tạo/quét mã QR, phiên bàn (`TableSession`), xác thực khách (`GuestAccess`), đặt bàn (`Reservation`), yêu cầu phục vụ (`StaffCall`), phân công nhân sự. |
| **Catalog Service** | `Services/catalog_service` | `5003` (gRPC) | `CatalogDb` | Danh mục, thực đơn, món ăn, giá bán, nhóm tùy chọn (`OptionGroup`/`Option`), công thức & media chế biến (`Recipe`/`RecipeMedia`), kiểm tra điều kiện đặt món. |
| **Ordering Service** | `Services/ordering_service` | `5004` (gRPC) | `OrderingDb` | Giỏ hàng tại bàn & mang về, đặt món, xác nhận đơn, chuyển bàn, yêu cầu hủy món, điều phối trạm bếp & màn hình bếp (`KDS`), đơn mang về & giao hàng Lalamove. |
| **Customer Service** | `Services/customer_service` | `5005` (gRPC) | `CustomerDb` | Quản lý hồ sơ khách hàng, tích điểm/hạng thành viên (`Loyalty`), đánh giá & phản hồi (`Feedback`). |
| **Inventory Service** | `Services/inventory_service` | `5006` (gRPC) | `InventoryDb` | Nguyên liệu, đơn vị tính & quy đổi, phiếu nhập kho, quản lý lô hàng (`FIFO`), xuất kho, theo dõi biến động tồn kho & giá vốn nấu ăn. |
| **Billing Service** | `Services/billing_service` | `5007` (gRPC) | `BillingDb` | Chính sách thuế/phí, khuyến mãi & voucher, chuẩn bị/chốt hóa đơn, hóa đơn ghép (`JointBill`), thanh toán tiền mặt / thu hộ / **PayOS QR**, sổ quỹ & ca thu ngân (`CashShift`, `CashMovement`, `ShiftReport`), báo cáo doanh thu & hiệu suất. |
| **AI Service** | `Services/ai_service` | `5008` (gRPC) | — | Trợ lý AI tư vấn thực đơn theo phiên bàn và gợi ý món theo giỏ hàng (sử dụng **Gemini API** mặc định hoặc **Ollama** local). |

### Tổ chức nội bộ & Realtime

- **Kiến trúc 4 lớp trong mỗi domain service**:
  - `*.API`: Khai báo gRPC endpoints, interceptors (phân quyền & cô lập theo nhà hàng), health checks.
  - `*.BLL`: Xử lý nghiệp vụ, kiểm tra ràng buộc, điều phối `IUnitOfWork` và giao dịch.
  - `*.DAL`: `DbContext` (EF Core Database-First), `GenericRepository`, repository chuyên biệt cho từng entity.
  - `*.Common`: DTO, hằng số và cấu hình dùng nội bộ service.
- **SignalR Realtime Hubs** (qua API Gateway):
  - `/api/hubs/table-session` — Đồng bộ giỏ hàng, đơn hàng và phiên bàn.
  - `/api/hubs/notifications` — Thông báo cho nhân viên và hệ thống.
  - `/api/hubs/public-menu` — Cập nhật trạng thái thực đơn công khai.
  - `/api/hubs/restaurant-staff` — Kênh realtime cho Waiter, Kitchen (KDS), Cashier và Takeaway.

---

## 3. Cấu trúc thư mục

```text
Backend/
├── Backend.sln                     # Solution chính tổng hợp toàn bộ services, shared và tests
├── compose.yaml                    # Cấu hình Docker Compose cốt lõi (SQL Server, db-init, Gateway + 7 core services)
├── compose.override.yaml           # Tự động mở rộng thêm AI service khi chạy `docker compose up`
├── compose.ai.yaml                 # Định nghĩa container AI service và biến môi trường AI
├── compose.demo.yaml               # Ghi đè volume dữ liệu demo Sen Việt
├── compose.ollama.yaml             # Tùy chọn chạy LLM local bằng Ollama (yêu cầu NVIDIA GPU)
├── .env.example                    # Mẫu biến môi trường cho Docker Compose
├── Contracts/
│   └── Protos/                     # Các file hợp đồng gRPC (.proto) dùng chung giữa Gateway và Services
├── Services/
│   ├── api_gateway/ApiGateway/     # REST API Gateway, Swagger, SignalR Hubs
│   ├── identity_service/           # Identity.API, Identity.BLL, Identity.DAL, Identity.Common
│   ├── restaurant_service/         # Restaurant.API, Restaurant.BLL, Restaurant.DAL, Restaurant.Common
│   ├── catalog_service/            # Catalog.API, Catalog.BLL, Catalog.DAL, Catalog.Common
│   ├── ordering_service/           # Ordering.API, Ordering.BLL, Ordering.DAL, Ordering.Common
│   ├── customer_service/           # Customer.API, Customer.BLL, Customer.DAL, Customer.Common
│   ├── inventory_service/          # Inventory.API, Inventory.BLL, Inventory.DAL, Inventory.Common
│   ├── billing_service/            # Billing.API, Billing.BLL, Billing.DAL, Billing.Common
│   └── ai_service/                 # AI.API, AI.BLL, AI.Common + Protos/assistant.proto
├── Shared/
│   ├── Shared.Common/              # Helper, validation tiếng Việt, cấu hình chung
│   ├── Shared.Persistence/         # GenericRepository, IUnitOfWork dùng chung cho các DAL
│   └── RestaurantIsolation/        # Interceptor cô lập dữ liệu nhà hàng & Outbox workers
├── Tests/                          # Bộ kiểm thử đơn vị và tích hợp (9 test projects + Fixtures)
├── docker/
│   └── sql/
│       ├── schema/                 # Script tạo schema cho 7 database
│       ├── seed/                   # Dữ liệu mẫu khởi tạo & dữ liệu demo
│       ├── upgrades/               # Các script nâng cấp schema/dữ liệu idempotent
│       ├── init.sh                 # Entrypoint của container `db-init`
│       └── seed.sh                 # Script nạp dữ liệu seed an toàn
├── docs/                           # Tài liệu thiết kế, API guide, nghiệp vụ và SQL changelog
├── scripts/                        # Các script PowerShell kiểm thử hồi quy, AI benchmark và bootstrap Docker
└── .github/workflows/
    └── backend-ci.yml              # GitHub Actions CI (Build, Test, Unicode SQL, Reports, Concurrency, Demo Seed)
```

---

## 4. Yêu cầu môi trường

- **Chạy bằng Docker (Khuyến nghị):**
  - [Docker Desktop](https://www.docker.com/products/docker-desktop/) (chế độ Linux containers) & Docker Compose v2+.
  - Không cần cài đặt SQL Server hay .NET SDK trên máy nếu chỉ chạy qua Docker.
- **Phát triển / Build / Chạy Test Local:**
  - [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0).
  - PowerShell 7 (`pwsh`) nếu chạy các script kiểm thử tự động trong `scripts/`.
  - SQL Server 2022 hoặc LocalDB (chỉ cần cho các integration test SQL thật).

---

## 5. Cấu hình biến môi trường

Trước khi khởi chạy Docker Compose, sao chép file `.env.example` thành `.env` tại thư mục gốc `Backend/` (file `.env` đã được đưa vào `.gitignore`):

```powershell
Copy-Item .env.example .env
```

Điền đầy đủ các giá trị vào `.env`:

| Biến môi trường | Bắt buộc | Mô tả |
| --- | --- | --- |
| `SQL_SA_PASSWORD` | Có | Mật khẩu tài khoản `sa` của SQL Server trong Docker (đáp ứng độ phức tạp mật khẩu SQL Server). |
| `JWT_SECRET_KEY` | Có | Chuỗi bí mật ký JWT token (nên dài từ 32 ký tự trở lên). |
| `JWT_ISSUER`, `JWT_AUDIENCE` | Không | Mặc định: `backend-identity` và `backend-clients`. |
| `GATEWAY_HTTP_PORT` | Không | Cổng HTTP của API Gateway trên máy host (mặc định: `5000`). |
| `QR_MENU_BASE_URL` | Không | URL trang Frontend mở ra khi quét mã QR bàn (mặc định: `http://localhost:5173/menu`). |
| `CLOUDINARY_API_KEY`, `CLOUDINARY_API_SECRET` | Có | Thông tin xác thực Cloudinary dùng để upload ảnh món ăn, media công thức, logo nhà hàng và avatar. |
| `TAKEAWAY_SERVICE_KEY` | Khuyến nghị | Khóa chia sẻ nội bộ (32+ ký tự) giữa Ordering và Billing cho luồng đơn mang về. |
| `PAYOS_WEBHOOK_BASE_URL`, `PAYOS_RETURN_URL`, `PAYOS_CANCEL_URL` | Tùy chọn | URL công khai nhận webhook PayOS và URL điều hướng FE sau thanh toán. |
| `GEMINI_API_KEY` | Tùy chọn | API key cho `AI.API` (nếu không cấu hình, các service backend khác vẫn hoạt động bình thường; AI `/health/ready` trả `503`). |
| `LALAMOVE_*` | Tùy chọn | Cấu hình tích hợp giao hàng Lalamove Sandbox (`LALAMOVE_API_KEY`, `LALAMOVE_API_SECRET`, ...). |

> **Lưu ý:** Nếu chạy trực tiếp `AI.API` ngoài Docker, sao chép `Services/ai_service/AI.API/appsettings.Local.json.example` thành `appsettings.Local.json` (đã được gitignore) và điền `Gemini:ApiKey`.

---

## 6. Hướng dẫn khởi chạy với Docker Compose

### Chạy toàn bộ hệ thống (Core Backend + AI Service)

```powershell
# Kiểm tra cú pháp cấu hình (không in secrets)
docker compose config --quiet

# Build và khởi động toàn bộ containers
docker compose up -d --build

# Kiểm tra trạng thái các containers
docker compose ps -a
```

### Chạy riêng Core Backend (không bao gồm AI Service)

```powershell
docker compose -f compose.yaml up -d --build
docker compose -f compose.yaml ps -a
```

### Chạy với bộ dữ liệu Demo Sen Việt (dùng cho bảo vệ / demo)

`compose.demo.yaml` sử dụng volume SQL riêng (`backend-senviet-demo-v2-sql-data`) chứa dữ liệu mô phỏng nhà hàng **Sen Việt** và lịch sử giao dịch 31 ngày mà không ảnh hưởng đến volume dev hiện có:

```powershell
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.demo.yaml up -d --build
docker compose -p backend-senviet --env-file .env -f compose.yaml -f compose.demo.yaml ps -a
```

### Tùy chọn chạy AI Local bằng Ollama (yêu cầu NVIDIA GPU)

```powershell
$env:COMPOSE_FILE = "compose.yaml;compose.override.yaml;compose.ollama.yaml"
docker compose up -d --build
```

### Truy cập sau khi khởi động

- **API Gateway Base URL:** `http://localhost:5000`
- **Swagger UI:** `http://localhost:5000/swagger`
- **Khởi tạo DB (`db-init`):** Container `db-init` chạy một lần sau khi `sqlserver` đạt trạng thái `healthy` để tạo 7 database (`IdentityDb`, `RestaurantDb`, `InventoryDb`, `CatalogDb`, `OrderingDb`, `CustomerDb`, `BillingDb`), chạy các script nâng cấp trong `docker/sql/upgrades/` và nạp dữ liệu seed. Trạng thái `Exited (0)` của `db-init` là bình thường.
- **Health check:**
  - Các service domain có endpoint `/health/ready` trên cổng nội bộ để kiểm tra kết nối DB.
  - AI service có `/health/live` và `/health/ready` (kiểm tra cấu hình Gemini/Ollama); trong container kiểm tra bằng:
    ```powershell
    docker compose exec -T ai dotnet AI.API.dll --check-ready
    ```

### Lưu ý giữ dữ liệu Volume

- Dùng `docker compose down` để dừng các container nhưng **giữ nguyên dữ liệu** trong các volume (`sql-data`, `qr-images`, `payment-keys`, `ai-chat-keys`).
- **Không dùng `docker compose down -v`** nếu muốn bảo toàn database, ảnh QR và khóa mã hóa PayOS/AI.
- Thay đổi `SQL_SA_PASSWORD` trong `.env` không tự cập nhật mật khẩu SQL Server trong volume đã tạo trước đó.

---

## 7. Tài khoản & Dữ liệu mẫu

### Bộ seed mặc định (`compose.yaml`)

- **Mật khẩu chung:** `123`
- **Tài khoản theo vai trò:**
  - Admin: `admin@gmail.com`
  - Quản lý (Manager): `manager@gmail.com`
  - Phục vụ (Waiter): `waiter@gmail.com`
  - Thu ngân (Cashier): `cashier@gmail.com`
  - Bếp (Kitchen): `kitchen@gmail.com`
  - Kho (Inventory): `inventory@gmail.com`
- **Dữ liệu có sẵn:** Nhà hàng *Demo Restaurant*, khu `MAIN` với 3 bàn (`T01`–`T03`), 2 trạm bếp (`HOT`, `BAR`), món mẫu (*Steamed Rice*, *Iced Tea*) kèm option, công thức và nguyên liệu.

### Bộ seed Demo Sen Việt (`compose.demo.yaml`)

- **Mật khẩu chung:** `123`
- **Tài khoản tiêu biểu:** `admin@sen-viet.test`, `manager@sen-viet.test`, `cashier1@sen-viet.test`, `waiter1@sen-viet.test`, `kitchen1@sen-viet.test` (`HOT`), `kitchen2@sen-viet.test` (`BAR`), `kitchen6@sen-viet.test` (`COLD`), `inventory@sen-viet.test`, `platform-admin@sen-viet.test`.
- Xem chi tiết kịch bản và toàn bộ tài khoản tại [docs/demo-sen-viet.md](docs/demo-sen-viet.md).

---

## 8. Phát triển & Chạy Local (.NET CLI)

```powershell
# Khôi phục gói NuGet
dotnet restore Backend.sln

# Build toàn bộ solution
dotnet build Backend.sln

# Chạy từng service (hoặc cấu hình Multiple Startup Projects trong Visual Studio qua Backend.sln)
dotnet run --project Services/api_gateway/ApiGateway
dotnet run --project Services/identity_service/Identity.API
# ... các service còn lại
```

> **Quy ước mã nguồn:** Xem [AGENTS.md](AGENTS.md) và [docs/development.md](docs/development.md) về phong cách code C# (Allman braces), kiến trúc phân tầng theo từng model và quy trình cập nhật schema Database-First.

---

## 9. Kiểm thử & CI/CD

### Chạy Unit & Integration Tests (.NET)

Solution bao gồm 9 test projects trong thư mục `Tests/`:
`Foundation.Tests`, `Identity.Tests`, `Restaurant.Tests`, `Catalog.Tests`, `Ordering.Tests`, `Customer.Tests`, `Inventory.Tests`, `Billing.Tests`, `AI.Tests`.

```powershell
# Chạy toàn bộ test suite trong solution
dotnet test Backend.sln --configuration Release

# Chạy test cho một service cụ thể (ví dụ AI hoặc Billing)
dotnet test Tests/AI.Tests/AI.Tests.csproj
dotnet test Tests/Billing.Tests/Billing.Tests.csproj
```

### Kiểm thử hồi quy Docker & End-to-End (`scripts/`)

Yêu cầu Docker Engine đang chạy Linux containers và PowerShell 7 (`pwsh`):

- **Kiểm tra nâng cấp & lưu trữ tiếng Việt (Unicode SQL):**
  ```powershell
  pwsh -File scripts/Test-UnicodeDockerBootstrap.ps1 -VerifyEf
  ```
- **Kiểm tra khởi tạo & nâng cấp schema Billing:**
  ```powershell
  pwsh -File scripts/Test-BillingDockerBootstrap.ps1
  ```
- **Kiểm tra dữ liệu Demo Sen Việt & luồng API thực tế:**
  ```powershell
  pwsh -File scripts/Test-DemoSeed.ps1
  ```
- **Kiểm tra báo cáo nhà hàng & tranh chấp hóa đơn ghép:**
  ```powershell
  pwsh -File scripts/Test-RestaurantReports.ps1
  pwsh -File scripts/Test-JointBillConcurrency.ps1
  ```
- **Kiểm tra trợ lý AI qua API Gateway:**
  ```powershell
  .\scripts\Test-AI.ps1 -Gateway http://localhost:5000 -SessionId <session-guid> -CartId <cart-guid> -CookieFile <cookie-json>
  ```

### CI Pipeline

Workflow [backend-ci.yml](.github/workflows/backend-ci.yml) trên GitHub Actions tự động chạy khi push/PR vào nhánh `main` và `dev`, bao gồm các job:
1. `build-and-test`: Restore, Build Release và chạy toàn bộ `Backend.sln` tests.
2. `unicode-sql`: Kiểm tra bootstrap SQL tươi/nâng cấp và mapping Unicode EF Core.
3. `restaurant-reports`: Kiểm thử hồi quy báo cáo qua Gateway trên Docker.
4. `sen-viet-demo-seed`: Kiểm tra tính toàn vẹn seed tĩnh và luồng API Sen Việt thực tế.
5. `joint-bill-concurrency`: Kiểm thử đồng thời (concurrency) trên SQL Server cho hóa đơn ghép.

---

## 10. Tài liệu kỹ thuật liên quan

| Chủ đề | Tài liệu |
| --- | --- |
| Hướng dẫn toàn bộ HTTP API | [docs/api-guide.md](docs/api-guide.md) |
| Phân quyền & Vai trò hệ thống | [docs/backend-permissions.md](docs/backend-permissions.md), [docs/role-management.md](docs/role-management.md) |
| Chi tiết Docker & Cấu hình | [docs/docker.md](docs/docker.md) |
| Hướng dẫn phát triển nghiệp vụ | [docs/development.md](docs/development.md) |
| Nhật ký thay đổi SQL & ERD | [docs/database-change-log.md](docs/database-change-log.md) |
| Quản lý nhà hàng, bàn, QR & phiên bàn | [docs/restaurant-management.md](docs/restaurant-management.md), [docs/qr-management.md](docs/qr-management.md), [docs/table-sessions.md](docs/table-sessions.md) |
| Thực đơn, tùy chọn & công thức (Cloudinary) | [docs/catalog-menu.md](docs/catalog-menu.md), [docs/catalog-options.md](docs/catalog-options.md), [docs/catalog-recipes.md](docs/catalog-recipes.md), [docs/cloudinary.md](docs/cloudinary.md) |
| Đặt món & Màn hình bếp (KDS) | [docs/ordering.md](docs/ordering.md), [docs/kitchen-stations.md](docs/kitchen-stations.md), [docs/kitchen-kds.md](docs/kitchen-kds.md) |
| Quản lý kho & Xuất nhập FIFO | [docs/inventory.md](docs/inventory.md), [docs/inventory-fifo.md](docs/inventory-fifo.md), [docs/inventory-units.md](docs/inventory-units.md) |
| Thanh toán PayOS, Hóa đơn & Báo cáo | [docs/payos-redirects.md](docs/payos-redirects.md), [docs/cashier-joint-bills.md](docs/cashier-joint-bills.md), [docs/restaurant-performance-reports.md](docs/restaurant-performance-reports.md) |
| Khách hàng & Tích điểm Loyalty | [docs/customer-loyalty.md](docs/customer-loyalty.md) |
| Ngữ cảnh hội thoại Trợ lý AI | [docs/ai-chat-context.md](docs/ai-chat-context.md) |
| Kịch bản & Tài khoản Demo Sen Việt | [docs/demo-sen-viet.md](docs/demo-sen-viet.md) |
