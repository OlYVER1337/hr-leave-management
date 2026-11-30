# Kịch bản demo, kết quả kiểm thử và checklist nghiệm thu

> **Snapshot ngày 30/11/2026:** master hiện tại sau squash merge PR #27 là `7b2d876fa091bdf60c387a94b9b429b322aaf597`; baseline khi bắt đầu hạng mục health là `462dd52dfb57a1c46aae4bffbdc044acee06b196` (PR #25 đã thống nhất ANNUAL về 12 ngày). Regression full-stack gần nhất cùng SHA trước PR #27 là `edd71414809d155261498836763ab44000e712e5`: HR 162/162, Leave 129/129, Web 107/107; tổng 398/398, 0 failed/0 skipped. Riêng PR #27, feature head `6e1e6c0b80e16794d9eac03809fc7a34336e6feb` đạt HR 179/179 và Web 111/111 (20/20 files); TypeScript/Vite build thành công, `npm audit` 0 vulnerabilities. Leave 135/135 là lượt gần nhất trước PR #27; PR này không đổi Leave Service và không chạy lại suite đó, nên không gộp thành một lượt regression cùng SHA. Người dùng xác nhận runtime Role Assignment UI trên HR Bench: cấp Manager theo allowlist, Manager xem direct reports và duyệt Team, không thể hủy đơn người khác; kiểm tra thu hồi/least privilege đạt. Người dùng cũng xác nhận nghiệm thu runtime cả bốn màn hình phân trang. Hạng mục health trên PR #26 được kiểm thử trên source SHA `b6666951080e8afa5f936935a255a034442f0088`: HR 167/167 và Leave 135/135, tổng 302/302; runtime xác nhận hành vi khi Redis, HR, SQL dừng và recovery thành công. Approval benchmark arrival-rate 50/s × 300 giây ngày 26/11 vẫn là phép đo trên SHA riêng `d34ca9100f1db34261b7792dcc2058855bcd29aa`; không gắn nó vào master HEAD mới. Không có CI/CD theo quyết định dự án. Chi tiết regression ở Mục 7.2; benchmark ở Mục 7.5 và 7.8.

## 1. Kết quả kiểm thử hồi quy và tích hợp (lịch sử — 03/11/2026)

Backend được chạy lại ngày **03/11/2026** sau khi cập nhật Microsoft.Data.SqlClient
6.1.8 và thêm kiểm tra TTL mặc định/thu hồi refresh token khi deactivate. Web test
và production build được chạy lại ngày **03/11/2026** sau khi thêm kiểm thử cho
Calendar và Departments.

| Bộ kiểm thử | Kết quả gần nhất | Tích hợp thực |
|---|---:|---|
| HR Service (`HrService.slnx`) | 53/53 pass, 0 fail, 0 skip (03/11) | SQL Server và Redis |
| Leave Service (`LeaveService.slnx`) | 25/25 pass, 0 fail, 0 skip (03/11) | SQL Server |
| Web (Vitest) | 11/11 file, 31/31 test pass (03/11) | React Testing Library |
| Web production build | Thành công (03/11) | TypeScript check và Vite build |

Lượt backend mới nhất có **78 test pass**, không fail hoặc skip. Hai test suite
tạo database tích hợp với tên ngẫu nhiên rồi xóa database đó khi hoàn tất; HR
integration test dùng Redis database 15. Chỉ chạy các test này trên SQL Server
và Redis dành riêng cho kiểm thử, không dùng dịch vụ production.

### Lệnh kiểm thử backend

PowerShell, với biến kết nối lấy từ môi trường kiểm thử riêng:

```powershell
$env:HR_TEST_SQL_CONNECTION_STRING = "Server=127.0.0.1,11433;Database=master;User Id=sa;Password=<secret>;Encrypt=False;TrustServerCertificate=True"
$env:HR_TEST_REDIS_CONNECTION_STRING = "127.0.0.1:16379,abortConnect=false"

dotnet test src\hr-service\HrService.slnx --no-restore `
  --logger "trx;LogFileName=hr-service.trx" `
  --results-directory docs\testing\evidence\dotnet\hr

dotnet test src\leave-service\LeaveService.slnx --no-restore `
  --logger "trx;LogFileName=leave-service.trx" `
  --results-directory docs\testing\evidence\dotnet\leave
```

Không ghi mật khẩu thật vào lệnh lưu trong tài liệu hoặc commit. Khi chạy thực tế,
nạp secret từ `.env` cục bộ hoặc secret store đã được bảo vệ. Cổng `11433` và
`16379` trong ví dụ là cổng của stack benchmark cô lập; thay bằng cổng test riêng
nếu dùng môi trường khác.

### Lệnh kiểm thử web

Web test và build được chạy trong Node 20 container vì host không có `npm` trong
`PATH`. Dependency được cài theo lockfile trong container tạm; không sửa
`package.json` hoặc `package-lock.json`.

```powershell
$web = (Get-Location).Path + "\src\web"
docker run --rm --volume "${web}:/src:ro" node:20-alpine sh -c `
  "mkdir -p /app && cp /src/package.json /src/package-lock.json /src/index.html /src/vite.config.ts /src/tsconfig.json /app/ && cp -R /src/src /app/src && cd /app && npm ci --no-audit --no-fund && npm test -- --run && npm run build"
