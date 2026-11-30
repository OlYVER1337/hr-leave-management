# Xác minh Dynamic RBAC và benchmark HR lookup

Tài liệu này áp dụng cho source đã merge vào `master` qua PR #6, merge commit `81b987043ce4663ad11800bb331ffdbc013bd1d2`. Khi chạy lại kiểm thử, ghi SHA thực tế bằng `git rev-parse HEAD`; không mặc định kết quả local gắn với merge commit. Các integration test tạo/xóa database kiểm thử ngẫu nhiên; chỉ chạy với SQL Server và Redis riêng cho môi trường test/benchmark.

**Báo cáo số liệu đã chạy:** [Kết quả benchmark Dynamic RBAC và HR lookup](dynamic-authorization-benchmark-results.md). Báo cáo ghi cả kết quả lần đầu và repeat, phương pháp, giới hạn diễn giải và các việc còn thiếu để nghiệm thu.

## 1. Cập nhật mã nguồn và dựng stack cô lập

PowerShell tại thư mục gốc repository:

```powershell
git switch master
git pull origin master

$compose = @(
    "-p", "hrbench",
    "-f", "docker-compose.yml",
    "-f", "docker-compose.loadtest.yml"
)

docker compose @compose up --build -d
docker compose @compose ps
```

Project Compose `hrbench` dùng các cổng riêng: HR 18081, Leave 18082, SQL Server 11433 và Redis 16379. Không dừng hoặc xóa project `hr-leave` đang dùng cho demo/phát triển.

Chờ các dịch vụ healthy trước khi chạy test:

```powershell
Invoke-RestMethod http://localhost:18081/health
Invoke-RestMethod http://localhost:18082/health
```

## 2. Chạy toàn bộ test với SQL Server và Redis thật

Chạy trực tiếp bằng .NET CLI. Hai biến môi trường dưới đây cho phép các integration test kết nối tới SQL Server và Redis trong stack `hrbench`. Thay `<SA_PASSWORD>` bằng giá trị cục bộ trong file `.env`; không commit mật khẩu hoặc connection string thật.

```powershell
$env:HR_TEST_SQL_CONNECTION_STRING = "Server=localhost,11433;Database=master;User Id=sa;Password=<SA_PASSWORD>;Encrypt=False;TrustServerCertificate=True;Connect Timeout=5"
$env:HR_TEST_REDIS_CONNECTION_STRING = "localhost:16379,abortConnect=false,connectTimeout=5000"

dotnet test .\src\hr-service\HrService.slnx
dotnet test .\src\leave-service\LeaveService.slnx
```

Điều kiện nghiệm thu: HR Service và Leave Service đều có `failed = 0`, `skipped = 0`. Nếu chưa cấu hình các biến môi trường, một số integration test sẽ bị `Skipped`; không xem đó là đã xác minh tích hợp. Lưu lại toàn bộ log Test summary để làm bằng chứng.

Leave test suite hiện có coverage cho balance self-sync và policy refresh: chỉ chọn leave type active/deducting, yêu cầu policy duy nhất cho từng loại nghỉ/năm, kiểm tra quota không hợp lệ, business year UTC+07, HR outage fail-closed, khởi tạo row idempotent, cập nhật Entitled nhưng giữ Used/Pending, rollback khi quota thấp hơn Used + Pending, đồng thời nhiều lần synchronize và refresh policy ngay trong CreateAsync. Các kiểm thử persistence này cần chạy với SQL Server test database; xác nhận `skipped = 0` mới chứng minh chúng đã thực thi.

## 3. Seed dữ liệu tải

Seed tiêu chuẩn tạo/cập nhật 1.000 nhân viên load-test và 5.000 đơn nghỉ, trong đó 1.250 Pending (25%). Truyền rõ `EmployeeCount`, `RequestsPerEmployee`, `ManagerCount` và `PendingPercent=25` qua `sqlcmd -v`; không dựa vào mặc định trong file SQL. Mỗi request seed chỉ nghỉ một ngày; cùng một nhân viên được xếp các request cách nhau 7 ngày, và seed tự kiểm tra overlap cũng như Used + Pending không vượt quota fixture 12 ngày. Script chỉ xóa đơn và số dư thuộc nhóm nhân viên load-test đã chuẩn bị cho benchmark.

```powershell
docker compose @compose cp .\scripts\load-test\seed-scale-data.sql sqlserver:/tmp/seed-scale-data.sql

docker compose @compose exec -T sqlserver /bin/bash -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -d master -v EmployeeCount=1000 RequestsPerEmployee=5 ManagerCount=25 PendingPercent=25 -i /tmp/seed-scale-data.sql'
```

Lệnh SQL lấy mật khẩu từ biến môi trường trong container SQL Server; không cần nhập hoặc in mật khẩu trong terminal.

Kết quả thành công có dạng:

```text
SeededEmployees SeededLeaveRequests LeaveYear
1000             5000                2026
```

Không nên ghép thêm nhiều tầng dấu nháy vào lệnh `sqlcmd -Q` trên PowerShell. Nếu cần kiểm tra dữ liệu, ưu tiên chạy câu SELECT trong SSMS kết nối `localhost,11433` hoặc dùng một file `.sql` riêng được copy vào container rồi chạy bằng `-i`.

## 4. Workforce reads — 50 và 100 VU

Workload phân phối request đến HR Employees, Leave Requests, Leave Calendar và Manager Approval Inbox. Metric tách biệt request trực tiếp vào HR và các HTTP call nội bộ từ Leave Service sang HR. Calendar được đo trong cửa sổ 31 ngày (01/01–31/01 theo `YEAR`) vì API giới hạn mỗi truy vấn lịch tối đa 62 ngày; không dùng query cả năm.

