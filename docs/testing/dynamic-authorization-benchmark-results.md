# Kết quả benchmark Dynamic RBAC và HR lookup

## 1. Thông tin lần đo

| Thuộc tính | Giá trị |
|---|---|
| Ngày thực hiện | 12/11/2026 |
| Branch | `feature/dynamic-authorization-v1` |
| Compose project | `hrbench` |
| Compose files | `docker-compose.yml`, `docker-compose.loadtest.yml` |
| HR / Leave | ASP.NET Core trên .NET 10 |
| Database | SQL Server 2022 |
| Cache | Redis 7 |
| Load generator | Image `grafana/k6:latest` |
| HR metrics | Bật qua `LoadTest__EnableHrCallMetrics=true` trong Compose load-test |

Stack benchmark sử dụng cổng riêng: HR `18081`, Leave `18082`, SQL Server `11433`, Redis `16379`. Kết quả là số liệu thực thi trên máy local do người chạy benchmark cung cấp; không phải kết quả CI hoặc môi trường production.

Branch HEAD tại thời điểm cập nhật tài liệu là `23cfcb8ecea6302df6bf3c9fcd6232ee70de81b9`. SHA được checkout trên máy tại đúng thời điểm chạy benchmark chưa được ghi lại riêng; cần đối chiếu `git rev-parse HEAD` nếu sử dụng số liệu này trong biên bản nghiệm thu chính thức.

## 2. Dữ liệu và kiểm thử trước benchmark

Seed script `scripts/load-test/seed-scale-data.sql` tạo/cập nhật:

| Dữ liệu | Số lượng |
|---|---:|
| Load-test employees | 1.000 |
| Leave requests | 5.000 |
| Pending | 1.250 |
| Approved | 1.250 |
| Rejected | 1.250 |
| Cancelled | 1.250 |

Các đơn và nhân viên có dấu hiệu nhận diện kiểm thử `LOADTEST:` / `LT*`. Script seed gán nhân viên kiểm thử vào cùng một Manager đang hoạt động để tạo quan hệ Team có thể kiểm tra trong bài Approval. Seed lại sẽ xóa và tạo lại dữ liệu load-test cùng số dư tương ứng; không chạy trên database production.

Hai solution test đã được người chạy xác nhận trước đợt benchmark:

| Test suite | Passed | Failed | Skipped |
|---|---:|---:|---:|
| HR Service | 114 | 0 | 0 |
| Leave Service | 61 | 0 | 0 |
| **Tổng** | **175** | **0** | **0** |

## 3. Cách hiểu hai workload

### 3.1. Workforce reads

Script `scripts/load-test/workforce.js` dùng executor `constant-vus`, chạy liên tục theo `DURATION=5m` ở 50 hoặc 100 VU. Custom counter `workforce_requests` chỉ tính request đo trong workload; các request login và warm-up ở `setup()` không được cộng vào counter này.

RPS trong summary của script được tính bằng:

`workforce_requests / 300 giây`

Do đó RPS bên dưới là throughput theo thời lượng cấu hình 5 phút, không phải phép chia cho toàn bộ thời gian process kết thúc (bao gồm setup/graceful stop).

### 3.2. Approval decisions

Script `scripts/load-test/approval.js` dùng executor `per-vu-iterations`, mặc định `ITERATIONS_PER_VU=10`. Vì vậy:

- 50 VU tạo 500 approval attempts.
- 100 VU tạo 1.000 approval attempts.
- `DURATION=5m` được truyền vào `maxDuration`: đây là giới hạn tối đa để hoàn thành scenario, **không phải thời lượng tải duy trì 5 phút**.
- Các lần chạy thực tế hoàn thành trong khoảng 0,9–1,6 giây theo output k6.
- P50/p95 approval chỉ đo thời gian HTTP request approve; login và lần đọc pending inbox ở `setup()` không nằm trong các metric này.

Mỗi approval request kiểm tra trạng thái Team bằng cách gọi HR từ Leave Service. Vì approval làm thay đổi Pending thành Approved, phải seed lại trước **mỗi lần chạy Approval**, bao gồm cả các lần repeat.

## 4. Kết quả Workforce

### 4.1. Hiệu năng tổng thể

| Chỉ số | 50 VU | 100 VU |
|---|---:|---:|
| Thời lượng cấu hình | 5 phút | 5 phút |
| Workload requests | 12.897 | 13.607 |
| RPS từ custom summary (requests / 300 giây cấu hình) | 42,99 | 45,36 |
| P50 | 1.102,77 ms | 2.212,75 ms |
| P95 | 2.236,73 ms | 4.513,24 ms |
| HTTP errors | 0 | 0 |
| Error rate | 0% | 0% |

Khi tăng gấp đôi VU, throughput tăng khoảng 5,5%, trong khi p50 và p95 đều xấp xỉ gấp đôi. Đây là dấu hiệu khả năng xử lý không tăng tương ứng với concurrency ở mức tải đã thử. Kết quả chưa xác định được nút thắt nằm ở HR Service, Leave Service, SQL Server, payload hay tài nguyên máy.

### 4.2. HR lookup và phân bổ request

| Chỉ số | 50 VU | 100 VU |
|---|---:|---:|
| HR direct requests | 3.222 | 3.397 |
| HR direct tổng thời gian | 153.874,55 ms | 230.071,17 ms |
| HR direct avg | 47,76 ms | 67,73 ms |
| HR direct p95 | 97,28 ms | 133,94 ms |
| Leave API requests | 9.675 | 10.210 |
| Leave → HR calls | 3.221 | 3.391 |
| Leave → HR calls/giây | 10,74 | 11,30 |
| Leave → HR calls/Leave request | 0,3329 | 0,3321 |
| Leave → HR tổng thời gian | 387.812,57 ms | 743.290,80 ms |
| Leave → HR avg | 120,40 ms | 219,20 ms |
| Leave → HR p95 | 238,09 ms | 470,17 ms |

Tỷ lệ Leave → HR calls trên Leave request gần như giữ nguyên ở khoảng 0,333. Số liệu phù hợp với workload phân phối giữa các endpoint Leave, trong đó chỉ một phần request cần tra cứu Team từ HR. Không có dấu hiệu số lần gọi HR trên mỗi request tăng bất thường khi chuyển từ 50 lên 100 VU.

Ở JSON đầy đủ của Workforce 50 VU, k6 ghi nhận `data_received = 13.169.061.067 bytes` trên 12.903 HTTP requests, tương đương xấp xỉ 1,02 MB mỗi HTTP request nếu tính cả request setup. Cần kiểm tra kích thước response và cơ chế phân trang của các endpoint đọc dữ liệu trước khi kết luận đây là mức truyền tải mong muốn. Chưa có số liệu `data_received` tương ứng được cung cấp cho Workforce 100 VU.

### 4.3. Nhận xét Workforce

- Hai lần chạy đều có 0 HTTP errors.

### 4.4. Điều tra và benchmark xác nhận lại ngày 30/11/2026