```

### Kết quả có thể kiểm tra lại

- [HR Service TRX](./evidence/dotnet/hr/hr-service.trx)
- [Leave Service TRX](./evidence/dotnet/leave/leave-service.trx)
- [K6 JSON, SQL-authoritative 100 VU](./evidence/diagnostics-sql-reads-100vu.json)
- [Container CPU/memory mẫu mỗi khoảng 5–7 giây](./evidence/diagnostics-containers.csv)
- [SQL cached-plan và runtime summary](./evidence/sql-query-plan-summary.txt)
- [Workforce load summary, gồm lỗi phát hiện ở 100 VU](./evidence/workforce-load-summary.json)
- [Redis ON/OFF benchmark ban đầu](../performance/redis-performance.md)

### Cảnh báo trong lúc kiểm thử

- Advisory moderate/high của `System.Security.Cryptography.Pkcs 9.0.11` đã được
  xử lý: package này được kéo vào bởi `Microsoft.Data.SqlClient 6.1.7`; hai
  Infrastructure project hiện pin `Microsoft.Data.SqlClient 6.1.8`, dùng
  `Pkcs 9.0.21` đã vá. Quét `--vulnerable --include-transitive` cho cả hai
  solution ngày 03/11 không còn package dễ tổn thương.
- Vite build thành công nhưng cảnh báo chunk JavaScript sau minify khoảng
  `775.45 kB` (gzip khoảng `221.68 kB`), dynamic import không tách được `apiClient`, và Recharts 2.x đã
  hết active support. Đây chưa phải lỗi chức năng; nên xử lý trong đợt tối ưu UI.

### Kiểm tra luồng demo API thật (03/11/2026)

- Compose project cô lập `hrbench` chạy healthy; Web trả HTTP 200, HR API ở
  `http://localhost:18081`, Leave API ở `http://localhost:18082`.
- Database benchmark có 1.003 nhân viên và 5.000 đơn load-test. Tài khoản HR,
  Manager và Employee lấy từ cấu hình cục bộ đều đăng nhập được; không ghi
  thông tin đăng nhập vào tài liệu.
- Employee gửi đơn Annual một ngày làm việc (**09/11/2026**); Manager nhìn thấy
  đơn trong approval inbox và duyệt thành công. Employee đọc lại được trạng thái
  `Approved`; số dư sau duyệt là `used=1`, `pending=0`, `available=11`.
- Đơn demo được giữ trong volume riêng `hrbench` để làm dữ liệu trình diễn và
  vẫn còn sau khi build lại hai API. Không reset volume và không tác động stack
  `hr-leave` chính.
- Web container của `hrbench` được build lại riêng ngày 03/11; chỉ container
  Web được thay, không restart API, reset volume hay tác động stack `hr-leave`.
  HTTP trả 200 và browser mở được trang đăng nhập; chưa đăng nhập trong browser.
- Đây là kiểm tra API end-to-end và HTTP smoke test; nghiệm thu giao diện có
  xác thực cùng các trạng thái trực quan vẫn cần người trình diễn/nghiệm thu xác nhận.

## 2. Chẩn đoán CPU, SQL và query plan

### Phương pháp và môi trường

- Stack benchmark cô lập: Compose project `hrbench`; không thay đổi hay dừng stack
  `hr-leave` chính.
- Host: Windows/Docker Desktop, **16 logical CPU**, **15.73 GiB RAM**; Docker
  container stats báo giới hạn tổng khả dụng khoảng **7.62 GiB**.
- SQL Server image `2022-latest`, Redis `7-alpine`.
- Dataset sau seed: **1,000 nhân viên load test** và **5,000 đơn load test**
  (HR database có thêm 3 tài khoản demo; Leave database có 5,000 đơn trong bộ tải).
- Kịch bản: k6, **100 VU trong 2 phút**, ba catalog endpoint, query
  `authoritative=true`. Cấu hình service đang tắt cache (`Cache__Enabled=false`),
  đồng thời query authoritative chủ động bỏ cache để chắc chắn truy vấn SQL được
  thực thi.
- CPU và memory lấy từ `docker stats --no-stream`; 18 mẫu trong khoảng
  `17:12:19`–`17:14:18` giờ Việt Nam. SQL runtime lấy từ
  `sys.dm_exec_query_stats` và plan cache sau workload.

Đây là workload chẩn đoán bổ sung, không thay thế bốn lượt benchmark 5 phút
Redis ON/OFF trong [báo cáo hiệu năng Redis](../performance/redis-performance.md).

### Kết quả tải trong lượt chẩn đoán

| VU | Thời lượng | Requests | RPS | p50 | p95 | HTTP error rate |
|---:|---:|---:|---:|---:|---:|---:|
| 100 | 2 phút | 112,341 | 932.56 | 4.650 ms | 12.755 ms | 0% |

### Tài nguyên container khi chạy tải

CPU là phần trăm tương đương số core của container (100% xấp xỉ một logical
core), không phải tỷ lệ CPU toàn máy. Memory là mức quan sát trong cùng đợt tải.

| Container | CPU trung bình | CPU đỉnh | RAM trung bình | RAM đỉnh |
|---|---:|---:|---:|---:|
| HR Service | 119.07% | 154.47% | 162.4 MiB | 176.3 MiB |
| SQL Server | 62.26% | 81.68% | 1,387.3 MiB | 1,392.6 MiB |
| Redis | 1.68% | 7.21% | 6.9 MiB | 11.1 MiB |
| Leave Service | 0.30% | 4.99% | 79.4 MiB | 80.7 MiB |
| Web/Nginx | 0% | 0% | 13.9 MiB | 13.9 MiB |

### SQL runtime và plan quan sát được

Các execution count dưới đây khớp xấp xỉ một lần chạy cho mỗi endpoint trên
phần ba workload và có `last_execution_time` trùng với lượt k6. CPU/elapsed là
trung bình mỗi statement theo DMV; logical reads là số trang đọc trung bình.

| Query catalog | Executions | CPU trung bình | Elapsed trung bình | Logical reads trung bình | Operator chính |
|---|---:|---:|---:|---:|---|
| Loại nghỉ, lọc active và sắp theo tên | 37,216 | 0.25 ms | 0.26 ms | 2 | Clustered Index Scan + Sort |
| Chính sách, join loại nghỉ và lọc năm | 37,449 | 0.19 ms | 0.19 ms | 6 | Clustered Index Scan/Seek + Nested Loops + Sort |
| Ngày lễ theo khoảng ngày | 37,449 | 0.06 ms | 0.06 ms | 0 | Index Seek + Nested Loops trên `IX_Holidays_HolidayDate` |

Các bảng catalog rất nhỏ so với bảng nhân viên/đơn nghỉ; workload này không truy
vấn các bảng 1,000 nhân viên/5,000 đơn. Hai plan có scan/sort là loại nghỉ và
chính sách, nhưng mỗi request chỉ đọc 2–6 trang và tốn dưới 0.3 ms CPU trung
bình; vì vậy **chưa có bằng chứng SQL catalog là bottleneck**. Query ngày lễ dùng
index seek theo ngày.

