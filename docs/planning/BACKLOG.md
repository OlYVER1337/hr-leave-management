# Backlog và giới hạn hiện tại

*Cập nhật: 10/12/2026 — PR #31 đã merge; clean-environment E2E local đã được xác nhận.*

Các luồng HR–Employee–Manager và Agent hiện có đã hoàn tất kiểm thử thủ công local. Danh sách dưới đây là các giới hạn hoặc hướng mở rộng, **không phải blocker của nghiệm thu local hiện tại**.

## Trước khi triển khai production

| Hạng mục | Trạng thái | Việc cần xác minh |
|---|---|---|
| TLS và network security | Chưa có production sign-off | HTTPS, firewall/network policy, giới hạn truy cập database và service nội bộ |
| Secrets management | Chưa có production sign-off | Secret store, rotation và tách secret theo môi trường |
| Backup/restore | Chưa có production sign-off | Lịch backup và diễn tập khôi phục HR_DB/Leave_DB |
| Observability | Chưa có production sign-off | Centralized logs, metrics, tracing, alert và audit retention |
| Migration/rollback | Chưa có production sign-off | Quy trình rollout, tương thích schema và khôi phục khi migration lỗi |

## Mở rộng theo nhu cầu nghiệp vụ

| Hạng mục | Giới hạn hiện tại |
|---|---|
| Role/Permission catalog | Chưa có CRUD tổng quát; hiện dùng baseline seed và workflow cấp/thu hồi Manager có allowlist |
| Department scope | Có trong schema nhưng chưa được thực thi như data scope |
| Balance reconciliation | Self-sync và nghiệp vụ create/decision/cancel cập nhật quota; chưa có worker batch cho toàn bộ nhân viên |
| Access JWT revocation | Token stateless đã phát còn hiệu lực đến expiry; refresh token có thể bị thu hồi |
| HR client resilience | Có timeout; chưa có circuit breaker hoặc retry policy tổng quát |
| Agent rate limiting | Token bucket theo employee ID ở từng process; chưa chia sẻ quota giữa replicas |
| Export và notifications | Chưa có backend delivery/export hoàn chỉnh |
| Profiling và benchmark mở rộng | Chỉ thực hiện khi cần điều tra bottleneck hoặc kiểm tra capacity mục tiêu |

## Nguyên tắc ưu tiên

1. Chỉ triển khai hạng mục khi có yêu cầu nghiệp vụ hoặc tiêu chí production cụ thể.
2. Với thay đổi quyền, phải có test cho Self/Team/All và fail-closed khi HR dependency không khả dụng.
3. Với thay đổi số dư, giữ Used/Pending, idempotency và không tạo số dư âm khi quota giảm.
4. Với benchmark, giữ source SHA, image ID, fixture, workload và raw report; không suy diễn từ các lần chạy khác revision.