#### Lượt bất thường ban đầu — không hợp lệ để so sánh baseline

Lượt 100 VU lúc 13:10:30 trên SHA
`5b20de09b723a03b7420a44eb7dc20b0b4faae85` ghi nhận 7.485 requests,
24,95 RPS, p50 1.522,52 ms, p95 13.670,96 ms và 0 HTTP errors. Git SHA đã
khớp raw/summary nhưng runner lúc đó chưa xác minh fixture.

Đối chiếu cấu hình seed cho thấy Approval benchmark có thể dùng 5.000 nhân viên
× 20 đơn (100.000 đơn), trong khi Workforce v4 dùng 1.000 nhân viên × 5 đơn
(5.000 đơn). Runner cũ không kiểm tra fixture và seed giảm quy mô không dọn hết
nhân viên load-test dư. Vì vậy lượt này không đủ điều kiện so sánh với baseline
v4 và không chứng minh regression do riêng một commit.

Một chi phí đọc dư thừa cũng được xác định trong Calendar: đường đọc dùng chung
repository path với danh sách, nạp `YearAllocations` và đọc balances cho từng
đơn trong tháng dù Calendar không cần các dữ liệu đó. PR này tách Calendar sang
DTO projection gọn và thêm index `Status, StartDate`. Seed Workforce được phân
bố lại trên năm; runner xác minh fixture trước khi chạy.

#### Kết quả sau sửa — fixture đã xác minh

Cả hai lượt dưới đây do người chạy cung cấp từ terminal. Runner xác nhận Git SHA
trong raw và summary JSON, đồng thời xác minh fixture `workforce-1000x5-v1`
(1.000 employees / 5.000 leave requests / 25 managers).

| Thuộc tính | Workforce 50 VU | Workforce 100 VU |
|---|---:|---:|
| Thời điểm | 14:07:26 | 13:57:47 |
| Git SHA | `e147249170e1ccc08aa7070bafbb48d8bfef8342` | `e147249170e1ccc08aa7070bafbb48d8bfef8342` |
| Fixture | 1.000 / 5.000 / 25 | 1.000 / 5.000 / 25 |
| Page size / year / duration | 50 / 2026 / 5m | 50 / 2026 / 5m |
| Requests | 137.975 | 255.233 |
| RPS | 459,92 | 850,78 |
| P50 | 5,33 ms | 10,72 ms |
| P95 | 20,07 ms | 43,68 ms |
| HTTP errors | 0 | 0 |
| HR direct requests | 34.495 | 63.807 |
| HR direct avg / p95 | 6,50 / 11,28 ms | 12,86 / 27,67 ms |
| Leave → HR calls | 34.494 | 63.805 |
| Leave → HR avg / p95 | 2,52 / 4,98 ms | 5,95 / 14,63 ms |

So với trung vị v4 (mục 11.2), Workforce mới cải thiện như sau:

| Chỉ số | 50 VU | 100 VU |
|---|---:|---:|
| RPS | +3,0% | +14,1% |
| P50 | giảm 48,7% | giảm 58,3% |
| P95 | giảm 13,1% | giảm 47,6% |

Khi tăng concurrency từ 50 lên 100 VU, throughput tăng 85,0% trong khi VU tăng
100%; p95 tăng từ 20,07 lên 43,68 ms. Cả hai lượt hoàn tất toàn bộ iteration,
không có HTTP errors hoặc iteration bị gián đoạn.

#### Giới hạn khi diễn giải

- Hai lượt dùng cùng SHA, page size, duration và fixture; không seed lại giữa
  hai lượt. Tuy nhiên lượt 100 VU chạy trước, lượt 50 VU chạy sau nên trạng thái
  cache có thể thuận lợi hơn ở lượt thứ hai. Không xem đây là A/B test cân bằng
  thứ tự hoàn toàn.
- Baseline v4 là trung vị ba lượt sạch ở SHA lịch sử `fcf1992`, không phải
  cùng binary. So sánh thể hiện chênh lệch hiệu năng giữa các mốc, không cô lập
  tác động của riêng Calendar projection hay index.
- `image_tag` trong cả hai summary là `not-provided`; immutable image IDs và
  CPU/RAM/SQL waits đồng bộ chưa được lưu. Do đó chưa xác định định lượng mức
  đóng góp của từng thay đổi hoặc nút thắt tài nguyên.
- Raw và summary report được tạo tại máy chạy trong
  `docs/testing/evidence/dynamic-authorization/`. Cần commit bốn file evidence
  cùng tài liệu để bảo đảm repository chứa đầy đủ bằng chứng:
  - `workforce-100vu-page50-20261130-135747-raw.json`
  - `workforce-100vu-page50-20261130-135747-summary.json`
  - `workforce-50vu-page50-20261130-140726-raw.json`
  - `workforce-50vu-page50-20261130-140726-summary.json`

**Kết luận:** Sau khi chuẩn hóa fixture và cập nhật Calendar read path, cả hai
mức tải đều không có HTTP errors và vượt baseline v4 về throughput/latency.
Kết quả là bằng chứng tốt cho cải thiện ở môi trường local này; cần lặp lại
theo thứ tự tải đảo chiều hoặc xen kẽ và lưu image/resource metadata nếu cần

#### Kiểm thử sau thay đổi Calendar

Trên branch `feature/workforce-benchmark-git-sha`, tại HEAD
`c4ed2d5f3a4201ae4bd5febf4192dcb7fc344b5f`, người chạy xác nhận:

| Suite | Passed | Failed | Skipped | Kết quả |
|---|---:|---:|---:|---|
| LeaveService.slnx (.NET 10.0.13) | 140 | 0 | 0 | Thành công |

Build solution thành công; test hoàn tất trong 17,9 giây. Đây là kết quả do người
chạy cung cấp từ terminal trên HEAD nêu trên, không phải CI run.

kết luận chặt hơn về độ ổn định và nguyên nhân cải thiện.

## 5. Kết quả Approval

Bốn lần chạy được giữ riêng để thể hiện độ biến động giữa lần đầu và lần repeat. Mỗi lần có seed dữ liệu trước khi chạy.

| Lần chạy | VU | Planned / completed | P50 | P95 | Error rate | Leave → HR calls | HR avg | HR p95 | Thời gian scenario xấp xỉ |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| Lần đầu | 50 | 500 / 500 | 27,62 ms | 833,40 ms | 0% | 500 | 12,66 ms | 62,76 ms | 1,6 giây |
| Lần đầu | 100 | 1.000 / 1.000 | 57,33 ms | 167,79 ms | 0% | 1.000 | 8,53 ms | 20,58 ms | 1,4 giây |
| Repeat | 50 | 500 / 500 | 20,65 ms | 89,97 ms | 0% | 500 | 4,31 ms | 9,82 ms | 0,9 giây |
| Repeat | 100 | 1.000 / 1.000 | 58,51 ms | 138,63 ms | 0% | 1.000 | 14,95 ms | 49,38 ms | 1,4 giây |

