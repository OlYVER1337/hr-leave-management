# HR Leave Management

Hệ thống quản lý nhân sự và nghỉ phép, gồm ba backend .NET 10 (HR, Leave, Agent), frontend React/TypeScript và hạ tầng SQL Server, Redis, Docker Compose.

## Trạng thái

- Agent HR Leave đã được tích hợp vào **master** qua [PR #31](https://github.com/OlYVER1337/hr-leave-management/pull/31), squash commit **645f925**.
- Clean-environment deployment và kiểm thử thủ công các luồng Employee, Manager, HR, Agent đã được xác nhận trên môi trường local ngày 10/12/2026.
- Chưa có bằng chứng deployment hoặc nghiệm thu production.

## Kiến trúc tóm tắt

| Thành phần | Trách nhiệm |
|---|---|
| Web | React, TypeScript, Vite; Nginx proxy tới các API |
| HR Service | Tài khoản, nhân viên, phòng ban, role assignment, chính sách và ngày lễ |
| Leave Service | Đơn nghỉ, số dư, phân bổ theo năm và lịch sử |
| Agent Service | Gemini + MCP Stateless; tra cứu và chuẩn bị đề xuất thao tác có xác nhận |
| HR_DB / Leave_DB | Hai database SQL Server do HR và Leave sở hữu độc lập |
| Redis | Cache catalog và distributed chat rate limit; không phải nguồn dữ liệu nghiệp vụ |

HR quản lý permission và data scope. Các scope đang dùng là Self, Team, All. Agent dùng quyền hiện hành từ HR; thao tác ghi chỉ thực hiện sau khi người dùng bấm xác nhận trên thẻ đề xuất.

## Bắt đầu nhanh

**Yêu cầu:** Docker Desktop hoặc Docker Engine + Docker Compose; kết nối Internet ở lần build đầu. Không cần cài .NET hoặc Node.js nếu chỉ chạy stack bằng Docker.

1. Clone repository và tạo cấu hình local:

   ~~~powershell
   git clone https://github.com/OlYVER1337/hr-leave-management.git
   Set-Location .\hr-leave-management
   Copy-Item .env.example .env
   notepad .env
   ~~~

2. Chỉnh các biến trong .env:
   - Đặt SA_PASSWORD đủ mạnh và JWT_KEY ngẫu nhiên, tối thiểu 32 ký tự.
   - Đặt GEMINI_API_KEY để Agent Service khởi động; GEMINI_MODEL mặc định là gemini-3.1-flash-lite.
   - Trên database mới, bật INITIAL_HR_ENABLED=true và điền thông tin HR.
   - Nếu cần dữ liệu demo API, bật DEMO_DATA_ENABLED=true và điền email/mật khẩu Manager, Employee.
   - Giữ VITE_DEMO_MODE=false để Web gọi API thật.

   Chỉ dùng dữ liệu giả/test với Google AI Studio Free Tier; không gửi dữ liệu nhân viên thật qua key Free Tier. Không commit .env hoặc API key.

3. Build và khởi chạy:

   ~~~powershell
   docker compose up --build -d
   docker compose ps
   ~~~

4. Kiểm tra dịch vụ:

   ~~~powershell
   Invoke-RestMethod http://localhost:8081/health
   Invoke-RestMethod http://localhost:8082/health
   Invoke-RestMethod http://localhost:8083/health/ready
   ~~~

5. Mở [http://localhost:3000](http://localhost:3000) và đăng nhập bằng tài khoản đã cấu hình.

### Địa chỉ local

| Thành phần | Địa chỉ |
|---|---|
| Web | [http://localhost:3000](http://localhost:3000) |
| HR API / Swagger | http://localhost:8081 / http://localhost:8081/swagger |
| Leave API / Swagger | http://localhost:8082 / http://localhost:8082/swagger |
| Agent API / readiness | http://localhost:8083 / http://localhost:8083/health/ready |
| SQL Server | localhost,1433 |
| Redis | localhost:6379 |

Swagger/OpenAPI chỉ bật trong Development.

## Demo mode và API mode

- **Demo mode** (VITE_DEMO_MODE=true): dữ liệu mẫu lưu trong trình duyệt, không ghi SQL Server; Agent không hoạt động. Tài khoản mẫu chỉ dùng khi giao diện hiển thị nhãn Chế độ dùng thử.
- **API mode** (VITE_DEMO_MODE=false): dùng HR, Leave, Agent, SQL Server và Redis thật. Thay đổi biến VITE_* cần build lại Web.

## Chạy kiểm thử

Backend — .NET 10 SDK:

~~~powershell
dotnet test src\agent-service\AgentService.slnx
dotnet test src\hr-service\HrService.slnx
dotnet test src\leave-service\LeaveService.slnx
~~~

Frontend — Node.js 20+ và npm:

~~~powershell
Push-Location src\web
npm ci
npm audit
npm test -- --run
npm run build
Pop-Location
~~~

Có thể chạy frontend trong Node 20 Docker container nếu máy không cài npm. Một số integration test cần SQL Server/Redis riêng cho kiểm thử; xem [hướng dẫn xác minh và benchmark](docs/testing/dynamic-authorization-validation.md). Không chạy test hoặc seed trên database có dữ liệu cần giữ.

## Lệnh Docker thường dùng

~~~powershell
docker compose ps
docker compose logs --tail 100 hr-service leave-service agent-service web
docker compose down
~~~

docker compose down giữ dữ liệu trong volumes. Chỉ dùng docker compose down -v khi chủ động xóa dữ liệu local.

## Tài liệu

- [Mục lục tài liệu](docs/README.md)
- [Hướng dẫn sử dụng](docs/USER-GUIDE.md)
- [Tài liệu bàn giao](docs/HANDOFF.md)
- [API reference](docs/API_REFERENCE.md)
- [System design](docs/architecture/SYSTEM_DESIGN.md)
- [Dynamic Authorization](docs/architecture/AUTHORIZATION_DESIGN.md)
- [Database design](docs/architecture/DATABASE_DESIGN.md)
- [Agent design](docs/architecture/AGENT_DESIGN.md)
- [Demo, kiểm thử và nghiệm thu](docs/testing/demo-and-acceptance.md)
- [Backlog](docs/planning/BACKLOG.md)