Runner PowerShell tự lấy Git SHA đầy đủ từ `HEAD`, build/recreate HR và Leave
từ working tree đã commit, chờ hai service ready, truyền `GIT_SHA` vào k6 và
xác minh SHA trong cả raw JSON lẫn summary JSON. Bước kiểm tra fixture dùng
`verify-workforce-fixture.sql` và `verify-workforce-fixture.sh` được copy vào
container SQL; cách này tránh truyền SQL inline qua nhiều lớp quoting trên
PowerShell/Docker/Bash. Khi Compose thất bại, runner giữ lại stdout/stderr trong
thông báo lỗi. Runner cũng kiểm tra fixture trước khi chạy: bắt buộc đúng 1.000 nhân viên load-test, 5.000 đơn
`LOADTEST:` và 25 Manager. Fixture này khớp quy mô benchmark v4; runner sẽ
dừng nếu database còn fixture Approval 5.000 × 20 hoặc số liệu khác.

Calendar có projection riêng: chỉ lấy trường mà giao diện lịch sử dụng,
không tải `YearAllocations`, `LeaveBalances` hoặc lịch sử của từng đơn.
Truy vấn vẫn áp dụng scope Self/Team/All, chỉ lấy Pending/Approved trong
khoảng ngày, và sử dụng index `Status, StartDate`.

Trước lần chạy đầu tiên hoặc sau khi Approval benchmark đã seed dataset lớn,
hãy chuẩn bị fixture Workforce chuẩn trên Compose project cô lập `hrbench`:

```powershell
docker compose -p hrbench -f docker-compose.yml -f docker-compose.loadtest.yml cp .\scripts\load-test\seed-scale-data.sql sqlserver:/tmp/seed-scale-data.sql

docker compose -p hrbench -f docker-compose.yml -f docker-compose.loadtest.yml exec -T sqlserver /bin/bash -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -d master -v EmployeeCount=1000 RequestsPerEmployee=5 ManagerCount=25 PendingPercent=25 -i /tmp/seed-scale-data.sql'
```

Seed chuẩn xóa đơn `LOADTEST:` và balances của toàn bộ namespace
`loadtest.user.*`, sau đó giữ lại 1.000 nhân viên mục tiêu. Với
`PendingPercent=25`, năm nhóm request của mỗi nhân viên được phân bố đều qua
các khoảng trong năm; các đơn cùng nhân viên vẫn cách xa nhau để không overlap.
Với `PendingPercent=50`, seed Approval giữ lịch mỗi 5 ngày làm việc như trước.
Khi thu nhỏ fixture, seed xóa nhân viên load-test dư cùng các
UserRole/RefreshToken/audit references của họ. Seed sẽ dừng nếu bất kỳ nhân viên
nào trong namespace còn đơn nghỉ không mang marker `LOADTEST:`. Chỉ chạy trên
project `hrbench`, không chạy trên database thật.

Chạy tuần tự hai mức tải:

```powershell
.\scripts\load-test\run-workforce-benchmark.ps1 -Vus 50 -PageSize 50 -Year 2026
.\scripts\load-test\run-workforce-benchmark.ps1 -Vus 100 -PageSize 50 -Year 2026
```

Runner không seed hoặc xóa dữ liệu. Nó chỉ khởi động SQL/Redis khi cần, build
và recreate hai API; các volume của project `hrbench` được giữ nguyên. Chỉ cho
phép chạy khi source sạch; các raw/summary Workforce JSON từ lượt trước được
giữ lại để có thể chạy tiếp mức tải còn lại.

Mỗi lượt tạo hai file timestamped trong
`docs/testing/evidence/dynamic-authorization/`:
- `*-raw.json`: dữ liệu k6 có `benchmark_metadata.git_sha` và `benchmark_metadata.fixture`.
- `*-summary.json`: metrics tổng hợp có `git_sha`, VU, page size, duration và `fixture` (tên fixture, số nhân viên, số đơn, số Manager).

Runner từ chối SHA thiếu/sai định dạng, report thiếu, JSON không hợp lệ hoặc
SHA/metadata không khớp source hiện tại. Nếu ngưỡng k6 thất bại, report vẫn
được giữ lại để điều tra nhưng script kết thúc với lỗi.

Đọc các trường trong JSON summary:

- `hr_direct_requests`, `hr_direct_total_time_ms`, `hr_direct_avg_ms`, `hr_direct_p95_ms`: số request trực tiếp tới HR API, tổng thời gian, trung bình và p95.
- `leave_to_hr_calls`, `leave_to_hr_calls_per_second`: tổng outbound HR calls phát sinh bên trong Leave Service.
- `leave_to_hr_total_time_ms`, `leave_to_hr_avg_ms`, `leave_to_hr_p95_ms`: tổng thời gian tích lũy và phân vị thời gian từng HTTP call Leave → HR.
- `p50_ms`, `p95_ms`, `error_rate`: độ trễ và tỷ lệ lỗi của workload tổng.

Các số liệu outbound HR được đọc từ response headers chỉ bật trong Compose benchmark. Header không được bật ở cấu hình thông thường.

## 5. Approval decisions — 50 và 100 VU

Workload này đo riêng lookup HR tại thời điểm duyệt. Script dùng executor `per-vu-iterations`; mặc định mỗi VU duyệt 10 đơn LOADTEST Pending bằng request ID riêng:

- 50 VU × 10 iterations = 500 approval attempts.
- 100 VU × 10 iterations = 1.000 approval attempts.
- `DURATION=5m` là `maxDuration`, tức giới hạn tối đa để hoàn thành scenario, **không phải tải duy trì liên tục 5 phút**. Các lượt đã chạy thực tế hoàn thành trong khoảng 1–2 giây.
- P50/p95 chỉ đo thời gian HTTP approve trong workload, không tính login và lần đọc pending inbox ở setup.

**Phải seed trước từng lần chạy Approval**, vì mỗi lần approve làm đơn chuyển khỏi trạng thái Pending. Quy tắc này áp dụng cả lần chạy đầu và mỗi lần repeat.

Seed, sau đó chạy 50 VU:

```powershell
docker compose @compose cp .\scripts\load-test\seed-scale-data.sql sqlserver:/tmp/seed-scale-data.sql

docker compose @compose exec -T sqlserver /bin/bash -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -d master -v EmployeeCount=1000 RequestsPerEmployee=5 ManagerCount=25 PendingPercent=25 -i /tmp/seed-scale-data.sql'

docker compose @compose --profile loadtest run --rm `
  -e VUS=50 `
  -e ITERATIONS_PER_VU=10 `
  -e DURATION=5m `
  -e REPORT_JSON=/reports/approval-50.json `
  k6 run /scripts/approval.js
