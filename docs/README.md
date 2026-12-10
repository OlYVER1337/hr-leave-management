# Tài liệu dự án

Bắt đầu từ [README dự án](../README.md) để cấu hình và chạy hệ thống. Trang này là mục lục; mỗi tài liệu chuyên sâu phụ trách một chủ đề để tránh lặp nội dung.

## Sử dụng và bàn giao

- [USER-GUIDE](USER-GUIDE.md): thao tác theo HR, Manager, Employee và Agent.
- [HANDOFF](HANDOFF.md): trạng thái source, cách tiếp nhận, kết quả kiểm thử và giới hạn cần biết.
- [API_REFERENCE](API_REFERENCE.md): route, authorization, request/response và lỗi HTTP.

## Kiến trúc và thiết kế

- [SYSTEM_DESIGN](architecture/SYSTEM_DESIGN.md): runtime, service boundary, luồng nghiệp vụ và tính nhất quán.
- [AUTHORIZATION_DESIGN](architecture/AUTHORIZATION_DESIGN.md): Role, Permission, Scope, JWT và Team rules.
- [DATABASE_DESIGN](architecture/DATABASE_DESIGN.md): HR_DB, Leave_DB, migrations, seed và policy snapshot.
- [AGENT_DESIGN](architecture/AGENT_DESIGN.md): MCP tools, Agent session, PendingAgentAction, bảo mật và giới hạn.
- [Sơ đồ Mermaid](architecture/README.md): source kiến trúc, sequence và ERD.
- [Design System](design/DESIGN_SYSTEM.md) và [Wireframes](design/WIREFRAMES.md): giao diện và tương tác.

## Kiểm thử và hiệu năng

- [Demo và acceptance](testing/demo-and-acceptance.md): sign-off E2E và tóm tắt kết quả kiểm thử.
- [Dynamic Authorization validation](testing/dynamic-authorization-validation.md): quy trình dựng stack test, seed và xác minh.
- [Dynamic Authorization benchmark results](testing/dynamic-authorization-benchmark-results.md): số liệu Workforce/Approval và raw evidence.
- [Approval benchmark guide](testing/approval-benchmark-guide.md): cấu hình và cách chạy workload Approval.
- [Redis performance](performance/redis-performance.md): thiết kế cache và kết quả đo Redis ON/OFF.

## Kế hoạch và yêu cầu gốc

- [Backlog](planning/BACKLOG.md): các gap còn mở và tính năng tùy chọn.
- requirements/: đề bài và tài liệu yêu cầu ban đầu; dùng làm baseline, không thay thế mô tả implementation.

## Quy ước

- README gốc là nguồn cho setup local; USER-GUIDE chỉ mô tả thao tác; HANDOFF chỉ tổng hợp trạng thái bàn giao.
- Tài liệu kiến trúc/API/DB mô tả implementation; khi có khác biệt, đối chiếu source và EF Core migrations trên revision đang dùng.
- Tài liệu kiểm thử ghi rõ revision, môi trường, passed/failed/skipped; không cộng kết quả từ các SHA khác nhau thành một lượt regression.
- Benchmark phải giữ workload, seed, page size, Git SHA và image ID. Số liệu lịch sử không đại diện cho production capacity.
- File Mermaid trong architecture/diagrams/mermaid/ là nguồn chỉnh sửa; không sửa trực tiếp PNG/SVG.
- Không commit .env, password, token, API key hoặc connection string chứa bí mật.
