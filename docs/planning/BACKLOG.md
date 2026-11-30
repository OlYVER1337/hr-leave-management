# Backlog và trạng thái hoàn thiện — cập nhật 30/11/2026

**Code baseline:** master đã squash merge PR #29 với commit `d4181233af13de47ec0754b6b77f4b77480ef163` (trên nền PR #27, merge commit `7b2d876fa091bdf60c387a94b9b429b322aaf597`). Backlog này chỉ giữ các gap còn mở và phần nghiệm thu chưa được xác nhận; không coi mục tiêu đề xuất là tính năng đã triển khai.

## 1. Các hạng mục vừa hoàn tất

| Hạng mục | Trạng thái và bằng chứng |
|---|---|
| **Role Assignment UI cho Manager** | Đã merge [PR #27](https://github.com/OlYVER1337/hr-leave-management/pull/27). HR cấp/thu hồi Manager theo allowlist 7 grant Self/Team; không cấp HR, Auditor hoặc All. HR regression 179/179 và Web 111/111 trên feature head `6e1e6c0b80e16794d9eac03809fc7a34336e6feb`; Leave 135/135 là lượt gần nhất trước PR vì Leave Service không đổi trong PR #27. Người dùng đã nghiệm thu runtime luồng cấp, thu hồi, chặn thu hồi khi còn direct reports và quyền Manager xử lý Team requests. |
| **Calendar read optimization và Workforce benchmark** | Đã merge [PR #29](https://github.com/OlYVER1337/hr-leave-management/pull/29). Calendar dùng DTO projection gọn, không nạp balances/allocations/history; bổ sung index `Status, StartDate`. Seed Workforce được phân bố trên năm và runner xác minh fixture trước khi benchmark. |
| **Workforce runtime sau sửa** | Cùng SHA đo `e147249170e1ccc08aa7070bafbb48d8bfef8342`, fixture 1.000 employees / 5.000 requests / 25 managers, PAGE_SIZE=50, YEAR=2026, 5 phút. 50 VU: 459,92 RPS, P50 5,33 ms, P95 20,07 ms, 0 HTTP errors. 100 VU: 850,78 RPS, P50 10,72 ms, P95 43,68 ms, 0 HTTP errors. Cả hai không có interrupted iterations; raw + summary JSON đã commit trong `docs/testing/evidence/dynamic-authorization/`. Lượt 100 VU chạy trước lượt 50 VU nên có thể có ảnh hưởng warm-cache; không coi đây là A/B có thứ tự cân bằng. |
| **Leave regression sau Calendar** | `dotnet test .\\src\\leave-service\\LeaveService.slnx` đạt **140/140**, 0 failed/0 skipped, build thành công. Người chạy xác nhận test trên source HEAD `c4ed2d5f3a4201ae4bd5febf4192dcb7fc344b5f`; các commit sau đó chỉ cập nhật evidence/tài liệu. |
| **Workforce Git SHA provenance** | Đã hoàn tất qua PR #29: runner lấy SHA đầy đủ từ HEAD, bắt buộc SHA hợp lệ và xác minh nó trong raw + summary. Sáu JSON lịch sử ngày 16/11 vẫn ghi `not-provided`; không thể suy ngược SHA của các lượt đó, vì vậy giữ nguyên và không gán SHA giả. |

**Lưu ý về regression:** lượt HR 162/162 + Leave 129/129 + Web 107/107 (398/398) là regression đầy đủ trên cùng revision lịch sử `edd71414809d155261498836763ab44000e712e5`, ngày 27/11. HR 179/179 + Web 111/111 thuộc feature head PR #27; Leave 140/140 thuộc source head PR #29. Đây là các lượt khác revision, không cộng thành một bộ regression chạy cùng SHA.

## 2. Việc còn lại trước khi ký nghiệm thu

| Ưu tiên | Hạng mục | Trạng thái hiện tại | Tiêu chí hoàn thành |
|---|---|---|---|
| **P1** | **Clean-environment deployment và end-to-end sign-off** | **Đang chờ người dùng chạy trên môi trường sạch.** Chưa có bằng chứng clean clone/database mới, migrations/seed, Swagger/OpenAPI, frontend API mode và demo ba vai trò cùng một phiên nghiệm thu. | Clone master sau PR #29 vào thư mục/máy sạch; tạo `.env` riêng; dựng Compose; xác nhận HR/Leave health, frontend và OpenAPI; kiểm tra migration/seed; chạy luồng HR → Employee → Manager → Employee; ghi lại SHA, lệnh, kết quả và lỗi (nếu có). Không dùng DB production. |
| P2 | **Leave calendar sau thay đổi reporting line** | Logic Team dùng reporting line hiện tại; chưa có biên bản nghiệm thu UI riêng cho kịch bản đổi Manager sau ngày tạo đơn. | Khi nghiệm thu, kiểm tra list/calendar/inbox nhất quán trước và sau khi đổi Manager; xác nhận Manager cũ không còn nhìn/duyệt dữ liệu ngoài Team hiện tại. |
| P2 — theo nhu cầu | **HR bulk Leave Balance reconciliation** | GET/POST self-sync cập nhật PolicyDays từ HR authoritative; Create/decision/reject/cancel refresh quota trong transaction. Chưa có batch/worker chủ động reconcile mọi nhân viên sau khi HR đổi policy. | Chỉ triển khai khi nghiệp vụ yêu cầu cập nhật chủ động toàn bộ nhân viên. Batch phải idempotent, giữ Used/Pending và không làm Available âm khi policy giảm. |
| P2 — theo nhu cầu | **HR client resilience** | Timeout 5 giây; chưa có circuit breaker/retry policy. | Chỉ bổ sung khi có bằng chứng cần thiết; retry chỉ cho idempotent lookup, giữ cancellation/deadline và fail closed cho Team authorization. Không retry mutation thiếu idempotency. |
| P2 — theo nhu cầu | **Profile bottleneck Workforce/Approval** | Đã có kết quả throughput/latency nhưng chưa thu CPU/RAM/GC/thread pool/connection pool/SQL waits đồng bộ. Chưa xác định bottleneck tài nguyên bằng profiling. | Chỉ profiling nếu cần kết luận sâu; giữ cùng source/image/seed và thu metrics trong đúng cửa sổ workload. Không phải điều kiện để sử dụng kết quả benchmark hiện tại. |
| P2 — theo nhu cầu | **Redis ON/OFF cho Workforce** | Đã có Catalog ON/OFF; Workforce chưa có cặp A/B Redis ON/OFF cùng điều kiện. | Chỉ chạy khi cần đánh giá tác động cache; giữ HEAD, image, dataset, seed, page size và workload đồng nhất. |
| P3 | **Role/Permission catalog management** | Chưa có CRUD catalog; chỉ có baseline seed và luồng cấp Manager được kiểm soát. | Chỉ triển khai nếu cần quản trị catalog động; cần lifecycle/versioning, audit, validation scope và bảo vệ last admin. |
| P3 | **Department authorization scope** | Department có trong schema nhưng chưa có bộ lọc nghiệp vụ. | Chốt quan hệ Department hiện tại hay snapshot; triển khai filter ở từng resource trước khi cấp scope này. |
| P3 | **JWT revocation tức thời** | Access JWT stateless còn hiệu lực đến expiry; refresh token có thể revoke. | Chỉ triển khai nếu yêu cầu thu hồi access token ngay; đánh giá token-version/denylist và tính sẵn sàng giữa HR/Leave. |
| P3 — theo nhu cầu | **Export và notifications** | UI control còn disabled; chưa có API/backend delivery. | Chỉ bật UI khi có API, authorization, audit và delivery/retry strategy. |

## 3. Các hạng mục đã hoàn tất từ trước

- Business timezone UTC+07 / `Asia/Ho_Chi_Minh` đã triển khai và có nghiệm thu thủ công các màn hình chính; kiểm tra boundary 31/12–01/01 là xác nhận bổ sung nếu cần.
- Employee lookup active-state consistency đã hoàn tất: Team đọc direct reports active theo ManagerId hiện tại; All vẫn có thể đọc hồ sơ inactive.
- Leave request detail + history đã gộp vào `GET /api/v1/leave-requests/{id}`; endpoint history riêng đã gỡ.
- Readiness/liveness đã hoàn tất: liveness không phụ thuộc SQL/HR; readiness kiểm tra dependency cần thiết. Redis là cache best-effort và không thuộc readiness.
- Permission-driven React UI đã merge; backend tiếp tục là lớp enforcement cuối.
- Employees/direct reports dùng API chung qua PR #19; pagination của Employees, Manager Team, Leave Requests và Approvals đã đồng bộ qua PR #20/#21 và người dùng xác nhận nghiệm thu cả bốn màn hình.
- Annual quota default đã đồng bộ ANNUAL 12 ngày giữa DemoDataSeeder, mockStore và frontend fallback; API mode lấy LeavePolicies từ HR làm nguồn authoritative.
- Approval constant-arrival-rate 50 approvals/s × 300 giây đã hoàn tất ngày 26/11 trên hai VU pool 50 và 100: mỗi lượt 15.000/15.000 approvals, 0 dropped iterations, 0 HTTP errors. Chi tiết và các lượt bị loại được giữ tại [benchmark results, Mục 15](../testing/dynamic-authorization-benchmark-results.md).
- 21 HTTP 500 lịch sử ngày 03/11 đã xác định do Docker bị dừng giữa benchmark; không mở lại điều tra nếu không tái xuất hiện trong môi trường ổn định.
- Sơ đồ PNG/SVG đã render thành công ngày 17/11; render lại khi Mermaid source thay đổi.

## 4. Thứ tự công việc tiếp theo

1. **Người dùng chạy clean-environment deployment và end-to-end sign-off** theo checklist ở [HANDOFF](../HANDOFF.md) và [demo-and-acceptance](../testing/demo-and-acceptance.md). Đây là việc còn lại chính trước khi kết luận nghiệm thu bàn giao.
2. Ghi lại các lỗi thực tế từ clean run, nếu có; chỉ sửa các lỗi tái hiện được và chạy lại test liên quan.
3. Chỉ mở các mục “theo nhu cầu” hoặc P3 khi đề tài/nghiệp vụ yêu cầu; không bổ sung outbox, event bus, distributed read model hay resilience phức tạp chỉ để mở rộng phạm vi.

**Phạm vi hiện tại không yêu cầu triển khai CRUD catalog, Department scope, JWT revocation tức thời, bulk reconciliation, circuit breaker hoặc soak test dài hơn 5 phút.** Đây là các gap có chủ đích/đề xuất tương lai, không phải blocker kỹ thuật đã được xác nhận cho luồng HR–Employee–Manager cốt lõi.