```

Seed lại lần nữa rồi chạy 100 VU:

```powershell
docker compose @compose cp .\scripts\load-test\seed-scale-data.sql sqlserver:/tmp/seed-scale-data.sql

docker compose @compose exec -T sqlserver /bin/bash -c '/opt/mssql-tools18/bin/sqlcmd -S localhost -U sa -P "$MSSQL_SA_PASSWORD" -C -b -d master -v EmployeeCount=1000 RequestsPerEmployee=5 ManagerCount=25 PendingPercent=25 -i /tmp/seed-scale-data.sql'

docker compose @compose --profile loadtest run --rm `
  -e VUS=100 `
  -e ITERATIONS_PER_VU=10 `
  -e DURATION=5m `
  -e REPORT_JSON=/reports/approval-100.json `
  k6 run /scripts/approval.js
```

Đối với repeat, dùng tên report khác, ví dụ `approval-50-repeat.json` và `approval-100-repeat.json`, đồng thời vẫn seed lại trước mỗi lượt.

Đọc `approval_attempts`, `completed_approvals`, `approval_errors`, `p50_ms`, `p95_ms`, `leave_to_hr_calls`, `leave_to_hr_total_time_ms`, `leave_to_hr_avg_ms` và `leave_to_hr_p95_ms`. Với mỗi lần approve Team, kỳ vọng một HR lookup để xác nhận ManagerId hiện tại; Scope All không thực hiện lookup này.

## 6. Cách ghi nhận kết quả

- Ghi riêng Workforce và Approval; không gộp throughput của hai workload vì hành vi và thời lượng chạy khác nhau.
- Với Approval, giữ các lần chạy đầu và repeat thành các dòng riêng. Không lấy trung bình hoặc thay thế kết quả bất lợi bằng kết quả repeat.
- Ghi commit SHA, branch, ngày/giờ và timezone, cấu hình Compose, số nhân viên/đơn seed, cache state và các lần chạy lỗi setup (nếu có).
- Raw k6 JSON được lưu trong `docs/testing/evidence/dynamic-authorization/`. Các file report cần giữ nguyên để có thể kiểm tra percentile và metrics gốc.
- Kết quả thực tế ngày 12/11/2026 được ghi ở Mục 8. Thời điểm bắt đầu/kết thúc từng lần chạy và SHA từ terminal chưa được nhúng vào k6 JSON; cần đối chiếu SHA tại máy benchmark bằng `git rev-parse HEAD` trước khi coi đây là baseline bất biến.

## 7. Giới hạn và an toàn

- Chạy trên stack `hrbench` cô lập, không trỏ test tới production.
- Benchmark Approval thay đổi trạng thái đơn LOADTEST; seed lại trước từng lần chạy để các lượt bắt đầu từ cùng trạng thái Pending.
- **Cập nhật đến 26/11/2026:** Approval đã có workload `constant-arrival-rate` 50 iteration/s trong 300 giây; cặp cuối 50/100 VU đều hoàn tất 15.000 approvals, 0 dropped iteration và 0 approval error. Chi tiết và các lượt bị loại nằm ở [benchmark results, Mục 15](dynamic-authorization-benchmark-results.md).
- Các mô tả Approval burst/per-vu-iterations ở những mục lịch sử bên dưới chỉ áp dụng cho benchmark cũ tại thời điểm ghi nhận; không dùng chúng để kết luận rằng hiện chưa có bài đo 5 phút.
- Chưa thực hiện soak test dài hơn 300 giây. Chưa thu CPU/RAM/SQL waits đồng bộ để xác định bottleneck; không suy ra production capacity từ benchmark local.
- Không kết luận benchmark đạt chỉ từ HTTP success; đối chiếu dropped iterations, HR-call count, HR latency, request p95 và error rate.
- Không commit file `.env`, token, mật khẩu, hoặc log có dữ liệu nhạy cảm.


## 8. Kết quả benchmark thực tế — 12/11/2026

### 8.1. Metadata và cấu hình lần chạy

| Thuộc tính | Giá trị được ghi nhận |
|---|---|
| Ngày thực hiện | 12/11/2026 |
| Timezone | Asia/Ho_Chi_Minh (UTC+07:00) |
| Branch | `feature/dynamic-authorization-v1` |
| Commit SHA tham chiếu trước benchmark | `23cfcb8ecea6302df6bf3c9fcd6232ee70de81b9` |
| Compose project | `hrbench` |
| Compose files | `docker-compose.yml` + `docker-compose.loadtest.yml` |
| k6 profile | `loadtest` |
| HR / Leave | `localhost:18081` / `localhost:18082` |
| SQL Server / Redis | `localhost:11433` / `localhost:16379` |
| Năm dữ liệu | 2026 |
| Seed | 1.000 nhân viên, 5.000 đơn nghỉ |
| Trạng thái đơn sau seed | 1.250 Pending, 1.250 Approved, 1.250 Rejected, 1.250 Cancelled |
| HR-call metrics | Bật qua `LoadTest__EnableHrCallMetrics=true` trong Leave Service |
| Redis | Container hoạt động healthy trong stack benchmark; không thực hiện bài A/B Redis bật/tắt trong nhóm kết quả này |

**Lưu ý về revision và timestamp:** SHA ở bảng là HEAD của branch được xác minh trước khi ghi nhận benchmark trong phiên làm việc này. Các output k6 đã gửi không tự chứa Git SHA; cần chạy `git rev-parse HEAD` tại checkout đã thực hiện benchmark để xác nhận chính xác SHA gắn với những lần chạy. Thời gian từng lần chạy không được lưu trong summary; chỉ ngày thực hiện được xác nhận. Không suy diễn giờ bắt đầu/kết thúc từ các mốc Docker Stats.

### 8.2. Workforce reads — tải liên tục 5 phút

Workforce dùng executor `constant-vus` với duration 5 phút. RPS trong bảng là trường `rps` do `workforce.js` tính bằng số request chia cho duration cấu hình 300 giây. Trong raw JSON của lần 50 VU, k6 ghi nhận testRunDuration khoảng 302,15 giây và counter rate khoảng 42,68 req/s; đây là cách tính theo thời gian thực tế của k6, khác với trường RPS theo 300 giây cấu hình.