### Kết luận và hướng tối ưu

Trong workload SQL-authoritative này, HR Service là thành phần tiêu thụ CPU lớn
nhất (khoảng 1.19 core trung bình), SQL Server khoảng 0.62 core; p95 vẫn khoảng
12.8 ms và tỷ lệ lỗi bằng 0. Kết quả gợi ý chi phí xử lý request phía HR API,
bao gồm auth, mapping/JSON serialization và truyền payload, đáng được profile
trước. Đây là xác định **hot component theo container**, chưa phải khẳng định
hàm cụ thể gây CPU; cần `dotnet-counters`/trace ở workload tiếp theo để phân rã.

Chưa thêm index mới: với catalog hiện tại, các plan scan/sort có chi phí thấp và
không giải thích được phần CPU cao hơn ở API. Nếu kích thước catalog tăng, hãy
đo lại plan/row count rồi cân nhắc index phủ sắp xếp theo tên hoặc index theo
năm/chính sách; không tối ưu chỉ dựa vào tên operator. SQL Server giữ mức memory
khoảng 1.39 GiB trong lượt này, nên cũng cần tính memory cache/buffer pool khi
đặt giới hạn container.

## 3. Kịch bản demo

### Chuẩn bị trước demo

1. Tạo `.env` từ `.env.example`; dùng secret riêng cho môi trường demo. Không
   trình chiếu hoặc gửi file `.env`.
2. Bật `INITIAL_HR_ENABLED=true` và seed Manager/Employee demo theo cấu hình
   `DEMO_DATA_ENABLED=true`; chọn `VITE_DEMO_MODE=false` để trình diễn API thật.
3. Khởi động bằng `docker compose up --build -d`, chờ SQL, Redis, HR, Leave
   healthy; kiểm tra `/health` của hai backend.
4. Mở `http://localhost:3000`. Dùng thông tin đăng nhập lấy từ các biến
   `INITIAL_HR_EMAIL`, `INITIAL_HR_PASSWORD`, `DEMO_MANAGER_EMAIL`,
   `DEMO_MANAGER_PASSWORD`, `DEMO_EMPLOYEE_EMAIL` và `DEMO_EMPLOYEE_PASSWORD`.
   Không dùng tài khoản/mật khẩu mẫu ngoài môi trường demo.
5. Chuẩn bị một ngày làm việc tương lai không trùng ngày lễ và đảm bảo Employee
   còn đủ số dư phép để luồng duyệt thành công.

### Kịch bản trình diễn 8–10 phút

1. **HR — cấu hình tổ chức:** đăng nhập HR; mở Phòng ban, tạo/chọn phòng ban;
   mở Nhân viên, kiểm tra nhân viên và gán phòng ban/quản lý trực tiếp.
2. **HR — chính sách:** mở Chính sách nghỉ phép; trình bày loại nghỉ, hạn mức
   theo năm và tab ngày lễ. Giải thích ngày lễ bị loại khi tính số ngày làm việc.
3. **Employee — tạo yêu cầu:** đăng nhập Employee; xem tổng quan và số dư; tạo
   đơn nghỉ hợp lệ với khoảng ngày làm việc và lý do; xác nhận đơn có trạng thái
   Chờ duyệt.
4. **Employee — kiểm tra quy tắc:** thử gửi lại khoảng ngày trùng với đơn đang
   Pending/Approved hoặc yêu cầu vượt số dư; backend phải từ chối và giao diện
   giữ thông báo lỗi. Dùng dữ liệu demo an toàn, không ảnh hưởng dữ liệu thật.
5. **Manager — phê duyệt:** đăng nhập Manager; mở Hộp thư phê duyệt; xác nhận
   chỉ thấy đơn thuộc phạm vi được giao; xem chi tiết trong hộp thoại rồi duyệt
   hoặc từ chối một đơn với ghi chú tùy chọn.
6. **Employee — xác nhận kết quả:** đăng nhập lại Employee; kiểm tra trạng thái
   và số dư. Đơn được duyệt chuyển số ngày từ đang chờ sang đã dùng; đơn bị từ
   chối trả lại phần giữ chỗ.
7. **Lịch và HR:** mở Lịch nghỉ của nhóm, chọn ngày vừa xử lý; đăng nhập HR để
   xem Tất cả đơn nghỉ và dashboard tổng quan.
8. **Giải thích kỹ thuật:** trình bày sơ đồ service/database, transaction và
   concurrency; sau đó trình bày Redis key/TTL/fallback và báo cáo ON/OFF cùng
   kết quả CPU/SQL trong tài liệu này.

Nút xuất báo cáo và chuông thông báo được disable, ghi rõ chưa khả dụng cho tới
khi có API tương ứng. HR không được tạo đơn nghỉ; xác nhận route `/request`
điều hướng về dashboard và CTA không xuất hiện với vai trò HR. Dùng đúng màn hình/API đã được xác nhận trong
[tài liệu UI](../README.md).

## 4. Đối chiếu bảng yêu cầu dự án