### 5.1. Nhận xét Approval

- Cả bốn lần chạy đều hoàn thành đủ số approval dự kiến, không có approval error.
- Số HR calls bằng đúng số approval attempts trong cả bốn lần: 1 HR lookup cho mỗi approval trong workload Team.
- So sánh hai lần repeat: khi tăng từ 50 lên 100 VU, p50 tăng khoảng 183%, p95 tăng khoảng 54%; HR lookup p95 tăng từ 9,82 ms lên 49,38 ms.
- Lần đầu 50 VU có p95 833,40 ms, trong khi lần repeat là 89,97 ms. Chênh lệch lớn cho thấy kết quả Approval có biến động giữa các lần đo. Không lấy riêng lần đầu hoặc repeat để khẳng định hiệu năng ổn định, và không lấy trung bình hai lần này làm p95 đại diện.
- Cần ít nhất 3–5 lần lặp độc lập cho mỗi mức VU, mỗi lần seed lại cùng dữ liệu, nếu cần một kết luận thống kê vững hơn.

**Không so sánh trực tiếp RPS Workforce và Approval.** Workforce là sustained load 5 phút; Approval là burst concurrency với số iteration cố định và kết thúc sau khoảng 1–2 giây.

## 6. Quan sát CPU/RAM Docker

File Docker Stats được thu thập từ 11:44:24 đến 11:51:21 ngày 12/11/2026, gồm 60 mẫu cho mỗi container. Khoảng cách giữa các mẫu theo thời gian xấp xỉ 7 giây.

| Container | CPU trung bình của các mẫu | CPU cao nhất trong mẫu | RAM thấp nhất–cao nhất |
|---|---:|---:|---:|
| HR Service | 0,33% | 2,73% | 390,7–426,1 MiB |
| Leave Service | 0,44% | 3,01% | 1,097–1,122 GiB |
| SQL Server | 1,44% | 4,93% | 1,196–1,211 GiB |
| Redis | 0,88% | 2,73% | 5,9–8,4 MiB |

Đây là trung bình và cực đại của các **mẫu Docker Stats trong cả cửa sổ thu thập**, không phải phép đo peak CPU chính xác trong thời điểm xử lý approval. Scenario Approval chỉ kéo dài khoảng 1–2 giây, ngắn hơn khoảng lấy mẫu. Vì vậy không dùng bảng này để kết luận service không bị spike CPU trong workload hoặc xác định bottleneck.

## 7. Kết luận và việc còn lại — snapshot lịch sử 12/11/2026