| Chỉ số | 50 VU | 100 VU |
|---|---:|---:|
| Workload requests | 12.897 | 13.607 |
| RPS theo script | 42,99 | 45,36 |
| p50 (ms) | 1.102,77 | 2.212,75 |
| p95 (ms) | 2.236,73 | 4.513,24 |
| HTTP errors | 0 | 0 |
| Error rate | 0% | 0% |
| HR direct requests | 3.222 | 3.397 |
| HR direct avg (ms) | 47,76 | 67,73 |
| HR direct p95 (ms) | 97,28 | 133,94 |
| Leave API requests | 9.675 | 10.210 |
| Leave → HR calls | 3.221 | 3.391 |
| Leave → HR calls / Leave request | 0,3329 | 0,3321 |
| Leave → HR calls / second | 10,74 | 11,30 |
| Leave → HR avg (ms) | 120,40 | 219,20 |
| Leave → HR p95 (ms) | 238,09 | 470,17 |

**Nhận xét Workforce:**

- Tăng VU từ 50 lên 100 làm số request và throughput chỉ tăng khoảng 5,5%, trong khi p50 tăng khoảng 100,5% và p95 tăng khoảng 101,8%.
- Error rate vẫn bằng 0% ở cả hai mức tải.
- Tỷ lệ Leave → HR calls trên mỗi Leave API request gần như không đổi (xấp xỉ 0,333). Chưa thấy dấu hiệu số lần lookup HR tăng bất thường theo VU.
- Độ trễ tăng mạnh trong khi throughput tăng ít cho thấy workload đang có dấu hiệu chạm giới hạn xử lý ở mức 50–100 VU. Số liệu hiện tại chưa đủ để quy nguyên nhân cụ thể cho SQL Server, HR Service, Leave Service, network hoặc connection pool.

### 8.3. Approval decisions — burst concurrency

Approval dùng `per-vu-iterations`, `ITERATIONS_PER_VU=10`. Mỗi lần chạy chỉ thực hiện 10 quyết định trên mỗi VU. Bốn lần chạy đều hoàn thành dưới khoảng 2 giây; `DURATION=5m` chỉ là thời hạn tối đa, không phải thời gian duy trì tải.

| Lần chạy | VU | Planned | Completed | p50 (ms) | p95 (ms) | Approval errors | Leave → HR calls | HR avg (ms) | HR p95 (ms) | Thời gian scenario |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Lần đầu | 50 | 500 | 500 | 27,62 | 833,40 | 0 | 500 | 12,66 | 62,76 | ~1,6 s |
| Lần đầu | 100 | 1.000 | 1.000 | 57,33 | 167,79 | 0 | 1.000 | 8,53 | 20,58 | ~1,4 s |
| Repeat | 50 | 500 | 500 | 20,65 | 89,97 | 0 | 500 | 4,31 | 9,82 | ~0,9 s |
| Repeat | 100 | 1.000 | 1.000 | 58,51 | 138,63 | 0 | 1.000 | 14,95 | 49,38 | ~1,4 s |

Error rate và HTTP error đều bằng 0 trong cả bốn lần chạy. Mỗi approval phát sinh đúng một Leave → HR call theo metric được trả về từ response header.

**Nhận xét Approval:**

- Cả bốn lượt đều hoàn thành đủ số approval dự kiến: 500 ở 50 VU và 1.000 ở 100 VU.
- So sánh hai lượt repeat: khi tăng VU gấp đôi, p50 tăng từ 20,65 lên 58,51 ms; p95 tăng từ 89,97 lên 138,63 ms. HR lookup avg tăng từ 4,31 lên 14,95 ms và HR lookup p95 tăng từ 9,82 lên 49,38 ms.
- Lượt 50 VU đầu có p95 833,40 ms, cao hơn đáng kể so với repeat 89,97 ms. Lượt 100 VU đầu có p95 167,79 ms, so với repeat 138,63 ms. Điều này cho thấy biến động giữa các lần chạy; không dùng một lần chạy duy nhất để kết luận xu hướng ổn định.
- Chưa đủ cơ sở để kết luận 100 VU có hiệu năng tốt hơn 50 VU. Cần tiếp tục lặp lại cùng điều kiện và thu thập trace/metrics chi tiết nếu cần xác định điểm nghẽn.

Một lần repeat 50 VU ban đầu bị dừng ở `setup()` vì chỉ còn 250 đơn LOADTEST Pending sau lượt 100 VU trước đó, trong khi cần 500. Lần setup lỗi không chạy workload và không được tính vào bảng. Sau khi chạy lại seed, repeat 50 VU hoàn thành đủ 500 approvals.

### 8.4. Docker Stats và giới hạn đo tài nguyên

File Docker Stats được thu thập theo chu kỳ dự kiến 5 giây, thực tế các timestamp cách nhau khoảng 7 giây, trong khoảng 11:44:24–11:51:21 ngày 12/11/2026. Các mẫu ghi nhận mức CPU cao nhất trong cửa sổ lấy mẫu:

| Container | CPU cao nhất trong các mẫu | RAM quan sát được |
|---|---:|---:|
| HR Service | 2,73% | khoảng 391–426 MiB |
| Leave Service | 3,01% | khoảng 1,097–1,122 GiB |
| SQL Server | 4,93% | khoảng 1,196–1,213 GiB |
| Redis | 2,73% | khoảng 5,9–8,4 MiB |

Đây là snapshot lấy mẫu, không phải peak CPU/RAM chính xác. Đặc biệt, Approval scenario chỉ kéo dài khoảng 1–2 giây trong khi chu kỳ lấy mẫu khoảng 7 giây; do đó có thể bỏ lỡ hoàn toàn thời điểm xử lý đồng thời cao nhất. Không dùng bảng này để kết luận CPU không phải nút thắt.

### 8.5. Kết luận và giới hạn nghiệm thu