| Yêu cầu | Trạng thái hiện tại | Bằng chứng / việc còn lại |
|---|---|---|
| Hai microservice, database tách biệt, giao tiếp REST | Đạt | HR Service sở hữu `HR_DB`; Leave Service sở hữu `Leave_DB`; Leave gọi HR API |
| ASP.NET Core, React/TypeScript, EF Core, migrations, OpenAPI | Đạt | Hai solution .NET 10, Vite/React, EF migrations và OpenAPI ở Development |
| JWT, phân quyền và vòng đời token | Đạt một phần | HR/Leave API và React menu/route/action sử dụng permission/scope trong JWT; Role claim và `Employee.Role` legacy còn phục vụ nhãn hiển thị/tương thích và một số nghiệp vụ nhân viên, không là nguồn authorize cho API đã migrate. Access JWT đã phát vẫn hợp lệ tới expiry. |
| Nghiệp vụ HR | Đạt | CRUD nhân viên/phòng ban, quản lý trực tiếp, danh mục nghỉ/ngày lễ và kiểm tra dữ liệu |
| Role Assignment UI | Đạt qua PR #27 | HR có `roles.manage:All` cấp/thu hồi RBAC Manager theo allowlist Self/Team; có kiểm tra fail-closed, baseline Employee, direct-report guard và audit. HR 179/179, Web 111/111 trên feature head; runtime được người dùng xác nhận. |
| Nghiệp vụ nghỉ phép | Đạt | Tạo/xem/hủy/duyệt/từ chối, số dư, phân bổ năm, ngày làm việc và history |
| Tính đồng thời | Đạt | SQL integration test cho tạo đơn cạnh tranh, trùng ngày và quyết định cạnh tranh |
| Redis catalog cache | Đạt | Ba nhóm cache, key riêng, TTL mặc định 30 phút, invalidation, SQL fallback và authoritative reads |
| Redis outage | Đạt | Ba catalog endpoint trả HTTP 200 khi Redis dừng; kết quả smoke được ghi ở mục 2 |
| Load test workforce/catalog và Approval | Kết quả theo từng workload được lưu riêng | Workforce: một lượt 100 VU lịch sử có 21 HTTP 500 khi Docker bị dừng giữa chừng; đây là lỗi gián đoạn môi trường đã xác nhận, không phải lỗi nghiệp vụ chưa rõ. Redis OFF cho workforce chưa đo. Approval arrival-rate 50/s × 300 giây ngày 26/11 đạt ở cả pool 50/50 và 100/100; xem Mục 7.5 |
| Docker Compose, healthcheck, README | Đạt | Compose, Dockerfile, `.env.example`, volume và hướng dẫn chạy đã có |
| Design System và giao diện | Đã được người dùng nghiệm thu | Người dùng xác nhận UI đạt ngày 03/11/2026; Design System, wireframe và UI test được lưu trong repository. Chưa thực hiện audit accessibility độc lập |
| Bàn giao tài liệu | Đã có bộ tài liệu và evidence chính | Có sơ đồ, ERD, API reference, Design System, user guide, Redis report, TRX lịch sử và Approval arrival-rate evidence ngày 26/11; regression test cần chạy lại nếu cần sign-off theo SHA mới |

### Điểm cần lưu ý

- Deactivate nhân viên sẽ đánh dấu tài khoản không hoạt động và thu hồi toàn bộ
  refresh token. Vì access JWT được xác thực stateless ở cả hai service, token
  đã phát hành không bị thu hồi tức thời; nó còn hiệu lực đến `exp`. Cấu hình
  mặc định hiện là 1 phút; benchmark riêng có thể tăng thời hạn token để chạy
  đủ lượt. Muốn thu hồi access token ngay cần một thiết kế revocation chung và
  đánh đổi đặc tính không gọi HR ở mỗi request.
- TTL trong bảng yêu cầu người dùng gửi là 30 phút. Cấu hình mặc định trước đây
  là 5 phút; đã đổi default thành 30 phút và bổ sung test. Benchmark catalog cũ
  vẫn hợp lệ cho workload warm-cache, nhưng cần rebuild service để áp dụng
  default mới trong runtime.
- `workforce.js` chỉ đọc dữ liệu. Trên dataset 1.000 nhân viên/5.000 đơn, các lượt
  workforce được ghi nhận gồm 50 VU không lỗi và hai lượt 100 VU chạy lại không lỗi.
  Một lượt 100 VU lịch sử có 21 HTTP 500 xảy ra khi Docker bị dừng giữa chừng trong
  lúc benchmark; nguyên nhân môi trường đã được xác nhận, không cần truy nguyên lại.
  Redis OFF cho workforce chưa được đo. Chi tiết số đo workforce lịch sử xem tại
  [workforce load summary](./evidence/workforce-load-summary.json).

## 5. Checklist nghiệm thu

`[x]` nghĩa là đã có bằng chứng test, kiểm tra trực tiếp hoặc người dùng xác
nhận nghiệm thu trong lượt kỹ thuật.
Các đường dẫn ở cột bằng chứng trỏ tới source, test hoặc tài liệu để đối chiếu.

