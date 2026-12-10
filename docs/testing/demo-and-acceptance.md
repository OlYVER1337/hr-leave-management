# Demo, kiểm thử và nghiệm thu

*Cập nhật: 10/12/2026*

## 1. Trạng thái nghiệm thu

Ngày 10/12/2026, người dùng đã dựng stack sạch bằng Compose project cô lập hr-leave-e2e, file cấu hình .env.e2e và volumes riêng. Kết quả quan sát:

| Thành phần | Kết quả |
|---|---|
| SQL Server | Healthy |
| Redis | Healthy |
| HR Service /health | Healthy |
| Leave Service /health | Healthy |
| Agent Service /health/ready | ready |
| Web container | Started; người dùng xác nhận giao diện hoạt động |

Người dùng xác nhận các luồng nghiệp vụ trên giao diện Employee, Manager, HR và AI Agent hoạt động bình thường. Đây là **manual E2E trên local**, không phải production deployment hoặc production sign-off.

## 2. Automated test evidence

Kết quả do người dùng cung cấp trong các lượt chạy riêng ngày 10/12/2026:

| Solution | Revision | Passed | Failed | Skipped |
|---|---|---:|---:|---:|
| Agent Service | b1a8a709648c0773d4fe82e7ea0d99e208055e24 | 282 | 0 | 0 |
| HR Service | a8e7b24013a0ea331ac8ad7965fbe3fccea0e794 | 245 | 0 | 0 |
| Leave Service | a8e7b24013a0ea331ac8ad7965fbe3fccea0e794 | 182 | 0 | 0 |
| Web | Node 20; lockfile fix 1740d004e06e92d818780f02d9bc524fdfdede3f | 138 | 0 | 0 |

Tổng **847/847 tests** qua bốn lượt chạy riêng, không phải một lệnh full regression trên cùng SHA. Web chạy 21 test files; TypeScript check, Vite 6.4.5 production build và npm audit (exit code 0) đều thành công. Checkout SHA chính xác của lượt Web chưa được ghi nhận. Console output chưa được lưu thành log/TRX trong repository.

Một lượt regression HR/Leave/Web cũ đạt 398/398 trên cùng SHA edd71414809d155261498836763ab44000e712e5 ngày 27/11/2026. Đây là bằng chứng lịch sử trước các PR #27, #29 và #31, không thay thế các lượt test mới hơn.

## 3. Demo luồng nghiệp vụ

1. HR tạo phòng ban, hồ sơ nhân viên và thiết lập quan hệ quản lý trực tiếp; cấp Manager RBAC qua chức năng Quản lý vai trò.
2. Employee đăng nhập, kiểm tra số dư và tạo một đơn nghỉ trong tương lai với lý do hợp lệ.
3. Manager đăng nhập, xem đơn trong Hộp thư phê duyệt và duyệt/từ chối.
4. Employee kiểm tra trạng thái và số dư sau khi xử lý.
5. Dùng Agent để tra cứu số dư/đơn. Với thao tác ghi, kiểm tra thẻ đề xuất và bấm nút xác nhận trên thẻ; chat text “xác nhận” không thực thi thao tác.

Chi tiết thao tác theo vai trò tại [USER-GUIDE](../USER-GUIDE.md).

## 4. Benchmark và kiểm thử hiệu năng

- Workforce trên fixture 1.000 employees / 5.000 requests / 25 managers, SHA đo e147249170e1ccc08aa7070bafbb48d8bfef8342: 50 VU đạt 459,92 RPS, P95 20,07 ms; 100 VU đạt 850,78 RPS, P95 43,68 ms; 0 HTTP errors. Hai lượt chạy tuần tự, không phải A/B cân bằng.
- Leave Service sau Calendar optimization đạt 140/140 tests trên source HEAD c4ed2d5f3a4201ae4bd5febf4192dcb7fc344b5f.
- Kết quả Approval và các lượt benchmark lịch sử được lưu trong [Approval benchmark guide](approval-benchmark-guide.md) và [Dynamic Authorization benchmark results](dynamic-authorization-benchmark-results.md).
- Phương pháp xác minh, seed fixture và giới hạn đo nằm trong [Dynamic Authorization validation](dynamic-authorization-validation.md). Báo cáo cache tại [Redis performance](../performance/redis-performance.md).

Không xem số liệu local là production capacity. Khi chạy lại phải ghi source SHA, image ID, fixture, workload và raw/summary report.

## 5. Checklist nghiệm thu

- [x] Compose project E2E riêng khởi động được SQL Server, Redis, HR, Leave, Agent và Web.
- [x] HR/Leave health và Agent readiness trả kết quả đạt.
- [x] Người dùng xác nhận các luồng Employee, Manager, HR và Agent trên giao diện.
- [x] Automated tests Agent, HR, Leave và Web đạt kết quả trong bảng trên.
- [ ] Production deployment, backup/restore, monitoring, TLS, secret management và migration/rollback: chưa nghiệm thu.

## 6. An toàn dữ liệu và giới hạn evidence

- .env.e2e là file local; .env.* được bỏ qua bởi Git. Không commit secrets hoặc API key.
- Dùng Compose project và volumes riêng cho E2E/benchmark. docker compose down giữ dữ liệu; down -v xóa volumes.
- E2E được xác nhận qua output terminal và xác nhận thủ công trong cuộc trao đổi; repository chưa lưu screenshot, container digest hoặc log E2E/TRX cho lần chạy này.
- Không dùng dữ liệu nhân viên thật với Gemini Free Tier.