- **Tính đúng đắn:** Workforce và cả bốn lượt Approval đều có 0 HTTP/approval errors theo summary được cung cấp.
- **Workforce:** tăng từ 50 lên 100 VU làm throughput tăng ít, p95 tăng khoảng gấp đôi. Đây là tín hiệu cần điều tra trước khi tăng tải cao hơn.
- **Approval:** kiểm tra burst concurrency thành công với 50 và 100 VU; một HR lookup được ghi nhận cho mỗi approval. p95 và HR lookup latency có biến động giữa các lượt.
- **Trạng thái tại ngày 12/11/2026:** khi viết kết luận lịch sử này, Approval mới chỉ có burst/per-vu-iterations nên chưa có sustained workload 5 phút. Nội dung này đã được supersede bởi benchmark `constant-arrival-rate` ngày 26/11/2026 ở Mục 13: target 50 approvals/s × 300 giây, hai pool 50/100 VU đều hoàn tất 15.000/15.000 với 0 dropped và 0 HTTP error.
- **Chưa xác định bottleneck:** cần đo tài nguyên liên tục hoặc dùng tracing/SQL metrics theo đúng thời gian scenario, rồi mới quyết định tối ưu query, connection pool hay HTTP HR lookup.
- **Không thực hiện Redis on/off comparison:** dữ liệu ở đây chỉ phản ánh cấu hình Redis đang hoạt động; không được diễn giải thành bằng chứng về mức cải thiện nhờ Redis.

Raw report theo đường dẫn cấu hình:

- `workforce-50.json`
- `workforce-100.json`
- `approval-50.json`
- `approval-100.json`
- `approval-50-repeat.json`
- `approval-100-repeat.json`



## 9. Xác minh hợp đồng phân trang và benchmark đúng revision

### 9.1. Rebuild service từ HEAD hiện tại

Không dùng lại container cũ khi benchmark thay đổi query hoặc pagination contract.

```powershell
git switch master
git pull --ff-only origin master
$gitSha = (git rev-parse HEAD).Trim()

$compose = @(
    "-p", "hrbench",
    "-f", "docker-compose.yml",
    "-f", "docker-compose.loadtest.yml"
)

docker compose @compose build hr-service leave-service
if ($LASTEXITCODE -ne 0) { throw "Build HR/Leave failed." }

docker compose @compose up -d --force-recreate hr-service leave-service
if ($LASTEXITCODE -ne 0) { throw "Recreate HR/Leave failed." }

Invoke-RestMethod http://localhost:18081/health
Invoke-RestMethod http://localhost:18082/health

Write-Host "Git SHA: $gitSha"
```

### 9.2. Chạy workload có phân trang 10/50/100

Mỗi lần chạy giữ nguyên 100 VU, 5 phút và cùng database snapshot. Workforce chỉ đọc dữ liệu; không chạy Approval hoặc seed lại trong lúc đang so sánh các page size.

```powershell
foreach ($size in @(10, 50, 100)) {
    foreach ($run in @(1, 2, 3)) {
        .\scripts\load-test\run-workforce-benchmark.ps1 -Vus 100 -PageSize $size -Year 2026
    }
}
```

Mỗi lần chạy tự tạo tên raw/summary có timestamp riêng và xác minh Git SHA
khớp HEAD. Chạy tuần tự, dùng cùng database snapshot và không seed lại giữa
các page size. Không yêu cầu `IMAGE_TAG` hoặc image ID để hoàn thành mục
gắn Git SHA.

K6 setup kiểm tra trước mỗi lượt rằng bỏ page/pageSize ở Employees, Leave Requests, Pending Approval và Manager Team phải trả HTTP 400. Sau đó mới warm-up endpoint với page size hợp lệ. Nếu contract check thất bại, script dừng ở setup; không được coi lượt đó là benchmark thành công.

Raw JSON nằm trong `docs/testing/evidence/dynamic-authorization/`. Kiểm tra trường `benchmark_metadata` trong từng JSON, đặc biệt `git_sha`, `image_tag`, `page_size`, `vus`, `duration` và `generated_at_utc`, trước khi đưa kết quả vào báo cáo.

### 9.3. Chạy API contract tests

HR API có test xác nhận Employees list từ chối thiếu/sai page và pageSize. Leave API có TestServer coverage cho Employees tương ứng ở HR và cả ba list endpoint Leave: danh sách toàn bộ, danh sách mine và pending approval.

```powershell
dotnet test .\src\hr-service\HrService.slnx
dotnet test .\src\leave-service\LeaveService.slnx
```

Để nghiệm thu cả integration với SQL Server/Redis, phải cấu hình `HR_TEST_SQL_CONNECTION_STRING` và `HR_TEST_REDIS_CONNECTION_STRING` như Mục 2. Điều kiện cuối cùng vẫn là `failed = 0`, `skipped = 0` ở cả hai solution. TestServer contract tests không thay thế SQL/Redis integration tests.


## 10. Workforce paged-v2 mới nhất và cách gắn revision — 16/11/2026

### 10.1. Kết quả đã có

Sáu raw JSON được commit trong docs/testing/evidence/dynamic-authorization/:
- 50 VU: workforce-50vu-paged-v2-run1/2/3.json
- 100 VU: workforce-100vu-paged-v2-run1/2/3.json

Tất cả dùng duration 5m, PAGE_SIZE=50, year=2026; các lượt kéo dài xấp xỉ 300 giây và error rate 0%. Trung bình:
- 50 VU: 454,07 RPS; p50 trung bình 9,37 ms; p95 trung bình 17,85 ms.
- 100 VU: 764,14 RPS; p50 trung bình 23,66 ms; p95 trung bình 73,28 ms.

Xem từng lần và cách diễn giải tại dynamic-authorization-benchmark-results.md.

**Giới hạn bằng chứng:** benchmark_metadata trong cả sáu raw JSON đang ghi git_sha=not-provided và image_tag=not-provided. Không gắn các kết quả này với một binary/revision chính xác; không xem đây là baseline bất biến cho nghiệm thu. Các số liệu ở các mục trước thuộc ngày 12–13/11 là lịch sử, không thay thế kết quả mới. PR #29 ngày 30/11 đã bổ sung runner bắt buộc Git SHA và xác minh fixture 1.000/5.000/25; kết quả mới được lưu riêng tại bốn file `workforce-*-20261130-*-raw/summary.json` trong cùng thư mục evidence. Sáu JSON ngày 16/11 nói trên vẫn giữ `not-provided`; không gán hồi tố SHA cho chúng.

