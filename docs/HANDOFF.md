# Tài liệu bàn giao

*Cập nhật: 10/12/2026*

## 1. Trạng thái source và nghiệm thu

- Repository: [OlYVER1337/hr-leave-management](https://github.com/OlYVER1337/hr-leave-management)
- PR #31 — Agent HR Leave — đã merge vào master bằng Squash and merge, commit **645f925e8ec65fd20800b478a6ea6cf58a6ab79a**.
- Clean-environment deployment và kiểm thử thủ công các luồng Employee, Manager, HR, Agent đã được xác nhận ngày 10/12/2026 trên Compose project local cô lập hr-leave-e2e.
- Đây là nghiệm thu local; **chưa có production deployment hoặc production sign-off**.

## 2. Tiếp nhận và chạy local

Hướng dẫn setup đầy đủ, biến môi trường, seed tài khoản, lệnh Docker và health endpoints được duy trì tại [README dự án](../README.md). Tóm tắt:

~~~powershell
Copy-Item .env.example .env
# Chỉnh SA_PASSWORD, JWT_KEY, GEMINI_API_KEY và tài khoản seed trong .env
docker compose up --build -d
docker compose ps
~~~

Web: http://localhost:3000

| Service | Host endpoint |
|---|---|
| HR | http://localhost:8081/health |
| Leave | http://localhost:8082/health |
| Agent | http://localhost:8083/health/ready |
| HR Swagger | http://localhost:8081/swagger (Development) |
| Leave Swagger | http://localhost:8082/swagger (Development) |

Dùng docker compose down để dừng và giữ volumes. Không thêm -v nếu cần giữ dữ liệu.

## 3. Kết quả kiểm thử đã ghi nhận

Các lượt chạy ngày 10/12/2026 do người dùng cung cấp:

| Solution | Revision kiểm thử | Kết quả |
|---|---|---:|
| Agent Service | b1a8a709648c0773d4fe82e7ea0d99e208055e24 | 282/282 passed |
| HR Service | a8e7b24013a0ea331ac8ad7965fbe3fccea0e794 | 245/245 passed |
| Leave Service | a8e7b24013a0ea331ac8ad7965fbe3fccea0e794 | 182/182 passed |
| Web | Node 20; lockfile fix 1740d004e06e92d818780f02d9bc524fdfdede3f | 138/138 passed, 21 files |

Các số liệu trên là bằng chứng của các bản trước đó, không thay thế việc chạy regression trên checkout hiện tại. Tài liệu bàn giao này cần ghi lại Agent/HR/Leave/Web pass/fail, SHA, command, ngày chạy và TRX trước khi chốt nghiệm thu.

Chi tiết và giới hạn bằng chứng tại [Demo và acceptance](testing/demo-and-acceptance.md). Benchmark lịch sử tại [benchmark results](testing/dynamic-authorization-benchmark-results.md).

## 4. Kết quả clean-environment E2E

Compose project hr-leave-e2e sử dụng .env.e2e riêng, không dùng volumes của stack thông thường:

- SQL Server và Redis: healthy.
- HR và Leave: /health trả Healthy.
- Agent: /health/ready trả ready.
- Web: container Started; người dùng xác nhận giao diện và các luồng nghiệp vụ hoạt động.

Người dùng đã xác nhận các luồng Employee xem số dư/tạo đơn, Manager xử lý đơn, HR quản lý nhân sự/chính sách và Agent tra cứu/đề xuất thao tác. Không coi kết quả local này là bằng chứng production. Nếu dựng lại môi trường riêng, dùng project name và file env riêng; không xóa volumes ngoài ý muốn.

## 5. Ranh giới kiến trúc cần giữ

- HR Service sở hữu HR_DB; Leave Service sở hữu Leave_DB. Leave gọi HR qua HTTP để lấy dữ liệu HR authoritative; không truy cập trực tiếp HR_DB.
- Redis là cache best-effort cho HR catalog và backing store cho chat rate limit; SQL Server là nguồn dữ liệu nghiệp vụ.
- Dynamic RBAC dùng permission và scope Self/Team/All. Backend là lớp enforcement cuối; menu/route guard frontend không thay thế kiểm tra API.
- Agent có 18 MCP tools (14 read-only, 4 proposal). HR xác minh Agent session/grants; Agent JWT dùng aud=agent, token_use=agent.
- Các thao tác Agent ghi tạo PendingAgentAction; chỉ nút xác nhận trên thẻ mới thực thi. Không thực thi chỉ dựa trên nội dung chat.
- Leave Service tiếp tục xác minh policy, ngày làm việc, balance, overlap và quyền tại thời điểm ghi.

## 6. Giới hạn hiện tại

- Chưa có production hardening/sign-off: TLS, secret management, backup/restore, monitoring, migration/rollback cần được xác minh theo môi trường triển khai.
- Chưa có CRUD tổng quát cho Role/Permission catalog hoặc Department data scope.
- Chưa có worker bulk reconciliation số dư.
- Access JWT đã phát không bị thu hồi tức thời; có hiệu lực đến expiry.
- Agent chat rate limiter dùng Redis khi có connection string; Redis không khả dụng thì chuyển sang in-memory limiter từng process thay vì mở traffic hoàn toàn. Khi Redis chưa cấu hình, dùng in-memory limiter trực tiếp.
- Chưa có backend export/notification delivery.

Các giới hạn này không phủ nhận kết quả E2E local; chỉ cần xử lý khi yêu cầu triển khai hoặc nghiệp vụ tương ứng phát sinh.

## 7. Tài liệu nguồn

- [README — setup và test](../README.md)
- [Docs index](README.md)
- [User guide](USER-GUIDE.md)
- [API reference](API_REFERENCE.md)
- [System design](architecture/SYSTEM_DESIGN.md)
- [Authorization design](architecture/AUTHORIZATION_DESIGN.md)
- [Database design](architecture/DATABASE_DESIGN.md)
- [Agent design](architecture/AGENT_DESIGN.md)
- [Demo và acceptance](testing/demo-and-acceptance.md)
- [Backlog](planning/BACKLOG.md)