> Phần này tổng hợp evidence có tại thời điểm 12/11/2026, trước các benchmark Approval bổ sung ngày 20–26/11. Các nhận xét cũ về Approval chỉ có burst/per-vu-iterations và thiếu raw JSON không còn mô tả trạng thái mới nhất. Kết quả arrival-rate mới nhất, bốn lượt hợp lệ/loại, raw evidence và commit đo được ghi riêng tại [Mục 15](#15-approval-constant-arrival-rate--kết-quả-xác-nhận-cuối-cùng-26112026).

### Kết luận có thể rút ra

1. Dynamic RBAC và luồng approval Team hoạt động đúng trong các workload đã chạy: mọi request/approval được báo cáo đều thành công, error rate 0%.
2. Approval thực hiện một HR lookup cho mỗi quyết định Team trong test.
3. Workforce cho thấy dấu hiệu giảm khả năng mở rộng từ 50 lên 100 VU: throughput tăng ít trong khi p95 gần gấp đôi.
4. Approval repeat có p95 thấp hơn Workforce rất nhiều, nhưng nó là workload burst rất ngắn; không đại diện cho tải liên tục.
5. Số liệu hiện tại chưa đủ để xác định bottleneck hoặc kết luận năng lực production.

### Việc còn thiếu đối với baseline lịch sử 12/11

- Các raw JSON, SHA và image IDs của **các lượt lịch sử ở Mục 1–14** có thể thiếu hoặc không gắn với cùng revision; các hạn chế đó vẫn áp dụng cho đúng những lượt cũ, không áp dụng cho cặp arrival-rate ngày 26/11 tại Mục 15.
- Cặp arrival-rate ngày 26/11 đã có raw/summary JSON, commit đo `d34ca9100f1db34261b7792dcc2058855bcd29aa` và immutable image IDs. Bảng đủ bốn lượt, trong đó lượt 11:18:07 bị loại vì 27 dropped iterations, nằm tại Mục 15.2.
- Chưa thu thập metrics CPU, memory, SQL waits/query duration và response size đồng bộ với khoảng chạy workload. Vì vậy chưa kết luận bottleneck hoặc production capacity.
- Lặp lại 3–5 lần chỉ cần thiết nếu muốn có phân tích biến động/thống kê ổn định; không phải điều kiện để xác nhận hai lượt benchmark đã có evidence.

## 8. Bằng chứng và nguồn số liệu

Summary metrics trong tài liệu được chép từ output k6 do người chạy cung cấp trong phiên kiểm thử ngày 12/11/2026. File Docker Stats được dùng cho mục 6. Các JSON k6 được cấu hình xuất qua `REPORT_JSON` vào thư mục host `docs/testing/evidence/dynamic-authorization/`; cần kiểm tra và đưa các file đó vào Git riêng nếu muốn repository chứa raw evidence.

Không lưu access token, mật khẩu SQL Server hoặc file `.env` vào tài liệu/bằng chứng.


## 9. Bổ sung báo cáo phân trang — 13/11/2026

### 9.1. Các file JSON mới được push

Commit `b26081799fa3860df923cf2ba53647ba79658a4c` bổ sung 9 file k6 JSON cho 3 nhóm, mỗi nhóm 3 lần chạy ở 100 VU. Các số liệu dưới đây là trung bình số học giữa 3 lần chạy; p50/p95 là trung bình percentile từng lần, không phải percentile tính trên dữ liệu gộp.

| Nhóm được đặt tên trong file | RPS trung bình | P50 trung bình | P95 trung bình | HTTP error rate |
|---|---:|---:|---:|---:|
| `nopage` | 58,35 | 1.265,56 ms | 4.363,29 ms | 0% |
| `paged` | 62,41 | 1.250,21 ms | 3.903,13 ms | 0% |
| `paged-new-query` | 150,66 | 285,03 ms | 1.851,75 ms | 0% |

Nhóm `paged-new-query` có throughput cao hơn khoảng 141,4% và p95 thấp hơn khoảng 52,6% so với nhóm `paged`. Đây là tín hiệu hiệu năng tích cực cần giữ lại để đối chiếu.

**Không xem các nhóm trên là benchmark nghiệm thu cho HEAD hiện tại.** Các JSON được push chưa chứa Git SHA, PAGE_SIZE và image ID của lần chạy. Ngoài ra, nhóm `nopage` ghi nhận các request không phân trang vẫn thành công (HTTP error rate 0%), trong khi controller ở source hiện tại yêu cầu page/pageSize và phải trả HTTP 400 nếu thiếu. Điều này cho thấy lần chạy `nopage` không dùng đúng API contract đang có trên branch hiện tại, hoặc container chưa được rebuild từ source tương ứng. Không dùng nhóm này làm baseline so sánh chính thức.

Nhóm `paged` và `paged-new-query` cũng chưa thể gán chắc chắn cho cùng một source revision/cùng page size. Vì vậy, chênh lệch 141,4% không chứng minh riêng thay đổi LINQ/query là nguyên nhân; cần chạy lại từ cùng HEAD và cùng image đã build.

### 9.2. Dữ liệu truyền tải

Ước tính từ `data_received / workforce_requests` trong raw JSON:

| Nhóm | Dữ liệu nhận trung bình / workload request |
|---|---:|
| `nopage` | khoảng 892 KB |
| `paged` | khoảng 277 KB |
| `paged-new-query` | khoảng 278 KB |

Hai nhóm phân trang có payload trung bình gần như tương đương. Điều này gợi ý phần tăng throughput của `paged-new-query` không đến chủ yếu từ việc giảm thêm kích thước response. Tuy nhiên, `data_received` trong raw k6 có cả request setup/warm-up, nên đây chỉ là ước tính trên toàn workload, không phải kích thước response riêng của endpoint.

### 9.3. Điều chỉnh để lần đo kế tiếp có thể tái lập

Script `scripts/load-test/workforce.js` đã được cập nhật:

- PAGE_SIZE luôn hợp lệ, mặc định 50 và chỉ nhận số nguyên từ 1 đến 100.
- Employees, Leave Requests và Pending Approval đều gửi `page/pageSize`.
- Setup kiểm tra các list API (bao gồm Manager Team) phải trả HTTP 400 khi bỏ page/pageSize, rồi mới warm-up bằng request phân trang hợp lệ.
- Raw JSON có `benchmark_metadata`: Git SHA, image tag/ID do người chạy truyền vào, page size, VU, duration, năm dữ liệu và timestamp UTC.

Lần benchmark tiếp theo cần build/recreate hai service từ cùng Git SHA trước khi chạy. So sánh page size 10/50/100 bằng cùng VU, duration và dữ liệu seed; không dùng lần đo không phân trang của binary cũ làm benchmark hiệu năng. Lệnh chạy có trong `dynamic-authorization-validation.md`.


## 10. Workforce paged-v2 — ba lần chạy mới ngày 16/11/2026

### 10.1. Cấu hình và giới hạn dữ liệu

Sáu JSON mới được lưu trong docs/testing/evidence/dynamic-authorization/:
- workforce-50vu-paged-v2-run1.json
- workforce-50vu-paged-v2-run2.json
- workforce-50vu-paged-v2-run3.json
- workforce-100vu-paged-v2-run1.json
- workforce-100vu-paged-v2-run2.json
- workforce-100vu-paged-v2-run3.json

Metadata ghi nhận:
- workload: employee-and-leave-reads
- duration: 5m
- page_size: 50
- year: 2026
- 50 hoặc 100 VU
- các lần chạy kéo dài khoảng 300,3–300,4 giây
- git_sha = not-provided và image_tag = not-provided ở cả sáu file.

Workforce script hiện chia đều request qua bốn route: HR employee list; Leave request list; Leave calendar trong khoảng 01/01–31/01; Leave pending approval inbox. List API bắt buộc page/pageSize, script setup xác minh thiếu pagination trả 400 rồi warm-up với page size hợp lệ. Custom RPS được tính từ số workload requests chia cho duration cấu hình 300 giây; login, contract checks và warm-up không tính vào custom workload counter.

### 10.2. Kết quả từng lần

| VU | Lượt | Requests | RPS (requests / 300 giây cấu hình) | P50 (ms) | P95 (ms) | HTTP error rate |
|---:|---:|---:|---:|---:|---:|---:|
| 50 | 1 | 136.413 | 454,71 | 9,34 | 16,99 | 0% |
| 50 | 2 | 136.054 | 453,51 | 9,41 | 18,34 | 0% |
| 50 | 3 | 136.199 | 454,00 | 9,34 | 18,22 | 0% |
| 100 | 1 | 226.551 | 755,17 | 24,76 | 77,17 | 0% |
| 100 | 2 | 226.203 | 754,01 | 24,81 | 77,45 | 0% |
| 100 | 3 | 234.976 | 783,25 | 21,42 | 65,23 | 0% |

### 10.3. Trung bình số học giữa ba lần chạy

| Chỉ số | 50 VU | 100 VU |
|---|---:|---:|
| Requests trung bình | 136.222 | 229.243 |
| RPS trung bình (requests / 300 giây cấu hình) | 454,07 | 764,14 |
| P50 trung bình của từng lượt | 9,37 ms | 23,66 ms |
| P95 trung bình của từng lượt | 17,85 ms | 73,28 ms |
| HTTP errors | 0 | 0 |
| Error rate | 0% | 0% |
| HR direct requests trung bình | 34.056 | 57.304 |
| Leave → HR calls trung bình | 34.054 | 57.307 |

Các giá trị P50/P95 trong bảng trung bình là trung bình số học của ba percentile từng lượt; **không phải percentile tính trên dữ liệu gộp**.

### 10.4. Diễn giải

- Khi tăng VU từ 50 lên 100, RPS trung bình tăng khoảng 68,3%, nhưng P95 trung bình tăng khoảng 4,1 lần.
- Cả sáu lần chạy đều hoàn tất đủ workload xấp xỉ 5 phút và ghi nhận 0 HTTP errors.
- Số HR calls nội bộ của Leave Service tăng tương ứng với lượng request inbox/route cần Team lookup. Những con số này phản ánh mix endpoint của script, không phải số lookup trên mọi Leave request.
- Đây là kết quả tốt hơn rõ rệt so với workload không phân trang lịch sử. Tuy nhiên, không thể kết luận riêng thay đổi query là nguyên nhân duy nhất vì chưa có Git SHA/image ID gắn với các lần chạy.
- P95 tăng mạnh ở 100 VU là dấu hiệu contention/áp lực concurrency. Không đủ bằng chứng để quy nguyên nhân cho SQL Server, HR Service, Leave Service, network hoặc connection pool.
- Không suy ra production capacity từ benchmark một máy local.

### 10.5. Hành động để tạo baseline tái lập

Sáu lượt paged-v2 ngày 16/11 là evidence lịch sử: raw JSON vẫn giữ nguyên số liệu,
nhưng `git_sha` và `image_tag` đều `not-provided`; không thể gắn ngược các lượt
đo đó với một source revision chắc chắn.

Quy trình cho lượt chạy mới:
1. Checkout một commit đã commit đầy đủ; runner từ chối source có thay đổi chưa commit.
2. Chạy `scripts/load-test/run-workforce-benchmark.ps1` cho 50 và 100 VU, cùng PAGE_SIZE=50, YEAR, seed và duration.
3. Runner build/recreate HR + Leave từ source HEAD, truyền Git SHA đầy đủ vào k6, lưu raw + summary JSON và kiểm tra metadata trong cả hai file.
4. So sánh các lượt chỉ khi seed version, số nhân viên/đơn, page size, duration và trạng thái cache giống nhau.
5. Thu thập Docker CPU/memory và SQL waits/query durations đồng bộ nếu mục tiêu là phân tích bottleneck; đây là phần profiling riêng, không phải điều kiện gắn SHA.

Lệnh PowerShell và tiêu chí kiểm tra report nằm trong
[validation guide](dynamic-authorization-validation.md#102-gắn-git-sha-cho-lần-chạy-tiếp-theo).
Benchmark catalog Redis ON/OFF trong `docs/performance/redis-performance.md` là
workload riêng, không trộn với số liệu Workforce paged-v2.

## 11. Benchmark v4 — SHA fcf1992

### 11.1. Thông tin lần đo

| Mục | Giá trị |
|---|---|
| Git SHA | `fcf1992` (đầu nhánh `feature/dynamic-authorization-v1` tại thời điểm chạy) |
| Image Leave Service | `sha256:fbb2ed6121920bbabc9923fdd3396c300331ebab098b91403c4c2a35dcb30911` |
| Build | `hr-service` và `leave-service` build lại bằng `--build --force-recreate` trước đợt đo |
| Load generator | `grafana/k6:latest` |
| Dữ liệu | 1.000 nhân viên benchmark, 5.000 đơn, 25 Manager (`LOADTEST_MANAGER_COUNT=25`) |
| Phân trang | `PAGE_SIZE=50` cho workforce; approval dùng endpoint decision |
| Môi trường | Docker Desktop (WSL2), giới hạn RAM 7,62 GiB, không giới hạn CPU trong compose |

Các file JSON có trường `git_sha` và `image_tag` do k6 ghi vào `benchmark_metadata`.

### 11.2. Workforce (đọc danh sách), trung vị ba lần sạch

| Cấu hình | RPS | p50 (ms) | p95 (ms) | Lỗi HTTP |
|---|---|---|---|---|
| 50 VU | 446,4 | 10,4 | 23,1 | 0 |
| 100 VU | 745,4 | 25,7 | 83,4 | 0 |

Chi tiết từng lần:

| Cấu hình | Lần | RPS | p50 (ms) | p95 (ms) |
|---|---|---|---|---|
| 50 VU | 1 | 442,3 | 10,6 | 26,9 |
| 50 VU | 2 | 446,4 | 10,4 | 23,1 |
| 50 VU | 3 | 447,6 | 10,3 | 22,4 |
| 100 VU | 1 | 720,1 | 28,5 | 97,2 |
| 100 VU | 2 | 745,4 | 25,7 | 83,0 |
| 100 VU | 3 | 745,9 | 25,4 | 83,4 |

### 11.3. Approval (duyệt đơn), 25 Manager

| Cấu hình | Lần | Hoàn tất | p50 (ms) | p95 (ms) | Lỗi |
|---|---|---|---|---|---|
| 50 VU | 1 (lặp lại) | 500/500 | 30,9 | 66,8 | 0 |
| 50 VU | 2 | 500/500 | 42,0 | 83,4 | 0 |
| 50 VU | 3 | 500/500 | 28,0 | 58,6 | 0 |
| 100 VU | 1 | 1000/1000 | 66,4 | 118,1 | 0 |
| 100 VU | 2 | 1000/1000 | 69,7 | 128,2 | 0 |
| 100 VU | 3 | 1000/1000 | 73,4 | 116,0 | 0 |

Trung vị approval 50 VU: p50 **30,9 ms**, p95 **66,8 ms** (ba lượt hợp lệ là 1 lặp lại, 2, 3).

### 11.4. Lượt bị loại và lý do

| Tệp | Lý do loại | Ghi chú |
|---|---|---|
| `workforce-50vu-v4-run2` và `run3` (ban đầu) | Chạy song song với lượt k6 khác | Đổi tên thành `…INVALID-concurrent.json`; p95 ~76 ms, không phản ánh hệ thống |
| `approval-50vu-v4-run1` | Máy đang chạy thêm phần mềm khác | Đổi tên thành `…-run1-repeat.json` sau khi chạy lại; giá trị lượt bị loại: p50 49,5 ms, p95 896,9 ms |
| `approval-100vu-v4-run2` (lần đầu) | Thiếu đơn Pending (chưa seed lại) | Setup dừng sớm, file ghi toàn số 0; đã chạy lại sau seed |

### 11.5. Số lần gọi HR

- **Đọc danh sách (workforce)**: khoảng 0,33 lời gọi HR mỗi request Leave (phù hợp với Team scope).
- **Duyệt đơn theo Team**: 2 lời gọi HR mỗi lần duyệt:
  1. `GetEmployeeAsync`: xác minh quản lý hiện tại (bảo vệ chống duyệt sai quản lý).
  2. `GetCurrentPolicyDaysAsync`: đọc chính sách hiện hành để cập nhật `PolicyDays` và số dư sau duyệt.

### 11.6. Hạn chế

- Chưa thu thập `docker stats` cho lượt v4 chính thức. Phân tích CPU ở mục trước (lượt 100 VU v2) cho thấy SQL Server là điểm bão hòa; cần đo lại nếu muốn kết luận cho v4.
- Lượt approval run1 (50 VU) có p95 bất thường trong lượt đầu và không lặp lại khi chạy lại; chưa xác định nguyên nhân chắc chắn (có thể là chi phí khởi động sau seed).
- Số liệu chỉ từ một máy, một cấu hình Docker Desktop; không suy rộng cho môi trường khác.

### 11.7. Cách tái lập

1. Checkout đúng SHA `fcf1992` (hoặc commit tương ứng).
2. Build lại `hr-service` và `leave-service` với `--build --force-recreate`.
3. Seed lại `seed-scale-data.sql` trước mỗi lượt approval.
4. Chạy `k6` với `GIT_SHA` và `IMAGE_TAG` như trong mục 11.1.
5. Không chạy đồng thời hai lượt k6.


## 12. Approval benchmark mới sau seed — 20/11/2026

### 12.1. Seed data đã xác minh

Người chạy xác nhận seed script hoàn tất trên stack cô lập `hrbench` bằng SQL Server 2022. Lệnh `sqlcmd` có `-b` và PowerShell kiểm tra `$LASTEXITCODE`; không phát sinh SQL error.

| Hạng mục | Kết quả |
|---|---:|
| SeededEmployees | 1.000 |
| SeededLeaveRequests | 5.000 |
| LeaveYear | 2026 |
| Pending | 1.250 |
| Approved | 1.250 |
| Rejected | 1.250 |
| Cancelled | 1.250 |
| Total requests | 5.000 |

Các trạng thái được kiểm tra trực tiếp bằng SELECT từ `Leave_DB.dbo.LeaveRequests` với `Reason LIKE 'LOADTEST:%'`. Bộ dữ liệu này được tạo cho workload load-test, không phải dữ liệu nhân viên nghiệp vụ.

### 12.2. Approval 100 VU — một lần chạy ngày 20/11

Cấu hình scenario: `VUS=100`, `ITERATIONS_PER_VU=10`, `DURATION=5m` (maxDuration), `LOADTEST_MANAGER_COUNT=25`. Script dùng `per-vu-iterations`; mỗi VU thực hiện 10 quyết định approve trên request ID riêng sau bước login và đọc pending inbox trong setup.

| Chỉ số | Kết quả |
|---|---:|
| Planned approvals | 1.000 |
| Approval attempts | 1.000 |
| Completed approvals | 1.000 |
| Approval errors | 0 |
| Error rate | 0% |
| P50 | 61,6436 ms |
| P95 | 193,4192 ms |
| Leave → HR calls | 2.000 |
| Leave → HR total time | 14.987,0 ms |
| Leave → HR average | 7,4935 ms |
| Leave → HR P95 | 17,03 ms |
| Scenario elapsed theo output k6 | khoảng 1,4 giây |
| Tổng thời gian lệnh k6 theo terminal | khoảng 3,7 giây |

### 12.3. Diễn giải và giới hạn

- Tất cả 1.000 quyết định hoàn tất, không có approval error và error rate bằng 0 trong lượt chạy này.
- P95 193,42 ms cao hơn mức trung bình P95 khoảng 98,98 ms của ba lượt 100 VU v3 trước đó. Đây là so sánh tham khảo: workload/setup/revision có thể khác nhau và lần chạy mới chỉ có một mẫu. Cần lặp lại cùng điều kiện trước khi kết luận hiệu năng thay đổi.
- Summary cho thấy 2.000 Leave → HR calls trên 1.000 approval. Dùng số liệu thực đo này; không suy diễn số call trên mỗi request ở workload khác.
- `DURATION=5m` chỉ là giới hạn `maxDuration`; scenario hoàn tất trong khoảng 1,4 giây. Đây là burst concurrency, không phải soak test hay sustained 5-minute test.
- Summary không cung cấp raw request throughput hoặc resource metrics đủ để tính/đánh giá CPU, RAM, SQL waits và connection pool.
- Git SHA và immutable image ID tại thời điểm chạy chưa được ghi lại. Không gắn kết quả vào merge commit `81b98704` nếu chưa xác nhận checkout thực tế.

### 12.4. Raw report

Lệnh k6 được cấu hình `REPORT_JSON=/reports/approval-100vu-after-seed.json`; thư mục `/reports` được mount tới `docs/testing/evidence/dynamic-authorization/`. Tuy nhiên, tại lần rà soát GitHub sau khi merge, file này chưa được tìm thấy trên `master`. Hãy kiểm tra tại máy chạy:

```powershell
Test-Path .\docs\testing\evidence\dynamic-authorization\approval-100vu-after-seed.json
git status --short
```

Nếu file có tồn tại, commit raw report cùng SHA được xác minh bằng `git rev-parse HEAD` và image IDs nếu còn lưu. Phần số liệu trong mục này hiện dựa trên terminal output người chạy cung cấp, không thay thế raw k6 JSON.

## 13. Approval sustained — constant-vus, 25/11/2026

Đây là kết quả workload Approval chạy liên tục bằng executor `constant-vus` trong 5 phút. Phần này bổ sung cho các kết quả lịch sử ở Mục 12; không thay thế hoặc ghi đè raw evidence của những lần chạy trước.

### 13.1. Môi trường và cách đo

| Thuộc tính | Giá trị |
|---|---|
| Compose project | `hrbench` |
| Compose files | `docker-compose.yml`, `docker-compose.loadtest.yml` |
| Load generator | `grafana/k6:latest`, Compose profile `loadtest` |
| HR / Leave | ASP.NET Core trên .NET 10 |
| Database / cache | SQL Server và Redis trong stack Docker Compose riêng |
| HR / Leave / SQL / Redis | `18081` / `18082` / `11433` / `16379` trên host |
| HR call metrics | Bật bằng `LoadTest__EnableHrCallMetrics=true` ở load-test Compose |
| Workload | `PATCH /api/v1/leave-requests/{id}/decision`, approve |
| Executor | `constant-vus`; 5 phút workload, 1 giây think time |
| Máy chạy | Windows PowerShell + Docker Desktop; không có Docker CPU/RAM stats đồng bộ được lưu cho lượt 150 VU |

RPS trong bảng là `completed approvals / 300 giây` theo cửa sổ workload cấu hình. Không chia cho tổng thời gian tiến trình k6, vì thời gian đó còn gồm setup và graceful stop.

### 13.2. Dữ liệu seed và xác minh

| Tham số | Baseline 50 VU | Lượt 150 VU |
|---|---:|---:|
| Employees | 4.000 | 5.000 |
| Requests / employee | 20 | 20 |
| Tổng leave requests | 80.000 | 100.000 |
| Pending percent | 50% | 50% |
| Pending requests | 40.000 | 50.000 |
| Managers | 25 | 25 |
| Pending / Manager | 1.600 | 2.000 |
| `MAX_APPROVALS_PER_VU` | 400 | 333 |
| Request ID capacity | 20.000 | 49.950 |

Seed script `scripts/load-test/seed-scale-data.sql` tạo ngày nghỉ vào business days, loại cuối tuần và các ngày lễ đã cấu hình HR; kiểm tra overlap và quota `Used + Pending` trước khi commit. Lượt 150 VU dùng `verify-approval-seed.sql` với `ManagerCount=25` và `ExpectedPendingPerManager=2000`; verifier xác nhận đủ Pending cho cả 25 Manager.

### 13.3. Kết quả

| Chỉ số | 50 VU / 5 phút | 150 VU / 5 phút |
|---|---:|---:|
| Approval attempts | 14.688 | 43.622 |
| Completed approvals | 14.688 | 43.622 |
| Throughput (completed / 300 giây) | 48,96/s | 145,41/s |
| P50 | 19,70 ms | 26,01 ms |
| P95 | 32,0955 ms | 46,40 ms |
| Approval errors | 0 | 0 |
| Error rate | 0% | 0% |
| Leave → HR calls | Chưa lưu trong summary hợp lệ | 87.244 |
| Leave → HR average | Chưa lưu trong summary hợp lệ | 3,5656 ms |
| Leave → HR P95 | Chưa lưu trong summary hợp lệ | 7,97 ms |

Ở lượt 150 VU, 87.244 HR calls tương ứng 2 lời gọi HR trên mỗi approval thành công trong workload này. Không suy rộng tỷ lệ này sang các endpoint hoặc workload khác.

### 13.4. Metadata và giới hạn evidence

- Baseline 50 VU: SHA của checkout thực tế và immutable image IDs không được lưu cùng summary. Kết quả 14.688 approvals là summary đã được người chạy xác nhận; raw k6 JSON tương ứng chưa được xác nhận có trong repository.
- Lượt 150 VU: `GIT_SHA=c4497f70b1e39b3954b576a2a8ff081f7f948336`; `HR_IMAGE_ID=not-provided`; `LEAVE_IMAGE_ID=not-provided`.
- PR #13 đang ở head `61f22ad0fb264241744f56e4fb1a2c969d3d3046` tại thời điểm rà soát. SHA của lượt 150 VU không trùng head PR; do đó không ghi nhận đây là benchmark chạy trên đúng head hiện tại của PR.
- `test_run_duration_ms` của lượt 150 VU là khoảng 373.376 ms (6 phút 13 giây), bao gồm setup và graceful stop; scenario workload vẫn là 5 phút và output ghi nhận 43.622 complete, 0 interrupted iterations.
- Không có raw k6 export, Docker CPU/RAM stats hoặc immutable HR/Leave image IDs mới được xác minh trong branch. Hai file `*-summary.json` trong thư mục evidence là bản tóm tắt số liệu do người chạy cung cấp, **không phải raw k6 export**.
- File cũ `approval-constant-vus-50-5m-rerun.json` vẫn giữ nguyên và ghi nhận một lượt riêng với 14.659 completions; không dùng file đó làm raw data cho baseline 14.688 completions trong bảng trên.
- Hai lượt dùng quy mô seed khác nhau và thiếu source SHA của baseline 50 VU; chỉ nên xem đây là hai mốc quan sát ở hai mức concurrency, không phải phép so sánh A/B hoàn toàn đồng nhất.
- Đây là benchmark local, không phải cam kết production throughput. Không có benchmark trên 150 VU hoặc soak test bổ sung theo phạm vi đã chốt.

Summary evidence:
- `evidence/dynamic-authorization/approval-constant-vus-50-5m-valid-seed-summary.json`
- `evidence/dynamic-authorization/approval-constant-vus-150-5m-summary.json`


## 14. Phân loại bổ sung raw Approval JSON — 26/11/2026

Commit `14cea970e5b42de555b19c11747cabe106d80ea8` bổ sung ba raw k6 JSON và thay đổi `approval-sustained.js` bằng cách đặt `setupTimeout: '5m'`. Các raw JSON được kiểm tra độc lập với hai summary operator-provided ở Mục 13; không thay thế hoặc gộp số liệu giữa các lượt chạy.

### 14.1. Raw 50 VU có workload Approval

File `approval-constant-vus-50-5m.json` ghi nhận:
- `vus_max=50`, thời gian process khoảng 319,6 giây.
- 14.411 attempts, 14.411 approvals thành công, 0 approval errors.
- Throughput chuẩn hóa theo 300 giây cấu hình: 48,04 approvals/s.
- P50/P95 của custom `approval_request_duration_ms`: 24,01 / 48,79 ms.
- Leave → HR calls: 28.822.

Đây là một lượt chạy riêng, không phải raw evidence cho summary 14.688 completions ở Mục 13. Không trộn hai lượt để tính percentile hoặc throughput đại diện.

### 14.2. Raw 150 VU có 74 approval errors

File `approval-constant-vus-150-5m-valid-seed.json` ghi nhận:
- `vus_max=150`, process khoảng 371,2 giây.
- 42,313 attempts, 42,239 approvals thành công và 74 approval errors.
- Error ratio theo custom counter: 0.1749%; ngưỡng `approval_http_errors: count==0` không đạt.
- Throughput success chuẩn hóa theo 300 giây cấu hình: 140.80 approvals/s.
- P50/P95 của custom `approval_request_duration_ms`: 23,82 / 52,16 ms.
- Leave → HR calls: 84.560.

Đây là một lượt chạy có seed capacity nhưng **không phải lượt 150 VU zero-error**. Không thay thế summary 43.622 completions/0 errors ở Mục 13; phải giữ hai lượt tách biệt và không sử dụng raw JSON này để tuyên bố error rate của lượt summary. File không chứa Git SHA/image ID nên chưa gắn được với binary cụ thể.

### 14.3. JSON có tên 50 VU nhưng không có Approval workload

File `approval-constant-vus-50-5m-valid-seed.json` không phải kết quả benchmark 50 VU × 5 phút:
- `vus_max=150`, process khoảng 60 giây.
- Không có `approval_requests`, `approval_successes` hoặc `approval_http_errors`.
- Có 473 HTTP requests nhưng không có approval check ở root group.

Vì vậy không dùng file này để tính throughput/latency Approval. Tên file không khớp với nội dung; cần đổi tên hoặc bổ sung chú thích trước khi xem là evidence đã phân loại.

### 14.4. Cách sử dụng evidence

- Summary 50 VU (14.688/0 errors) và summary 150 VU (43.622/0 errors) ở Mục 13 vẫn là các kết quả operator-provided riêng biệt.
- Raw 50 VU (14.411/0 errors) và raw 150 VU (42.239/74 errors) là các lượt riêng, được giữ độc lập.
- Không suy ra một benchmark “150 VU zero-error” từ raw JSON mới; zero-error chỉ áp dụng cho lượt được ghi trong summary ở Mục 13.
- Cần giữ nguyên mọi raw export và mô tả rõ lượt nào là pass, lượt nào là fail/không có workload. Không xóa hoặc gộp các JSON khác lượt chạy.


## 15. Approval constant-arrival-rate — kết quả xác nhận cuối cùng, 26/11/2026

Hai lượt chạy dùng cùng Git revision, HR/Leave image IDs, seed và workload; chỉ khác VU pool.

### 15.1. Metadata

| Thuộc tính | Giá trị |
|---|---|
| Git SHA | `d34ca9100f1db34261b7792dcc2058855bcd29aa` |
| HR image | `sha256:8eccc09571553866449c312854526453e167ee01f1009491318b22dda8de4d04` |
| Leave image | `sha256:fbb2ed6121920bbabc9923fdd3396c300331ebab098b91403c4c2a35dcb30911` |
| Executor | `constant-arrival-rate` |
| Target rate / duration | 50 iteration/s × 300 giây |
| Planned approvals | 15.000 |
| Seed | 5.000 nhân viên, 100.000 đơn, 50% Pending |
| Pending sau seed | 50.000 tổng cộng; 2.000 mỗi Manager |
| Pending cần | 600 mỗi Manager |

Đây là **seed dành riêng cho Approval arrival-rate** theo `approval-benchmark.config.json`: 5.000 nhân viên × 20 đơn = 100.000 đơn, 50% Pending = 50.000 Pending. Không nhầm với seed Workforce/legacy có 1.000 nhân viên × 5 đơn = 5.000 đơn; hai cấu hình phục vụ workload khác nhau.
### 15.2. Bảng đầy đủ các lượt constant-arrival-rate ngày 26/11

Bảng dưới đây liệt kê toàn bộ bốn lượt Approval arrival-rate có raw JSON và summary JSON tương ứng trong evidence. **Commit đo** lấy từ trường `git_sha` trong summary của chính lượt chạy, không lấy commit tài liệu hoặc HEAD hiện tại của nhánh.

| Thời điểm | Pool | Attempts / thành công | Rate theo 300s | Raw k6 rate | p95 | Dropped | Out-of-plan | HTTP errors | Commit đo (Git SHA) | Phân loại |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---|
| 11:18:07 | 50/50 | 14.974 / 14.974 | 49,9133/s | 46,3519/s | 19,729 ms | **27** | —* | 0 | `8d7bb4772fe279ab60e1c49fcf2749e3a5526cd0` | **Loại khỏi kết quả đạt chuẩn**: dropped khác 0, threshold `count==0` không đạt; thiếu 26 approvals so với 15.000 dự kiến. |
| 11:33:47 | 100/100 | 15.000 / 15.000 | 50/s | 46,4469/s | 15,839 ms | 0 | 1 | 0 | `031dc613fb5fec6a4719c3b79f6ed8d23274010e` | Đạt workload riêng lẻ; iteration ngoài kế hoạch bị guard bỏ qua trước HTTP. Không ghép A/B với lượt 50 VU 11:18 vì khác Git SHA. |
| 13:15:04 | 50/50 | 15.000 / 15.000 | 50/s | 46,4328/s | 16,213 ms | 0 | 0 | 0 | `d34ca9100f1db34261b7792dcc2058855bcd29aa` | **Hợp lệ — cặp so sánh cuối**. |
| 13:22:21 | 100/100 | 15.000 / 15.000 | 50/s | 46,5210/s | 20,496 ms | 0 | 1 | 0 | `d34ca9100f1db34261b7792dcc2058855bcd29aa` | **Hợp lệ — cặp so sánh cuối**; iteration ngoài kế hoạch bị guard bỏ trước HTTP. |

`Rate theo 300s` là số approval HTTP attempts chia cho cửa sổ workload 300 giây. `Raw k6 rate` là `approval_requests.rate` chia theo toàn bộ `testRunDurationMs`, gồm setup/teardown.

* Raw và summary của lượt 11:18:07 không có metric `approval_out_of_plan_iterations`/trường `out_of_plan_iterations`; ký hiệu — nghĩa là không được xuất trong evidence, không suy diễn thành 0.

Lượt **11:18:07** bị loại không phải vì HTTP error (có 0 lỗi), mà vì không giữ được arrival schedule: raw JSON ghi `dropped_iterations.count=27`, threshold `dropped_iterations: count==0` không đạt, và chỉ có 14.974 approval HTTP attempts/thành công (thiếu 26 so với 15.000). Raw/summary không xuất metric out-of-plan cho lượt này, nên không gán giá trị 0. Không được làm tròn hoặc ghi lượt này thành 15.000/15.000.

Lượt **11:33:47** không bị loại vì dropped iteration; raw JSON ghi 15.000 attempts, 15.000 thành công và 0 dropped. Git SHA `031dc613fb5fec6a4719c3b79f6ed8d23274010e` khác SHA của lượt 50 VU 11:18:07. Tôi đã đối chiếu `031dc61...` với `d34ca91...`: các blob của `approval-benchmark.config.json`, `seed-scale-data.sql`, `approval-benchmark-common.js`, `approval-arrival-rate.js` và `run-approval-benchmark.ps1` giống hệt; 5 commit nằm giữa chỉ thay đổi tài liệu/evidence, không thay đổi code benchmark hoặc code Approval liên quan. Vì vậy khác revision không đồng nghĩa khác logic benchmark ở hai lượt này; tuy nhiên để có cặp A/B cùng đúng một SHA, chỉ chọn hai lượt cuối 13:15:04 và 13:22:21.

Raw/summary filenames theo cùng timestamp:

- 11:18:07 — [raw JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-50-vu-pool-20261126-111807-raw.json) · [summary JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-50-vu-pool-20261126-111807-summary.json)
- 11:33:47 — [raw JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-100-vu-pool-20261126-113347-raw.json) · [summary JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-100-vu-pool-20261126-113347-summary.json)
- 13:15:04 — [raw JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-50-vu-pool-20261126-131504-raw.json) · [summary JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-50-vu-pool-20261126-131504-summary.json)
- 13:22:21 — [raw JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-100-vu-pool-20261126-132221-raw.json) · [summary JSON](evidence/dynamic-authorization/approval-arrival-rate-50rps-100-vu-pool-20261126-132221-summary.json)

### 15.3. Kết quả cặp benchmark cuối

| Chỉ số | Pool 50/50 | Pool 100/100 |
|---|---:|---:|
| Approval HTTP attempts | 15.000 | 15.000 |
| Completed approvals | 15.000 | 15.000 |
| Approval rate chuẩn hóa theo cửa sổ workload 300s (15.000 / 300) | 50/s | 50/s |
| Raw k6 `approval_requests.rate` (toàn `testRunDuration`) | 46,43/s | 46,52/s |
| Dropped iterations | 0 | 0 |
| Dropped rate | 0% | 0% |
| Approval errors | 0 | 0 |
| Error rate | 0% | 0% |
| p50 | 12,879 ms | 13,426 ms |
| p95 | 16,213 ms | 20,496 ms |
| Leave → HR calls | 30.000 | 30.000 |
| Leave → HR average | 2,220 ms | 2,394 ms |
| Leave → HR p95 | 3,31 ms | 3,91 ms |
| k6 iterations | 15.000 | 15.001 |
| Out-of-plan iterations | 0 | 1 |


`approval_requests.rate` trong raw JSON được k6 tính trên toàn bộ `testRunDurationMs`, gồm cả thời gian setup/teardown: pool 50 chạy 323,048 giây nên raw rate là 46,4328/s; pool 100 chạy 322,435 giây nên raw rate là 46,5210/s. Đây khác với rate chuẩn hóa theo cửa sổ workload 300 giây (15.000 / 300 = 50/s). Vì vậy 50/s là target/throughput chuẩn hóa theo scenario, không phải counter rate của toàn bộ tiến trình k6.

### 15.4. Diễn giải

- Cả hai pool đều đạt đủ 15.000 approvals trong 300 giây, giữ target 50 approvals/s, không có dropped iteration hoặc approval error.
- Pool 100/100 có thêm một lần gọi scenario với index 15000. Guard bỏ qua lần gọi đó trước HTTP call; không có approval thứ 15.001. Vì vậy k6 có 15.001 iterations nhưng chỉ gửi 15.000 approval HTTP requests.
- Pool 50/50 đã duy trì được target. Pool 100/100 không tăng throughput trong workload này và có p95 cao hơn; chưa có CPU/RAM/SQL waits thu đồng bộ để xác định nguyên nhân.
- Đây là benchmark local, không phải cam kết production throughput.

Raw/summary evidence:
- Pool 50/50: `approval-arrival-rate-50rps-50-vu-pool-20261126-131504`
- Pool 100/100: `approval-arrival-rate-50rps-100-vu-pool-20261126-132221`

Các file được lưu trong `docs/testing/evidence/dynamic-authorization/`.