### 10.2. Gắn Git SHA cho lần chạy tiếp theo

Dùng runner thay vì tự truyền biến môi trường thủ công:

```powershell
.\scripts\load-test\run-workforce-benchmark.ps1 -Vus 50 -PageSize 50 -Year 2026
```

Runner lấy SHA bằng `git rev-parse HEAD`, yêu cầu đủ 40 ký tự hex và source
đã commit sạch, build/recreate HR + Leave từ source đó, rồi truyền SHA vào k6.
Nó ghi cả raw và summary JSON, sau đó đọc lại hai file để xác minh
`benchmark_metadata.git_sha` và `git_sha` khớp đúng HEAD.

Có thể chạy lượt 100 VU bằng cách đổi `-Vus 100`. Phải chạy tuần tự và không
chạy workload khác đồng thời. Runner không seed, không xóa database và không
xóa volume `hrbench`; thực hiện seed/verify theo Mục 3 trước khi chạy nếu
dataset chưa sẵn sàng.

### 10.3. Điều kiện so sánh và giới hạn

- Ghi Git SHA đầy đủ của source chạy benchmark trong cả raw và summary report. Git SHA là metadata bắt buộc; không bắt buộc image ID trong evidence.
- Seed/load test chỉ thực hiện trong project hrbench riêng. Không xóa volume stack phát triển hr-leave.
- Workforce là sustained load 5 phút; Approval script là per-vu-iterations burst, không ghép RPS hoặc percentile hai workload.
- Custom HR metrics ghi request đo trong vòng VU, loại trừ login, pagination-contract checks và warm-up.
- P95 trung bình giữa các lần chạy chỉ là descriptive average; muốn p95 của một phân phối gộp phải xử lý raw observations phù hợp, không lấy trung bình các p95.
- Đo CPU, memory, SQL waits, query duration và connection pool trong cùng cửa sổ 5 phút trước khi kết luận bottleneck.
- Không dùng số liệu local benchmark để cam kết production throughput.




### 10.3. Kết quả xác minh sau PR #29 — 30/11/2026

Hai lượt chạy tuần tự trên cùng SHA đo workload `e147249170e1ccc08aa7070bafbb48d8bfef8342`, fixture Workforce `1000 employees / 5000 leave requests / 25 managers`, PAGE_SIZE=50, YEAR=2026, duration=5m. Runner xác nhận fixture trước khi gọi k6 và xác minh Git SHA trong cả raw + summary:

| Chỉ số | 50 VU | 100 VU |
|---|---:|---:|
| Requests | 137.975 | 255.233 |
| RPS | 459,92 | 850,78 |
| P50 | 5,33 ms | 10,72 ms |
| P95 | 20,07 ms | 43,68 ms |
| HTTP errors | 0 | 0 |
| Interrupted iterations | 0 | 0 |

Evidence:
- `workforce-50vu-page50-20261130-140726-raw.json`
- `workforce-50vu-page50-20261130-140726-summary.json`
- `workforce-100vu-page50-20261130-135747-raw.json`
- `workforce-100vu-page50-20261130-135747-summary.json`

Lượt 100 VU chạy trước 50 VU; không seed lại giữa hai lượt. Có thể có ảnh hưởng warm-cache ở lượt sau, vì vậy không xem thứ tự này là A/B test cân bằng. Xem bảng phân tích và so sánh v4 trong [benchmark results, Mục 4.4](dynamic-authorization-benchmark-results.md).

## 11. Kết quả xác minh sau merge — 20/11/2026

### 11.1. Seed scale data đã chạy thành công

Trên PowerShell tại repository, lệnh đã thực thi thành công:

```powershell
docker cp .\scripts\load-test\seed-scale-data.sql hrbench-sqlserver-1:/tmp/seed-scale-data.sql

docker exec hrbench-sqlserver-1 /opt/mssql-tools18/bin/sqlcmd -b -C -S localhost -U sa -P "$env:SA_PASSWORD" -d master -v EmployeeCount="1000" RequestsPerEmployee="5" ManagerCount="25" PendingPercent="25" -i /tmp/seed-scale-data.sql

if ($LASTEXITCODE -ne 0) {
    throw "Seed script thất bại"
}
```

Output trả về 1.000 employees, 5.000 leave requests, năm 2026. SELECT xác nhận:

| Status | Total |
|---|---:|
| Pending | 1.250 |
| Approved | 1.250 |
| Rejected | 1.250 |
| Cancelled | 1.250 |
| **Total** | **5.000** |

Lỗi schema trước đó đã được sửa trong seed script: SQL insert dùng cột `PolicyDays`, không dùng `Entitled` vì `Entitled` là thuộc tính `[NotMapped]` trong C#.

### 11.2. Approval 100 VU đã hoàn tất

Lệnh chạy đã dùng:

```powershell
docker compose -p hrbench -f docker-compose.yml -f docker-compose.loadtest.yml --profile loadtest run --rm -e VUS=100 -e DURATION=5m -e LOADTEST_MANAGER_COUNT=25 -e MANAGER_PASSWORD=$env:DEMO_MANAGER_PASSWORD -e REPORT_JSON=/reports/approval-100vu-after-seed.json k6 run /scripts/approval.js
```

| Metric | Kết quả |
|---|---:|
| Planned approvals | 1.000 |
| Approval attempts | 1.000 |
| Completed approvals | 1.000 |
| Approval errors | 0 |
| Error rate | 0 |
| P50 | 61,6436 ms |
| P95 | 193,4192 ms |
| Leave → HR calls | 2.000 |
| Leave → HR average | 7,4935 ms |
| Leave → HR P95 | 17,03 ms |

Scenario hoàn tất khoảng 1,4 giây; tổng lệnh k6 khoảng 3,7 giây. Do executor là `per-vu-iterations`, `DURATION=5m` là maxDuration chứ không phải thời gian tải liên tục. Cần seed lại trước mỗi lượt Approval tiếp theo vì các request được approve sẽ rời khỏi Pending inbox.