| Xong | Hạng mục | Kỳ vọng khi nghiệm thu | Bằng chứng/tham chiếu |
|---|---|---|---|
| [x] | Dựng môi trường | Compose chạy Web, HR, Leave, SQL Server, Redis; healthcheck đạt | [README chạy hệ thống](../README.md), kiểm tra `hrbench` 03/11 |
| [x] | Dynamic RBAC và data scope | HR/Leave API và React menu/route/action kiểm tra permission + Self/Team/All; Role legacy chỉ còn hiển thị/tương thích; refresh token bị thu hồi khi deactivate | HR/Leave authorization tests, `PermissionAuthorization`, `LeavePermissionAuthorization`, `authorization.ts`, `App.tsx`, `AppShell.tsx`; access JWT còn hiệu lực đến expiry |
| [x] | Quản trị nhân sự | HR tạo/sửa nhân viên, phòng ban và quản lý trực tiếp | `/employees`, `/departments`; HR tests |
| [x] | Chính sách nghỉ cơ bản | HR quản lý loại chuẩn, hạn mức năm và ngày lễ | `/policies`; [Redis report](../performance/redis-performance.md) |
| [ ] | Phiên bản policy | Năm hiện tại và năm tương lai được thêm phiên bản mới; năm đã kết thúc chỉ xem. Ngày hiệu lực không được trước ngày nghiệp vụ hiện tại hoặc vượt khỏi năm policy. Phiên bản đã hiệu lực không bị ghi đè, chỉnh sửa hoặc xóa; phiên bản tương lai có thể chỉnh nội dung mà giữ nguyên năm, loại nghỉ và ngày hiệu lực. Request chọn version theo `EffectiveFrom`. | HR `LeaveCatalogServiceTests`, `LeaveCatalogService.UpdateLeavePolicyAsync`, `EditLeavePolicyVersionAsync`; Leave `LeaveRequestServiceTests`; regression mới trên feature branch cần được chạy/gắn SHA khi nghiệm thu |
| [ ] | Số dư cá nhân | GET và POST self-synchronize đều đồng bộ PolicyDays từ HR authoritative; Entitled được suy ra để không âm khi quota giảm | `LeaveBalanceServiceTests`, `LeavePersistenceIntegrationTests`, `LeaveBalancesController`; test đã cập nhật nhưng chưa chạy trên HEAD hiện tại |
| [x] | Tạo đơn hợp lệ | Ngày kết thúc không trước ngày bắt đầu; chỉ tính ngày làm việc; tạo trạng thái Pending | `RequestLeavePage`; Leave tests; demo API |
| [x] | Đơn không hợp lệ | Đơn trùng ngày, ngày không hợp lệ, số dư thiếu và tổng ngày bằng 0 bị từ chối | Leave service tests |
| [x] | Hủy đơn | Employee chỉ hủy đơn Pending của mình; số dư và lịch sử cập nhật cùng giao dịch | Leave persistence integration tests |
| [x] | Phê duyệt/từ chối | Chỉ người duyệt hợp lệ xử lý; đơn chỉ chuyển trạng thái một lần; có history | Approvals page; Leave persistence tests; demo API approve |
| [x] | Concurrency | Hai yêu cầu vượt số dư hoặc hai quyết định cạnh tranh không làm sai số dư/trạng thái | [Leave TRX](./evidence/dotnet/leave/leave-service.trx) |
| [x] | Lịch và thống kê — automated | Đơn Pending/Approved và ngày lễ được hiển thị trên lịch/dashboard | `CalendarPage.test.tsx`, `DashboardPage.test.tsx` |
| [x] | Lịch và thống kê — visual sign-off | Người dùng xác nhận giao diện đạt nghiệm thu UI | Người dùng xác nhận ngày 03/11/2026; accessibility audit độc lập chưa thực hiện |
| [x] | Redis cache | Tối thiểu 2 nhóm dữ liệu có key/TTL/invalidation; cache miss đọc SQL | [Redis report](../performance/redis-performance.md) |
| [x] | Redis outage | Catalog vẫn đọc được từ SQL; nghiệp vụ không dựa cache cũ | [Redis report](../performance/redis-performance.md) |
| [x] | HR outage | Tác vụ cần HR trả lỗi dependency phù hợp và không lưu đơn dở dang | `HrServiceOutageTests`; [Redis report](../performance/redis-performance.md) |
| [x] | Regression backend theo revision | HR 162/162 và Leave 129/129 pass, 0 failed/0 skipped trên master SHA `edd71414809d155261498836763ab44000e712e5` | Cả hai solution chạy trên .NET 10.0.13; xem Mục 7.2 |
| [x] | Regression frontend | Web 107/107 tests, 20/20 files; `npm audit` 0 vulnerabilities; TypeScript và Vite production build thành công trên cùng master SHA `edd71414809d155261498836763ab44000e712e5` | Regression run 27/11/2026; xem Mục 7.2 |
| [x] | Runtime pageSize trên bốn danh sách | Employees, Manager Team, Leave Requests và Approvals đã được người dùng xác nhận gửi đúng phân trang theo lựa chọn trên UI | PR #20/#21, automated tests và xác nhận nghiệm thu runtime của người dùng; [HANDOFF Mục 6.5](../HANDOFF.md) |
| [x] | Load test catalog Redis ON/OFF | 50 và 100 VU, 5 phút mỗi lượt; báo cáo RPS/p50/p95/error và cấu hình máy | [Redis performance report](../performance/redis-performance.md) |
| [x] | Load test workforce — Redis ON | 50/100 VU, 5 phút, dataset 1.000 nhân viên/5.000 đơn | 50 VU 0 lỗi; lượt đầu 100 VU 21 HTTP 500; hai lần chạy lại 100 VU 0 lỗi; [summary](./evidence/workforce-load-summary.json) |
| [x] | Đóng sự cố workforce HTTP 500 lịch sử | Không mở lại sự cố cũ khi đã xác định Docker bị dừng giữa chừng trong lúc benchmark; chỉ điều tra lại nếu lỗi tái xuất hiện trong lượt chạy ổn định | Nguyên nhân gián đoạn môi trường đã được xác nhận. Redis OFF cho workforce là phép đo còn thiếu riêng, không phải điều kiện truy nguyên lỗi cũ |
| [x] | Bottleneck | Đọc được CPU/container, SQL runtime và plan; không thêm index nếu chưa có bằng chứng | `evidence/diagnostics-*`, `evidence/sql-query-plan-summary.txt` |
| [x] | Tài liệu thiết kế và bàn giao | ERD, kiến trúc, API/OpenAPI, Design System, wireframe, README, hướng dẫn sử dụng | [Docs index](../README.md), [architecture diagrams](../architecture/README.md), [user guide](../USER-GUIDE.md) |
| [x] | Chạy demo an toàn | API mode thật; dùng dataset demo; không reset volume hoặc dùng secret production | Luồng API `hrbench` 03/11; checklist chuẩn bị demo phía trên |

## 6. Bảo toàn dữ liệu khi chạy lại

- Chỉ chạy seed/load test trên Compose project cô lập `hrbench` hoặc stack được
  tạo riêng cho kiểm thử.
- `seed-scale-data.sql` xóa và tạo lại các đơn có marker `LOADTEST:` cho nhóm
  `loadtest.user.*@example.invalid`; không chạy trên database nghiệp vụ.
- Không chạy `docker compose down -v` trên stack chính để dọn dữ liệu demo.
- Không đưa `.env`, mật khẩu, JWT secret, access token hoặc connection string
  chứa bí mật vào báo cáo, log hoặc Git.


## 7. Trạng thái source và bằng chứng — tổng hợp đến 30/11/2026

### 7.1. Repository và Dynamic Authorization