### 11.3. Giới hạn evidence

- Output của lượt mới chưa kèm Git SHA và immutable image IDs. Xác nhận checkout tại máy benchmark bằng `git rev-parse HEAD` trước khi gắn kết quả vào revision.
- K6 được cấu hình ghi raw report tới `docs/testing/evidence/dynamic-authorization/approval-100vu-after-seed.json`. Kiểm tra file local bằng `Test-Path`; chỉ khi file tồn tại mới add/commit raw JSON.
- Lượt 100 VU mới có một lần chạy; P95 193,42 ms cần được xác nhận bằng repeat cùng điều kiện.
- Đây không phải soak test. Dùng scenario duration-based riêng nếu cần đo tải duy trì.
- Không dùng benchmark local này để cam kết production capacity.

Lưu ý: các kết quả HR 155/155, Leave 123/123 và Web 79 tests đã được ghi nhận trong phiên kiểm thử dự án; SHA của checkout ở các lượt đó chưa được lưu. Muốn chứng minh hồi quy trên merge commit chính xác, chạy lại các lệnh ở Mục 2 và lệnh Web ở tài liệu demo-and-acceptance.md, rồi lưu SHA cùng log/TRX.

## 12. Approval sustained constant-vus — 25/11/2026

### 12.1. Cấu hình môi trường

Stack chạy tách biệt bằng Compose project `hrbench`, dùng hai file `docker-compose.yml` và `docker-compose.loadtest.yml`, profile `loadtest`. Các cổng host: HR `18081`, Leave `18082`, SQL Server `11433`, Redis `16379`. K6 chạy trong image `grafana/k6:latest`; script được mount read-only tại `/scripts`, thư mục `docs/testing/evidence/dynamic-authorization/` được mount tại `/reports`. `LoadTest__EnableHrCallMetrics=true` được bật cho Leave Service.

Workload sử dụng `scripts/load-test/approval-sustained.js`, executor `constant-vus`, gọi `PATCH /api/v1/leave-requests/{id}/decision` với quyết định approve. Think time là 1 giây. RPS báo cáo được chuẩn hóa theo 300 giây workload, không theo tổng thời gian lệnh k6.

### 12.2. Seed và kiểm tra capacity

| Tham số | 50 VU | 150 VU |
|---|---:|---:|
| `SEED_EMPLOYEE_COUNT` | 4.000 | 5.000 |
| `REQUESTS_PER_EMPLOYEE` | 20 | 20 |
| Tổng requests | 80.000 | 100.000 |
| `SEED_PENDING_PERCENT` | 50 | 50 |
| Pending requests | 40.000 | 50.000 |
| `LOADTEST_MANAGER_COUNT` | 25 | 25 |
| Pending / Manager | 1.600 | 2.000 |
| `MAX_APPROVALS_PER_VU` | 400 | 333 |

Seed bằng `scripts/load-test/seed-scale-data.sql`. Đối với lượt 150 VU, verifier `scripts/load-test/verify-approval-seed.sql` được chạy với `ManagerCount=25` và `ExpectedPendingPerManager=2000`; toàn bộ 25 Manager đủ số Pending. Tham số `MAX_APPROVALS_PER_VU=333` tạo capacity 49.950 request ID, phù hợp với số Pending đã seed.

### 12.3. Lệnh chạy đã dùng cho 150 VU

PowerShell tại thư mục repository:

```powershell
$compose = @(
  "-p", "hrbench",
  "-f", "docker-compose.yml",
  "-f", "docker-compose.loadtest.yml",
  "--profile", "loadtest"
)

docker compose @compose run --rm `
  -e VUS=150 `
  -e DURATION=5m `
  -e LOADTEST_MANAGER_COUNT=25 `
  -e MAX_APPROVALS_PER_VU=333 `
  -e THINK_TIME_SECONDS=1 `
  -e SEED_EMPLOYEE_COUNT=5000 `
  -e REQUESTS_PER_EMPLOYEE=20 `
  -e SEED_PENDING_PERCENT=50 `
  -e GIT_SHA=$env:GIT_SHA `
  -e HR_IMAGE_ID=$env:HR_IMAGE_ID `
  -e LEAVE_IMAGE_ID=$env:LEAVE_IMAGE_ID `
  -e REPORT_JSON=$env:REPORT_JSON `
  k6 run /scripts/approval-sustained.js
```

Giá trị metadata được in ra ở lượt này: `GIT_SHA=c4497f70b1e39b3954b576a2a8ff081f7f948336`, `HR_IMAGE_ID=not-provided`, `LEAVE_IMAGE_ID=not-provided`. Raw report path qua `REPORT_JSON` chưa được xác minh có file tương ứng trên branch.

### 12.4. Kết quả đã ghi nhận

| Chỉ số | 50 VU | 150 VU |
|---|---:|---:|
| Attempts / completions | 14.688 / 14.688 | 43.622 / 43.622 |
| Throughput (trên 300 giây) | 48,96 approvals/s | 145,41 approvals/s |
| P50 | 19,70 ms | 26,01 ms |
| P95 | 32,0955 ms | 46,40 ms |
| Errors | 0 | 0 |
| Error rate | 0% | 0% |
| Leave → HR calls | Không có trong summary | 87.244 |
| Leave → HR avg / p95 | Không có trong summary | 3,5656 / 7,97 ms |

Với lượt 150 VU, `test_run_duration_ms` khoảng 373.376 ms tính cả setup/graceful stop. Scenario workload chạy 5 phút; k6 kết thúc với 43.622 iterations complete và 0 interrupted. Không lấy 373 giây làm mẫu số throughput.

### 12.5. Giới hạn và điều kiện merge

- Summary 50 VU không kèm raw JSON hoặc SHA checkout chính xác. File `approval-constant-vus-50-5m-rerun.json` đang có trong repository là lượt khác (14.659 completions), không thay thế summary 14.688 completions.
- Lượt 150 VU có SHA `c4497f7...`, không trùng PR head `61f22ad...` được GitHub báo tại thời điểm cập nhật; image IDs không được thu thập. Không mô tả đây là benchmark đúng binary của PR head.
- Hai file summary JSON mới được lưu trong evidence folder để giữ các chỉ số người chạy cung cấp. Chúng không chứa raw observations k6.
- Chưa lưu Docker CPU/RAM, SQL waits hoặc query durations đồng bộ với workload; không xác định bottleneck từ lần đo này.
- Đây là kết quả local, không suy ra production capacity. Phạm vi benchmark đã dừng ở 150 VU × 5 phút; không chạy cao hơn hoặc soak test.

### 12.6. Cửa kiểm tra chức năng và build trước khi merge

Chạy sau khi pull commit tài liệu mới nhất của nhánh PR:

```powershell
dotnet test src\hr-service\HrService.slnx
if ($LASTEXITCODE -ne 0) { throw "HR Service tests failed" }

dotnet test src\leave-service\LeaveService.slnx
if ($LASTEXITCODE -ne 0) { throw "Leave Service tests failed" }

docker run --rm -v "${PWD}\src\web:/app" -w /app --tmpfs /app/node_modules:exec node:20-alpine sh -lc "npm ci && npm audit && npm test -- --run && npm run build"
if ($LASTEXITCODE -ne 0) { throw "Web audit, tests or build failed" }
```

Không ghi nhận các bài kiểm tra trên là PASS cho commit tài liệu mới cho tới khi có output từ máy chạy local. Chỉ merge PR sau khi cả HR, Leave, Web audit/test/build đều thành công và thay đổi được rà soát.


## 13. Approval benchmark — cấu hình dùng chung và constant-arrival-rate

Từ PR #16, Approval benchmark dùng một nguồn cấu hình tại `scripts/load-test/approval-benchmark.config.json`. Runner tự seed, xác minh Pending theo từng Manager rồi mới chạy k6. Workload `constant-arrival-rate` đặt target 50 iteration/giây trong 300 giây, tương đương 15.000 approval dự kiến.

### 13.1. Điều kiện và metadata

| Thuộc tính | Giá trị |
|---|---|
| Git SHA | `d34ca9100f1db34261b7792dcc2058855bcd29aa` |
| HR image | `sha256:8eccc09571553866449c312854526453e167ee01f1009491318b22dda8de4d04` |
| Leave image | `sha256:fbb2ed6121920bbabc9923fdd3396c300331ebab098b91403c4c2a35dcb30911` |
| Target rate / duration | 50 iteration/s × 300 giây |
| Planned approvals | 15.000 |
| Seed | 5.000 nhân viên, 100.000 đơn, 50% Pending |
| Manager | 25 |
| Pending sau seed | 50.000 tổng cộng; 2.000 mỗi Manager |
| Pending cần | 600 mỗi Manager |

Hai lần chạy dùng cùng source revision, image IDs, seed và workload; chỉ khác pool VU. Runner seed lại và xác minh đủ Pending cho cả 25 Manager trước mỗi lần chạy.

### 13.2. Kết quả xác minh

| Chỉ số | Pool 50/50 | Pool 100/100 |
|---|---:|---:|
| Approval attempts | 15.000 | 15.000 |
| Approval thành công | 15.000 | 15.000 |
| Approval rate chuẩn hóa theo cửa sổ workload 300s (15.000 / 300) | 50/s | 50/s |
| Raw k6 `approval_requests.rate` (toàn `testRunDuration`) | 46,43/s | 46,52/s |
| Dropped iterations | 0 | 0 |
| Dropped rate | 0% | 0% |
| Approval errors | 0 | 0 |
| Error rate | 0% | 0% |
| Approval p50 | 12,88 ms | 13,43 ms |
| Approval p95 | 16,21 ms | 20,50 ms |
| Leave → HR calls | 30.000 | 30.000 |
| Leave → HR average | 2,22 ms | 2,39 ms |
| Leave → HR p95 | 3,31 ms | 3,91 ms |
| k6 iterations | 15.000 | 15.001 |
| Out-of-plan iterations | 0 | 1 |


`approval_requests.rate` trong raw JSON được k6 tính trên toàn bộ `testRunDurationMs`, gồm cả thời gian setup/teardown: pool 50 chạy 323,048 giây nên raw rate là 46,4328/s; pool 100 chạy 322,435 giây nên raw rate là 46,5210/s. Đây khác với rate chuẩn hóa theo cửa sổ workload 300 giây (15.000 / 300 = 50/s). Vì vậy 50/s là target/throughput chuẩn hóa theo scenario, không phải counter rate của toàn bộ tiến trình k6.

### 13.3. Diễn giải và giới hạn

- Cả hai pool đều hoàn thành 15.000 approvals trong 300 giây, đạt target 50 approvals/s, không có dropped iteration hoặc approval error.
- Pool 100/100 có một lần gọi scenario ngoài kế hoạch với index 15000. Guard bỏ qua lần gọi đó trước HTTP request. Vì vậy `k6_iterations=15001` và `out_of_plan_iterations=1`, nhưng chỉ có 15.000 approval HTTP attempts và thành công; không phát sinh approval thứ 15.001.
- Pool 50/50 đã đủ để duy trì target. Trong hai lượt đo này, tăng lên 100 VU không làm tăng throughput và có p95 cao hơn; chưa có dữ liệu CPU/RAM/SQL waits đồng bộ để giải thích khác biệt.
- Đây là benchmark local, không suy ra production capacity hoặc kết luận bottleneck.
- Bảng đầy đủ bốn lượt constant-arrival-rate ngày 26/11, commit đo theo từng lượt và lý do loại lượt 50 VU 11:18:07 (27 dropped iterations) được lưu tại [Benchmark results, Mục 15.2](dynamic-authorization-benchmark-results.md).

Evidence raw và summary đã được lưu trong `docs/testing/evidence/dynamic-authorization/`:
- Pool 50/50: `approval-arrival-rate-50rps-50-vu-pool-20261126-131504`
- Pool 100/100: `approval-arrival-rate-50rps-100-vu-pool-20261126-132221`

Hướng dẫn chạy và phân tích: [Approval benchmark guide](approval-benchmark-guide.md).