- Dynamic Authorization V1 đã được merge vào `master` qua PR #6; merge commit `81b987043ce4663ad11800bb331ffdbc013bd1d2`.
- JWT chứa `authz_v=1` và `perm` JSON; login/refresh tính lại quyền từ HR database.
- HR sở hữu Role, Permission, UserRole assignment, Scope rules và audit log.
- Scope đang thực thi là Self, Team, All. Department chưa có filter nghiệp vụ.
- Leave Team reads/decisions xác minh current reporting line từ HR; không dùng `ApproverId` snapshot làm quyền hiện tại.
- UserRole assignment APIs và Role Assignment UI đã merge qua [PR #27](https://github.com/OlYVER1337/hr-leave-management/pull/27), squash commit `7b2d876fa091bdf60c387a94b9b429b322aaf597`. UI chỉ cho HR có `roles.manage:All` cấp/thu hồi Manager theo allowlist 7 grant Self/Team; backend fail closed nếu catalog lệch allowlist hoặc target không hợp lệ. Không cấp HR, Auditor hay Scope All. Không thu hồi khi còn direct reports; thu hồi hợp lệ cập nhật assignment và `Employee.Role` trong cùng transaction và ghi audit. Role/Permission catalog CRUD vẫn chưa có.
- Permission-driven React UI đã merge vào `master` qua PR #18; menu, route và action đọc `authz_v=1` + `perm`, backend vẫn là enforcement cuối.
- `Employee.Role` và Role claim legacy vẫn tồn tại cho tương thích/hiển thị, lọc/thống kê và một số nghiệp vụ legacy; không phải nguồn xác định quyền hiệu lực.
- PR #19 đã hợp nhất `/my-team` vào `GET /api/v1/employees?directReportsOnly=true`; endpoint `GET /api/v1/me/team` cũ đã gỡ khỏi controller/runtime/OpenAPI. Manager API trên HR Bench trả HTTP 200 với `managerId` trùng JWT `sub`. Người dùng xác nhận HR scope `All` cho CRUD nhân viên/phòng ban và duyệt/từ chối đơn nghỉ phép.
- PR #20 sửa phân trang trang Nhân viên phụ trách; PR #21 đặt mặc định `usePagedBlock` tải đúng một trang UI/request cho Employees, Manager Team, Leave Requests và Approvals. Giá trị dropdown 10/25/50 được gửi dưới dạng `pageSize` tương ứng; backend server pagination vẫn nhận tối đa 100 bản ghi/request.
- Trong `scripts/load-test/workforce.js`, route `manager_team` chỉ được đổi trong `paginationContractRoutes` để xác minh API từ chối request thiếu `page/pageSize` bằng HTTP 400.
- Mảng `routes` thực sự chạy trong VU workload không đổi, nên route mix và metrics Workforce lịch sử không đổi. Benchmark cũ không phải phép đo latency/throughput riêng cho endpoint Employees/directReports mới.

### 7.2. Regression test evidence

**Lượt regression đầy đủ mới nhất — 27/11/2026:** người triển khai đã cập nhật `master`, ghi nhận `git rev-parse HEAD` trước và sau kiểm thử đều là `edd71414809d155261498836763ab44000e712e5`, sau đó chạy liên tiếp cả HR, Leave và Web.

| Bộ kiểm thử | Passed | Failed | Skipped | Thời gian test |
|---|---:|---:|---:|---:|
| HR Service (.NET 10.0.13) | 162 | 0 | 0 | 7,8 giây |
| Leave Service (.NET 10.0.13) | 129 | 0 | 0 | 18,5 giây |
| Web — Vitest (20/20 files) | 107 | 0 | 0 | 9,35 giây |
| **Tổng** | **398** | **0** | **0** | |

Web chạy trong Node 20 container. `npm ci` thành công; `npm audit` báo **0 vulnerabilities**; `npm test -- --run` đạt 107/107; `npm run build` chạy `tsc --noEmit` và Vite production build đều thành công (Vite 5,07 giây). Hai backend solution build thành công; HR test 7,8 giây và Leave test 18,5 giây.

TRX HR/Leave được tạo trong thư mục TEMP trên máy chạy test: `%TEMP%\hr-regression-edd71414809d155261498836763ab44000e712e5\hr` và `...\leave`. Các file TRX chưa được commit vào repository. Báo cáo này dựa trên terminal output do người triển khai cung cấp; không có CI/CD chạy tự động theo quyết định dự án.

Các kết quả lịch sử trên revision `30720e...` và PR #21 head đã được thay thế làm regression baseline mới nhất bởi lượt chạy chung SHA này. Approval benchmark 26/11 vẫn giữ SHA riêng, không liên quan tới revision regression hiện tại.

### 7.3. Seed và Approval benchmark ngày 20/11

Seed script đã chạy thành công với `sqlcmd -b`:

| Dữ liệu | Kết quả |
|---|---:|
| Employees | 1.000 |
| Requests | 5.000 |
| Pending | 1.250 |
| Approved | 1.250 |
| Rejected | 1.250 |
| Cancelled | 1.250 |
| Leave year | 2026 |

Approval benchmark 100 VU, 10 iterations/VU:

| Metric | Kết quả |
|---|---:|
| Planned / attempts / completed | 1.000 / 1.000 / 1.000 |
| Approval errors | 0 |
| Error rate | 0% |
| P50 | 61,64 ms |
| P95 | 193,42 ms |
| Leave → HR calls | 2.000 |
| Leave → HR average / P95 | 7,49 ms / 17,03 ms |

Scenario hoàn tất khoảng 1,4 giây; tổng thời gian chạy k6 khoảng 3,7 giây. `DURATION=5m` chỉ là maxDuration của executor `per-vu-iterations`, không phải sustained load 5 phút. Đây mới là một lượt 100 VU; cần repeat để đánh giá biến động P95.

Đối với **lượt riêng ngày 20/11** dùng executor `per-vu-iterations`, raw JSON `approval-100vu-after-seed.json` từng được chỉ định qua `REPORT_JSON` nhưng không được xác minh đã commit; lượt đó cũng không lưu SHA/image IDs. Đây không phải raw evidence của các lượt arrival-rate ngày 26/11: bốn raw/summary của các lượt sau đã được lưu riêng trong `docs/testing/evidence/dynamic-authorization/` và có commit/image metadata.

### 7.4. Các gap còn mở

- Leave Balance GET và POST self-sync đều cập nhật `PolicyDays` authoritative từ HR; `Entitled = max(PolicyDays, Used + Pending)`. Request lưu `PolicyVersionId` và `PolicyDaysAtCreation` trong yearly allocation. Chưa có API/worker bulk reconciliation cho mọi nhân viên.
- Backend HR policy year, Leave request validation và balance default year dùng UTC+07; frontend `leaveService.ts` dùng `Asia/Ho_Chi_Minh`. Cần rà soát các màn hình frontend còn lại ở ranh giới ngày/năm.
- API `GET /api/v1/leave-requests/{id}` trả thông tin chi tiết đơn và `history` trong cùng response; permission/scope trên request được áp dụng trước khi trả lịch sử. Frontend gọi API này khi mở modal chi tiết; nút **Xem lịch sử** chỉ đóng/mở timeline.
- HR HttpClient timeout 5 giây, chưa có circuit breaker/retry.
- Hạn mức mặc định ANNUAL đã thống nhất 12 ngày giữa backend DemoDataSeeder, dữ liệu Demo của frontend và built-in fallback. Trong API mode, HR LeavePolicies vẫn là nguồn quota authoritative.
- Health checks đã hoàn tất trên PR #26, source SHA `b6666951080e8afa5f936935a255a034442f0088`: `/health/live` chỉ xác nhận tiến trình còn sống; `/health/ready` kiểm tra SQL của service, đồng thời Leave kiểm tra HR `/health/ready`; `/health` giữ alias readiness. Redis không thuộc readiness và không còn là điều kiện `depends_on`.
- Regression trên cùng source SHA: HR **167/167**, Leave **135/135**, tổng **302/302**, không có test fail; cả hai solution build thành công.
- Runtime trên Compose stack cô lập `hrbench` đã đạt: bình thường HR/Leave live và ready đều 200; khi Redis dừng, cả hai readiness vẫn 200; khi HR dừng, Leave live 200 và ready 503; khi SQL dừng, cả hai live 200 và ready 503; sau khi bật lại SQL, cả bốn endpoint live/ready đều trở về 200.

Thứ tự và tiêu chí hoàn thành được theo dõi ở [planning/BACKLOG.md](../planning/BACKLOG.md).

### 7.5. Approval constant-arrival-rate — 26/11/2026

Hai lượt benchmark mới dùng chung source SHA, image HR/Leave, seed, workload và target arrival rate; chỉ thay đổi VU pool. Chi tiết cấu hình, cách tính capacity và giải thích metric được lưu trong [Approval benchmark guide](approval-benchmark-guide.md).

**Điều kiện chung:** source SHA `d34ca9100f1db34261b7792dcc2058855bcd29aa`; HR image `sha256:8eccc09571553866449c312854526453e167ee01f1009491318b22dda8de4d04`; Leave image `sha256:fbb2ed6121920bbabc9923fdd3396c300331ebab098b91403c4c2a35dcb30911`. Seed 5.000 nhân viên, 100.000 đơn, 50.000 Pending, chia 25 Manager (2.000 Pending/Manager). Mỗi lượt cần tối đa 600 Pending/Manager.

| Metric | Pool 50/50 | Pool 100/100 |
|---|---:|---:|
| Target rate / duration | 50/s × 300s | 50/s × 300s |
| Planned approvals | 15.000 | 15.000 |
| HTTP attempts / approvals thành công | 15.000 / 15.000 | 15.000 / 15.000 |
| Approval rate chuẩn hóa theo cửa sổ workload 300s (15.000 / 300) | 50/s | 50/s |
| Raw k6 `approval_requests.rate` (toàn `testRunDuration`) | 46,43/s | 46,52/s |
| Dropped iterations | 0 | 0 |
| Approval errors / error rate | 0 / 0% | 0 / 0% |
| Approval p50 | 12,88 ms | 13,43 ms |
| Approval p95 | 16,21 ms | 20,50 ms |
| Leave → HR calls | 30.000 | 30.000 |
| Leave → HR average / p95 | 2,22 / 3,31 ms | 2,39 / 3,91 ms |
| k6 iterations | 15.000 | 15.001 |
| Out-of-plan iterations | 0 | 1 |


`approval_requests.rate` trong raw JSON được k6 tính trên toàn bộ `testRunDurationMs`, gồm cả thời gian setup/teardown: pool 50 chạy 323,048 giây nên raw rate là 46,4328/s; pool 100 chạy 322,435 giây nên raw rate là 46,5210/s. Đây khác với rate chuẩn hóa theo cửa sổ workload 300 giây (15.000 / 300 = 50/s). Vì vậy 50/s là target/throughput chuẩn hóa theo scenario, không phải counter rate của toàn bộ tiến trình k6.

**Diễn giải:** cả hai pool đều đáp ứng target 50/s trong 300 giây, không có dropped iteration hoặc approval error. Pool 50 đã đáp ứng workload; pool 100 không tăng throughput và có p95 cao hơn trong hai lượt đo này. Pool 100 có một lần gọi iteration với index 15.000; guard trong script bỏ qua trước HTTP, nên attempts và approvals vẫn đúng 15.000, không có approval thứ 15.001.

Raw/summary prefix:
- `approval-arrival-rate-50rps-50-vu-pool-20261126-131504`
- `approval-arrival-rate-50rps-100-vu-pool-20261126-132221`

Bảng tổng hợp đầy đủ bốn lượt arrival-rate, commit đo từng lượt và lý do loại lượt 50 VU 11:18:07 vì 27 dropped iterations nằm ở [Benchmark results, Mục 15.2](dynamic-authorization-benchmark-results.md). Đây là benchmark local, không có CPU/RAM/SQL waits thu thập đồng bộ; không kết luận bottleneck hoặc production capacity từ số liệu này.

### 7.6. Backend tests sau merge — 26/11/2026

| Suite | Passed | Failed | Skipped | Result |
|---|---:|---:|---:|---:|
| HR Service (.NET 10.0.13) | 158 | 0 | 0 | **PASS** |
| Leave Service (.NET 10.0.13) | 129 | 0 | 0 | **PASS** |

Tổng 287/287 test passed, 0 failed, 0 skipped. Người triển khai báo cáo hai lệnh chạy với `--no-restore` sau khi cập nhật source tới master commit `b9fa469c51bb25214aa6a3bef7ac8358b699ede3`; build cả hai solution thành công. Đây là output local được ghi nhận ngày 26/11/2026, không phải test chạy lại trong PR và không bao gồm frontend tests hoặc Swagger smoke test.

Tên thư mục trong repository là `src/leave-service/` (viết thường); lệnh báo cáo dùng chữ `Leave-service` viết hoa nhưng vẫn chạy trên Windows.

### 7.7. Swagger và demo sau merge — trạng thái kiểm tra

- **Source check:** HR và Leave đều map Swagger UI tại `/swagger` và OpenAPI JSON tại `/openapi/v1.json` trong nhánh `Development`. HR login endpoint là `POST /api/v1/auth/login`.
- **Runtime check:** chưa có output HTTP từ stack local sau merge; cần xác nhận cả hai Swagger UI và OpenAPI JSON trả HTTP 200 trên máy chạy.
- **End-to-end demo:** chưa ghi nhận phiên chạy sau merge với ba tài khoản API mode. Kịch bản cần thực hiện: HR xác nhận nhân viên/Manager và chính sách → Employee tạo đơn một ngày hợp lệ → Manager duyệt → Employee kiểm tra trạng thái Approved và số dư Pending/Used/Available.

Không đánh dấu Swagger hoặc demo là nghiệm thu xong chỉ dựa trên việc route đã có trong source code.


### 7.8. Hợp đồng phân trang sau PR #20/#21

PR #20 sửa trang Nhân viên phụ trách; PR #21 đồng bộ cách gửi `pageSize` cho toàn bộ danh sách. `usePagedBlock` mặc định gửi mỗi request cho đúng một trang đang hiển thị thay vì tải một block nhiều trang. Phạm vi gồm Employees, Manager Team, Leave Requests và Approvals. Regression Web đạt 107/107 trên master SHA `edd71414809d155261498836763ab44000e712e5`; TypeScript và Vite production build thành công.

**Nghiệm thu runtime:** người dùng xác nhận cả bốn màn hình Employees, Manager Team, Leave Requests và Approvals đều phân trang đúng. Hạng mục nghiệm thu này đã hoàn tất. Ảnh/log Network không được lưu thành artifact trong repository; trạng thái hoàn tất dựa trên xác nhận nghiệm thu của người dùng, không phải screenshot/HAR đã lưu.

### 7.9. Role Assignment UI — PR #27 đã merge và nghiệm thu

[PR #27](https://github.com/OlYVER1337/hr-leave-management/pull/27) đã được squash merge vào `master` ngày 30/11/2026. Merge commit là `7b2d876fa091bdf60c387a94b9b429b322aaf597`; feature head đã kiểm thử trước merge là `6e1e6c0b80e16794d9eac03809fc7a34336e6feb`.

**Phạm vi và guardrails:**
- Chỉ HR có `roles.manage:All` trong API mode mới thấy thao tác; target phải active và có phân loại hồ sơ Manager.
- Chỉ cấp role `Manager` với đúng 7 grant: `employees.read:Self`, `employees.read:Team`, `leaves.read:Self`, `leaves.read:Team`, `leaves.create:Self`, `leaves.cancel:Self`, `leaves.decide:Team`. Nếu catalog Manager thiếu/thừa grant, backend fail closed.
- Không cấp `HR`, `Auditor`, scope `All` hoặc role khác; không tự cấp cho chính mình, không gán chồng lên target có role đặc quyền khác. Employee mới nhận baseline Employee; phân loại hồ sơ Manager không tự cấp RBAC Manager. Seeder không backfill thêm role khi target đã có bất kỳ UserRole history nào.
- Thu hồi Manager bị chặn khi còn direct reports đang hoạt động. Khi thu hồi hợp lệ, assignment và `Employee.Role` được cập nhật trong cùng transaction và audit được ghi. Manager không tự hết hạn; HR thu hồi thủ công khi không còn phụ trách nhóm.
- Chỉ có `leaves.cancel:Self`, vì vậy Manager không thể hủy đơn nghỉ thay nhân viên khác. CRUD Employee không cho tạo/nâng role HR.

**Automated tests trên feature head `6e1e6c0b80e16794d9eac03809fc7a34336e6feb`:**

| Suite | Passed | Failed | Skipped | Ghi chú |
|---|---:|---:|---:|---|
| HR Service | 179 | 0 | 0 | Build thành công |
| Web | 111 | 0 | 0 | 20/20 test files; TypeScript và Vite production build thành công; `npm audit` 0 vulnerabilities |
| Leave Service | 135 | 0 | 0 | Lượt gần nhất trước PR #27; PR này không thay đổi `src/leave-service/` và suite không được chạy lại trong PR #27 |

Các kết quả trên không phải một lượt full regression cùng SHA: HR/Web được chạy trên feature head PR #27; Leave 135/135 là kết quả đã ghi nhận trước đó. Người nhận bàn giao cần chạy cả ba suite trên cùng checkout nếu cần một baseline full regression mới.

**Runtime acceptance trên HR Bench do người dùng xác nhận:** HR tạo hồ sơ Manager, cấp RBAC Manager và tạo Employee trực thuộc; Manager đăng nhập thấy direct reports, đọc và xử lý đơn thuộc Team. Đã kiểm tra Manager không thể hủy đơn của nhân viên khác; thu hồi Manager bị chặn khi còn direct reports và thu hồi hợp lệ vẫn giữ đúng least privilege. Dialog hiển thị assignment hiện tại và cảnh báo token cần đăng nhập/refresh lại sau thay đổi role.
## 8. Quy trình tái xác minh sau merge

Để gắn kết quả kiểm thử với chính xác revision `master`:

1. Chạy `git switch master`, `git pull origin master`, sau đó ghi `git rev-parse HEAD`.
2. Chạy HR và Leave test với biến SQL/Redis integration như Mục 1; yêu cầu `failed = 0`, `skipped = 0`.
3. Chạy Web tests và production build trong Node 20 container như lệnh ở Mục 1.
4. Nếu chạy Approval benchmark, seed lại trước từng lượt; lưu raw k6 JSON, SHA và image IDs.
5. Không dùng `DURATION=5m` của `approval.js` làm bằng chứng soak test; cần scenario duration-based riêng.

Mục 1–6 vẫn chứa các kịch bản demo, yêu cầu và chẩn đoán lịch sử; các kết quả mới nhất về trạng thái repository/test/benchmark được tổng hợp tại Mục 7.

