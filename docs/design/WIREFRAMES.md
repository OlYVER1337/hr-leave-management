
# Wireframe — Peopleflow HR Leave Management

> Đặc tả wireframe được rà soát theo source ngày 27/11/2026. Mô tả bên dưới phân biệt màn hình hiện có, permission/scope backend, endpoint được sử dụng và các chức năng chưa triển khai.

## 1. Phạm vi và cách đọc

Frontend hiện có các page:
- LoginPage
- DashboardPage
- LeaveRequestsPage
- RequestLeavePage
- ApprovalsPage
- CalendarPage
- EmployeesPage (HR administration)
- ManagerTeamPage (Manager read-only direct reports)
- DepartmentsPage
- PoliciesPage (tab Loại nghỉ & hạn mức, tab Ngày nghỉ lễ)
- ProfilePage

Frontend có hai chế độ:
- **Demo mode:** dữ liệu seed trong mockStore.ts, lưu ở localStorage của trình duyệt. Đăng nhập bằng tài khoản demo trong README; không ghi xuống SQL Server.
- **API mode:** gọi HR Service và Leave Service. Access token lưu trong sessionStorage; refresh token được backend đặt trong HttpOnly cookie.

Không được mô tả dữ liệu Demo như dữ liệu production. Những mục ghi **Đề xuất** là phần cần phát triển, không phải chức năng hiện có.

## 2. Vai trò và điều hướng

### 2.1. Vai trò

| Role trong token/code | Nhãn UI | Phạm vi |
|---|---|---|
| Employee | Nhân viên | Hồ sơ và yêu cầu nghỉ của bản thân |
| Manager | Quản lý | Yêu cầu bản thân và các yêu cầu thuộc phạm vi phê duyệt |
| HR | Nhân sự | Quản lý nhân sự/danh mục và xem đơn toàn tổ chức |

Backend là nguồn quyết định quyền cuối cùng. HR_DB cấp Role/Permission/Scope động và JWT chứa `authz_v=1` cùng `perm` JSON; API kiểm tra permission/scope ở server. Permission-driven React UI đã merge vào `master` qua PR #18: React đọc grant từ JWT để lọc menu, bảo vệ route và ẩn từng action. Legacy Role không quyết định quyền UI; nó chỉ còn phục vụ nhãn hiển thị/tương thích và một số chức năng dữ liệu nhân viên. Nếu người dùng được gán nhiều Role, permission/scope hiệu lực được hợp nhất trong JWT; thay đổi quyền phản ánh khi login/refresh. Ẩn link/action chỉ cải thiện UX, không thay thế authorization API. Scope backend thực thi là Self/Team/All; Department chưa được dùng làm bộ lọc dữ liệu.

### 2.2. Menu và điều kiện permission hiện tại trong AppShell

Bảng dưới đây mô tả permission cần thiết, không suy luận quyền từ Role. Một user có thể thấy nhiều mục nếu JWT chứa nhiều grant; user cùng Role cũng có thể thấy menu khác nhau khi được cấp permission khác nhau.

| Menu | Permission cần thiết |
|---|---|
| Tổng quan, Hồ sơ của tôi | Authenticated |
| Đơn nghỉ | `leaves.read:Self`, `Team` hoặc `All` |
| Tạo đơn nghỉ | `leaves.create:Self` |
| Hộp thư phê duyệt | `leaves.decide:Team/All` và `leaves.read:Team/All` với scope tương thích |
| Lịch nghỉ | `leaves.read:Self`, `Team` hoặc `All` |
| Nhân viên phụ trách | `employees.read:Team` |
| Nhân viên | `employees.read:All` |
| Phòng ban | Ít nhất một trong `departments.create/update/delete:All` |
| Chính sách nghỉ phép | Ít nhất một trong các quyền ghi `leave-policies`, `holidays` hoặc `leave-types` với scope `All` |
| Tất cả đơn nghỉ | `leaves.read:All` |

Profile và Help nằm cuối sidebar. Header có ngày hiện tại, nhãn Demo (nếu bật), notification icon và profile menu.

### 2.3. Route guard đang triển khai

| Route | Điều kiện truy cập |
|---|---|
| `/login` | Public |
| `/` | Authenticated |
| `/leaves` | `leaves.read` với `Self`, `Team` hoặc `All` |
| `/all-leaves` | `leaves.read:All` |
| `/request` | `leaves.create:Self` |
| `/approvals` | `leaves.decide` và `leaves.read` với scope tương thích (`Team` hoặc `All`) |
| `/my-team` | `employees.read:Team` |
| `/calendar` | `leaves.read` với `Self`, `Team` hoặc `All` |
| `/employees` | `employees.read:All` |
| `/departments` | Ít nhất một quyền `departments.create/update/delete:All` |
| `/policies` | Ít nhất một quyền ghi chính sách/ngày lễ/loại nghỉ, scope `All` |
| `/profile` | Authenticated |

Nếu chưa đăng nhập, ứng dụng chuyển về Login. Nếu đã đăng nhập nhưng thiếu permission/scope, route guard chuyển về Dashboard. API vẫn kiểm tra quyền độc lập ở server.

CTA tạo đơn được hiển thị nhất quán theo `leaves.create:Self`, không dựa vào Role. Baseline HR hiện có grant này nên HR cũng có thể tạo đơn cho bản thân; Backend vẫn xác định người duyệt và từ chối thao tác không hợp lệ.

## 3. Global application shell

Bố cục desktop:

    ┌──────────────────────┬──────────────────────────────────────────────────────────────┐
    │ PEOPLEFLOW           │ Không gian làm việc  >  Quản trị nhân sự       Ngày · User    │
    │                      ├──────────────────────────────────────────────────────────────┤
    │ Không gian nhân sự   │                                                              │
    │                      │  PAGE CONTENT                                                │
    │ LÀM VIỆC             │                                                              │
    │  Tổng quan           │  Page title                                                  │
    │  Đơn nghỉ của tôi    │  Description                           [Secondary] [Primary]│
    │  Tạo đơn nghỉ        │                                                              │
    │  Hộp thư phê duyệt   │  ┌────────────────────────────────────────────────────────┐  │
    │  Lịch nghỉ của nhóm  │  │ Panels / tables / forms / cards                         │  │
    │                      │  │                                                        │  │
    │ QUẢN TRỊ             │  └────────────────────────────────────────────────────────┘  │
    │  Nhân viên           │                                                              │
    │  Phòng ban           │                                                              │
    │  Chính sách nghỉ     │                                                              │
    │  Tất cả đơn nghỉ     │                                                              │
    │                      │                                                              │
    │ Hồ sơ của tôi        │                                                              │
    │ Trợ giúp & tài liệu  │                                                              │
    │ ──────────────────── │                                                              │
    │ Avatar · User · Role │ Bộ công cụ nhân sự Peopleflow                                │
    └──────────────────────┴──────────────────────────────────────────────────────────────┘

Yêu cầu:
- Desktop sidebar fixed, có nút collapse.
- Mobile sidebar chuyển thành drawer, có hamburger và scrim để đóng.
- Menu hiện tại phải có active state.
- Page header gồm eyebrow, title, description và action.
- Footer nằm dưới content.
- Profile menu có Hồ sơ và Đăng xuất; HR có thêm lối tắt “Chính sách nghỉ phép” tới `/policies`.

## 4. Wireframe từng màn hình

### 4.1. Login — /login

**Mục tiêu:** xác thực người dùng và giải thích giá trị sản phẩm.

    ┌──────────────────────────────────────┬─────────────────────────────────────┐
    │ PEOPLEFLOW                           │          [Fingerprint icon]         │
    │                                      │                                     │
    │ NỀN TẢNG QUẢN TRỊ NHÂN SỰ            │ CHÀO MỪNG TRỞ LẠI                   │
    │                                      │ Đăng nhập vào hệ thống              │
    │ Con người là trên hết.               │ Sử dụng tài khoản công việc...      │
    │ Làm việc hiệu quả hơn.               │                                     │
    │                                      │ [Demo mode note - nếu bật]          │
    │ Benefit: gửi yêu cầu nhanh           │                                     │
    │ Benefit: phối hợp đội nhóm           │ Email công việc                     │
    │ Benefit: phân quyền                  │ [ mail  you@company.com             ]│
    │                                      │ Mật khẩu                            │
    │                                      │ [ lock ***************       eye   ]│
    │                                      │ [Error / restore error]             │
    │                                      │ [       Đăng nhập Peopleflow       ]│
    │                                      │                                     │
    │                                      │ [Demo accounts - chỉ Demo mode]     │
    └──────────────────────────────────────┴─────────────────────────────────────┘

Fields: email, password.  
Actions: show/hide password, submit, quick-select demo account (chỉ Demo mode).  
States: invalid credentials, API error, restore session, submitting.  
API: HR POST /api/v1/auth/login; refresh/logout dùng các endpoint auth tương ứng. Refresh token được backend đặt trong cookie HttpOnly, không render token ra UI.

### 4.2. Dashboard — /

Dashboard hiện có welcome strip, KPI cards, chart hoạt động sáu tháng, donut status, recent requests và leave balance. KPI thay đổi theo role.

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ TỔNG QUAN                             [Xuất báo cáo (disabled)] [Tạo đơn*]│
    │ Xin chào, {firstName}                                                       │
    │ Mô tả thay đổi theo Employee / Manager / HR                                │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ Welcome strip: lời chào + hướng dẫn ngắn                                    │
    ├──────────────────┬──────────────────┬──────────────────┬───────────────────┤
    │ KPI 1            │ KPI 2            │ KPI 3            │ KPI 4             │
    ├────────────────────────────────────────────┬───────────────────────────────┤
    │ Hoạt động nghỉ phép (bar chart)            │ Trạng thái đơn (donut)        │
    │ 6 tháng gần đây                            │ Pending / Approved / Rejected │
    │                                             │ Cancelled                      │
    ├────────────────────────────────────────────┼───────────────────────────────┤
    │ Đơn nghỉ gần đây (table)                   │ Số dư phép (balance list)     │
    │                                             │ progress + used/pending       │
    └────────────────────────────────────────────┴───────────────────────────────┘

KPI theo code hiện tại:
- **HR:** nhân viên đang hoạt động; đơn chờ; đơn đã duyệt; số phòng ban.
- **Employee:** số ngày phép còn; số ngày đã nghỉ; đơn cá nhân đang chờ; tổng đơn của tôi.
- **Manager:** số ngày phép còn; số ngày đã nghỉ; đơn trong hộp thư phê duyệt; tổng đơn của tôi.

Các điểm đã xử lý:
1. Số dư được gắn nhãn “Số dư phép của tôi” cho mọi vai trò, đúng với API chỉ trả balance của người đang đăng nhập.
2. KPI Manager và lời chào lấy số đơn từ approval inbox; đơn Pending của chính Manager không bị tính là đơn cần họ duyệt.
3. Request summary ánh xạ approver theo `approverId`; dùng `ManagerName` hiện tại khi nằm ngoài directory, nếu không xác định được thì hiển thị nhãn trung tính.
4. Bar chart ghi rõ đang đếm **số yêu cầu**; donut có đủ các trạng thái, bao gồm Cancelled, trong tổng số.

Nút xuất báo cáo được disable và ghi rõ chưa khả dụng cho tới khi có API.
CTA “Tạo đơn” chỉ hiển thị Employee/Manager; HR không được phép tự gửi đơn.

### 4.3. Đơn nghỉ của tôi — /leaves

**Mục tiêu:** xem lịch sử yêu cầu, lọc, mở chi tiết và hủy request Pending của chính mình.

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ NGHỈ PHÉP                              [Xuất báo cáo (chưa khả dụng)]       │
    │ Đơn nghỉ phép của tôi                                                       │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ Tổng số đơn      Chờ duyệt        Đã duyệt         Bị từ chối                 │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Search mã đơn / nhân viên...] [Status ▼] [Leave type ▼]                    │
    ├──────────┬────────────┬───────────────┬────────┬──────────┬─────────┬────────┤
    │ Mã đơn   │ Loại nghỉ  │ Thời gian     │ Số ngày│ Người duyệt│Status │Action │
    ├──────────┼────────────┼───────────────┼────────┼──────────┼─────────┼────────┤
    │ LR-...   │ Nghỉ năm   │ 01/..—03/..   │ 3      │ Manager   │Pending │View X │
    │ LR-...   │ Nghỉ ốm    │ 10/..         │ 1      │ Manager   │Approved│View   │
    └──────────┴────────────┴───────────────┴────────┴──────────┴─────────┴────────┘
    Hiển thị {n} / {total} đơn

Scope:
- Employee thấy request của bản thân.
- Manager thấy request của bản thân và request của direct reports theo reporting line hiện tại được Leave Service resolve qua HR. ApproverId trên request là snapshot lịch sử, không phải nguồn Team authorization.
- HR dùng route /all-leaves để xem toàn tổ chức.

Search hiện lọc id, employee name/code, reason và leave type; filter theo status và type. Cancel xuất hiện chỉ với request Pending của user hiện tại.

Chi tiết mở trong accessible modal với lý do, ngày nghỉ, approver, trạng thái và decision note; export được disable cho tới khi có API.

### 4.4. Tạo đơn nghỉ phép — /request

**Mục tiêu:** nhập loại nghỉ, khoảng thời gian, lý do; xem số ngày ước tính và số dư trước khi gửi.

    ┌──────────────────────────────────────────────┬─────────────────────────────┐
    │ NGHỈ PHÉP                [Đơn nghỉ của tôi]  │ TÓM TẮT YÊU CẦU              │
    │ Tạo đơn nghỉ phép                          │ Loại nghỉ                    │
    ├──────────────────────────────────────────────┤ Ngày bắt đầu                 │
    │ 01  THÔNG TIN NGHỈ PHÉP                    │ Ngày kết thúc                │
    │ [ANNUAL card / radio]                      │ Thời lượng                   │
    │ [SICK card / radio]                        │ Người duyệt                  │
    │ [UNPAID card / radio]                      │ Tổng số ngày ước tính        │
    │                                             ├─────────────────────────────┤
    │ 02  THỜI GIAN NGHỈ                         │ SỐ DƯ PHÉP HIỆN CÓ          │
    │ [Ngày bắt đầu]       [Ngày kết thúc]       │ Available / Entitled         │
    │                                             │ Used / Pending               │
    │ [Preview: n ngày làm việc - ƯỚC TÍNH]       │ Progress                     │
    │                                             ├─────────────────────────────┤
    │ 03  BỔ SUNG THÔNG TIN                      │ Lưu ý: backend xác minh lại │
    │ Lý do nghỉ *                               │ ngày làm việc, overlap, số dư│
    │ [Textarea................................] │                             │
    │ 0/600                                       │                             │
    │                                             │                             │
    │ [Hủy]                            [Gửi]     │                             │
    └──────────────────────────────────────────────┴─────────────────────────────┘

Client validation đang có:
- Ngày bắt đầu/kết thúc từ hôm nay trở đi.
- Ngày kết thúc không trước ngày bắt đầu.
- Ít nhất một ngày làm việc (estimate bỏ cuối tuần và holidays).
- Lý do bắt buộc; UI giới hạn 600 ký tự, backend hiện nhận tối đa 1.000 ký tự.
- Không cho gửi nếu vượt balance đang hiển thị.

Backend authoritative validation:
- Range tối đa 366 ngày.
- Lý do bắt buộc, tối đa 1000 ký tự.
- Employee active; leave type active.
- Backend tự tính ngày làm việc, bỏ cuối tuần và holidays.
- Không cho overlap với request Pending hoặc Approved.
- Với leave type deductsBalance, kiểm tra quota theo từng năm; request qua năm được phân bổ riêng.
- Request mới trạng thái Pending; ApproverId snapshot lấy từ ManagerId của employee trong HR Service.

Request summary lấy người duyệt theo `approverId`; với approver không nằm trong directory dùng `ManagerName` hiện tại, hoặc nhãn trung tính nếu không xác định được.

Text “ƯỚC TÍNH” và note backend tính lại phải được giữ lại.

### 4.5. Hộp thư phê duyệt — /approvals

**Mục tiêu:** Manager/HR xem request pending được giao, kiểm tra lý do, approve/reject với optional note.

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ QUY TRÌNH ĐỘI NHÓM                                      [n đơn chờ duyệt]   │
    │ Hộp thư phê duyệt                                                         │
    ├───────────────────┬───────────────────┬───────────────────────────────────┤
    │ Chờ bạn xem xét   │ Đơn đã duyệt      │ Tổng số đơn                       │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Search nhân viên / loại nghỉ...]                     [✓ Chỉ đơn chờ duyệt]│
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Avatar] Employee Name  CODE     [Chờ duyệt]                               │
    │         Reason summary                                                     │
    │         Leave type · Start → End · n ngày                 [Xem xét đơn]     │
    │         Gửi ngày ...                                                       │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Approval card...]                                                         │
    └────────────────────────────────────────────────────────────────────────────┘

Modal xem xét:

    ┌──────────────────────── XEM XÉT ĐƠN NGHỈ PHÉP ──────────────────────────────┐
    │ Request ID                                                           [X]   │
    │ [Avatar] Employee · Department · Employee code                             │
    │ Loại nghỉ                                              n ngày               │
    │ Start date — End date                                                       │
    │ Lý do nghỉ: ...                                                             │
    │ Ghi chú phê duyệt (không bắt buộc)                                          │
    │ [Textarea.............................................................]    │
    │ [Từ chối]                                                   [Phê duyệt]    │
    └────────────────────────────────────────────────────────────────────────────┘

Quyền và dữ liệu:
- Employee không có route này.
- Manager inbox lấy Pending request thuộc direct reports theo reporting line hiện tại (Leave Service gọi HR Service).
- HR inbox lấy tất cả Pending.
- Backend cấm tự approve/reject request của chính mình.
- Manager chỉ xử lý request khi hiện tại là ManagerId của employee; HR được xử lý tất cả.
- Chỉ request Pending được quyết định.

UI hiện có: search, toggle Pending-only, summary cards, modal có note optional, approve/reject, toast và reload.

### 4.6. Lịch nghỉ của nhóm — /calendar

    ┌───────────────────────────────────────────────────┬────────────────────────┐
    │ LẬP KẾ HOẠCH NHÓM            [+ Tạo đơn nghỉ]     │ NGÀY ĐÃ CHỌN           │
    │ Lịch nghỉ của nhóm                                │ {weekday, date}         │
    ├───────────────────────────────────────────────────┤ Holiday                 │
    │ < THÁNG NĂM > [Hôm nay]                            │ Person · Leave type     │
    │ Legend: Đã duyệt / Chờ duyệt / Ngày lễ             │ Status dot              │
    │                                                   ├────────────────────────┤
    │ T2    T3    T4    T5    T6    T7    CN             │ SẮP TỚI                │
    │ ┌────┬────┬────┬────┬────┬────┬────┐               │ Date · Person · Status  │
    │ │ 01 │ 02 │ 03 │ 04 │ 05 │ 06 │ 07 │               │                        │
    │ │... │... │... │... │... │... │... │               │                        │
    │ └────┴────┴────┴────┴────┴────┴────┘               │                        │
    └───────────────────────────────────────────────────┴────────────────────────┘

- Có tháng trước/sau và nút Hôm nay.
- Chọn ngày để xem request và holiday.
- Calendar hiển thị request Pending/Approved và holidays.
- Upcoming list tối đa 5 request từ dữ liệu đang tải.
- API scope: HR có All; Manager có Self/Team theo direct reports hiện tại do HR cung cấp; Employee có Self. Leave Service sử dụng cùng cơ chế Team scope hiện hành cho calendar và approval inbox; ApproverId snapshot không cấp quyền đọc/duyệt.
- Calendar UI đang có CTA tạo đơn cho Employee/Manager; HR không thấy CTA này.
- Mô tả “Lịch nghỉ của nhóm” có thể gây hiểu nhầm nếu user không phải HR và dữ liệu không bao gồm toàn bộ team theo reporting line.

### 4.7. Nhân viên phụ trách — /my-team (Manager only)

**Mục tiêu:** Manager tra cứu hồ sơ những nhân viên đang hoạt động được HR phân
công trực tiếp. Trang chỉ có quyền đọc, không có thao tác quản trị nhân sự.

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ QUẢN LÝ ĐỘI NHÓM                                                           │
    │ Nhân viên phụ trách                                                        │
    ├──────────────────────┬──────────────────────┬──────────────────────────────┤
    │ Đang phụ trách       │ Đang hoạt động       │ Phòng ban có nhân viên       │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Tìm tên / email / mã nhân viên / phòng ban…]                               │
    ├────────────────────┬────────────┬──────────┬─────────┬────────────┬─────────┤
    │ Nhân viên          │ Mã NV      │ Phòng ban│ Vai trò │ Ngày vào làm│ Trạng thái│
    ├────────────────────┼────────────┼──────────┼─────────┼────────────┼─────────┤
    │ Avatar + Email     │ EMP-...    │ Kỹ thuật │ Employee│ Date       │ Active  │ [View]
    └────────────────────┴────────────┴──────────┴─────────┴────────────┴─────────┘

- API mode gọi `GET /api/v1/employees` với query `directReportsOnly=true`; backend xác định caller từ JWT, không nhận `managerId` do client gửi. Trang giao diện `/my-team` vẫn giữ nguyên, nhưng không còn endpoint riêng `GET /api/v1/me/team`; route API cũ đã bị gỡ khỏi controller/runtime/OpenAPI trên nhánh `feature/consolidate-employees-team-api`.
- Chỉ trả direct reports đang hoạt động; bộ lọc yêu cầu `employees.read:Team`, dùng pagination (page/pageSize từ 1–100) và trả tổng số qua X-Total-Count.
- Search ở server theo họ tên, email, mã nhân viên và phòng ban; các filter/sort dùng chung với danh sách nhân viên; UI sử dụng server pagination và có loading/error/empty states.
- Nút “Xem hồ sơ” mở modal read-only: họ tên, mã, email, vai trò, phòng ban,
  ngày vào làm, quản lý trực tiếp và trạng thái.
- Không có nút thêm, sửa, vô hiệu hóa hoặc đổi mật khẩu. API quản trị
  `/api/v1/employees` tiếp tục chỉ dành cho HR.
- Nếu chưa được phân công nhân viên, hiển thị empty state thay vì lỗi.

### 4.8. Nhân viên — /employees (HR only)

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ QUẢN TRỊ                        [Xuất danh sách (chưa khả dụng)] [+ Add]   │
    │ Nhân viên                                                                  │
    ├─────────────────┬─────────────────┬─────────────────┬──────────────────────┤
    │ Tổng nhân viên  │ Active          │ Manager         │ Phòng ban            │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Search name/email/code] [Role ▼] [Status ▼]                              │
    ├────────────┬─────────┬──────────┬───────────┬──────────┬─────────┬──────────┤
    │ Nhân viên  │ Mã NV   │ Phòng ban│ Vai trò   │ Quản lý  │ Hire date│ Status  │
    ├────────────┼─────────┼──────────┼───────────┼──────────┼─────────┼──────────┤
    │ Avatar     │ EMP001  │ Kỹ thuật │ Employee  │ Manager  │ Date    │ Active  │ [Edit] [Off]
    └────────────┴─────────┴──────────┴───────────┴──────────┴─────────┴──────────┘

Create/edit modal fields:
- Code is read-only: HR sees that it will be generated on create, then sees the generated code when editing.
- Full name, email, role, department, hire date, direct manager.
- Create only: temporary password required, 12–30 characters.
- Edit: password field is not shown.
- HR API generates unique codes in the `EMP-<16 hex characters>` format; the database unique index remains the final collision guard.
- Manager dropdown only includes active Manager records and excludes currently edited employee.
- Deactivate action requires confirmation and refreshes list.

HR API also supports reset employee password (PUT /api/v1/employees/{id}/password), but current UI does not expose it. Export button is a toast placeholder.

Deactivation is a soft account disable, not delete. Keep employee row and show “Đã vô hiệu hóa”.

### 4.9. Phòng ban — /departments (HR only)

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ QUẢN TRỊ                                                   [+ Thêm phòng ban]│
    │ Phòng ban                                                                  │
    ├─────────────────┬────────────────────────┬────────────────────────────────┤
    │ Tổng phòng ban  │ Nhân viên active       │ Nhân viên chưa phân phòng       │
    ├─────────────────┴────────────────────────┴────────────────────────────────┤
    │ ┌────────────────────┐ ┌────────────────────┐ ┌───────────────────────────┐│
    │ │ [Building] [Edit]   │ │ [Building] [Edit]   │ │ [Building] [Edit]          ││
    │ │ Department name    │ │ Department name    │ │ Department name           ││
    │ │ Department id      │ │ Department id      │ │ Department id             ││
    │ │ n employees        │ │ n employees        │ │ n employees               ││
    │ │ Avatar stack       │ │ Avatar stack       │ │ Avatar stack              ││
    │ │                 Del│ │                 Del│ │                       Del ││
    │ └────────────────────┘ └────────────────────┘ └───────────────────────────┘│
    └────────────────────────────────────────────────────────────────────────────┘

- Cards hiển thị tên, ID, số nhân viên và avatar stack.
- Create/edit modal chỉ có tên phòng ban.
- Delete yêu cầu xác nhận; lỗi constraint từ API phải được hiển thị cho người dùng.
- Tên phòng ban phải unique theo schema/domain.

### 4.10. Chính sách nghỉ phép — /policies (HR only)

Tab Loại nghỉ & hạn mức:

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ QUẢN TRỊ  Chính sách nghỉ phép                                             │
    ├────────────────────────────────────────────────────────────────────────────┤
    │ [Loại nghỉ & hạn mức (n)] [Ngày nghỉ lễ (n)]                              │
    │ Hiển thị: [Đang có hiệu lực ▼] [Tất cả lịch sử]                             │
    ├──────────────────────┬─────────────────────┬───────────────────────────────┤
    │ [Icon] Active        │ [Icon] Active        │ [Icon] Active                 │
    │ Nghỉ phép năm        │ Nghỉ ốm              │ Nghỉ không lương              │
    │ Description          │ Description          │ Description                   │
    │ 12 ngày / năm        │ 10 ngày / năm        │ Không giới hạn                │
    │ Hưởng lương          │ Hưởng lương          │ Không hưởng lương             │
    │ Trừ số dư            │ Trừ số dư            │ Không trừ số dư               │
    │ [Tạo phiên bản mới] │ [Tạo phiên bản mới] │                               │
    │ [2 phiên bản · Xem lịch sử] [1 phiên bản · Xem lịch sử]                    │
    └──────────────────────┴─────────────────────┴───────────────────────────────┘

    Chỉ có ba loại nghỉ cố định: `ANNUAL`, `SICK`, `UNPAID`. Không tạo hoặc xóa
    loại tùy ý. Nếu thiếu một loại chuẩn, HR có thể thêm lại loại và hạn mức mặc
    định; loại đã cấu hình chỉ có thể sửa hạn mức.

    Modal tạo phiên bản gồm năm áp dụng, số ngày mỗi năm, ngày hiệu lực và lý do.
    Tên và thuộc tính loại nghỉ được cố định.

Tab Ngày nghỉ lễ:

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ Lịch nghỉ lễ                                              [+ Thêm ngày lễ]│
    │ Ngày lễ không được tính vào ngày làm việc khi tạo đơn                     │
    ├───────────────────────────┬──────────────┬──────────┬───────────────────────┤
    │ Ngày lễ                   │ Ngày         │ Thứ      │ Action                │
    ├───────────────────────────┼──────────────┼──────────┼───────────────────────┤
    │ Tết Dương lịch            │ 01/01/2027   │ Thứ ...  │ Edit / Delete          │
    └───────────────────────────┴──────────────┴──────────┴───────────────────────┘

Holiday modal: tên ngày lễ + ngày. Create/edit/delete đã được nối frontend HR API.

Policies mặc định hiển thị các chính sách đang có hiệu lực tại ngày hiện tại
(UTC+07:00). Bộ lọc chung gồm hai chế độ: Đang có hiệu lực và Tất cả lịch sử.
Ở chế độ hiện hành, mỗi thẻ hiển thị quota, ngày hiệu lực và nút Tạo phiên bản
mới; ANNUAL/SICK có thêm số lượng version và nút Xem lịch sử. Bấm Xem lịch sử
mở modal riêng của loại nghỉ đó, các version của mọi năm được sắp xếp theo năm
và ngày hiệu lực mới nhất trước, hiển thị số ngày, lý do và trạng thái (đang áp
dụng, đã lên lịch hoặc phiên bản trước). Version được đánh số riêng theo loại
nghỉ trong từng năm. Ở chế độ Tất cả lịch sử, các version được nhóm theo loại
nghỉ; phiên bản là bất biến và chỉ đọc.
UNPAID không áp dụng quota nên không có version. Modal tạo phiên bản hiển thị
quota và ngày hiệu lực hiện tại, gồm năm áp dụng, số ngày mới, ngày hiệu lực và
lý do. HR có thể tạo phiên bản cho năm hiện tại và năm tương lai; các năm đã kết
thúc chỉ được xem. Ngày hiệu lực của năm hiện tại không được trước hôm nay; năm
tương lai bắt đầu sớm nhất từ 01/01 của năm đó. Backend kiểm tra cùng quy tắc,
không cho tạo phiên bản hồi tố hoặc đặt hiệu lực ở sai năm qua API.

### 4.11. Hồ sơ của tôi — /profile

    ┌────────────────────────────────────────────────────────────────────────────┐
    │ TÀI KHOẢN CỦA BẠN                                                          │
    │ Hồ sơ của tôi                                                              │
    ├────────────────────────────────────┬───────────────────────────────────────┤
    │ PROFILE CARD                       │ ĐỔI MẬT KHẨU                          │
    │ Cover                              │ Current password [********]          │
    │ Avatar  Full name    [Role badge]  │ New password     [********]          │
    │         Email                      │ Confirm password [********]          │
    │                                    │ Password rule: 12–30 chars            │
    │ Email                              │ [Cập nhật mật khẩu]                   │
    │ Employee code                      │                                       │
    │ Department                         │ Security footnote                     │
    │ Hire date                          │                                       │
    │ Manager                            │                                       │
    │ Account active status              │                                       │
    └────────────────────────────────────┴───────────────────────────────────────┘

- Profile data read-only.
- Change password requires current password, new password and confirmation.
- Frontend validates length 12–30 and matching confirmation.
- Demo mode intentionally does not persist password change and returns explanatory error.
- API mode calls HR PUT /api/v1/me/password.

### 4.12. Trợ lý nhân sự — floating Agent chat

Widget xuất hiện dưới dạng nút nổi ở góc dưới màn hình trong API mode; không có route riêng.

    ┌───────────────────────────────────────────────┐
    │ Trợ lý nhân sự                         [Thu nhỏ]│
    ├───────────────────────────────────────────────┤
    │ Xin chào, tôi có thể hỗ trợ gì?                │
    │ Tra cứu số dư, đơn nghỉ, nhân viên và lịch HR  │
    ├───────────────────────────────────────────────┤
    │                                               │
    │  [Tin nhắn người dùng]                         │
    │  ┌─────────────────────────────────────────┐  │
    │  │ Kết quả tra cứu / Số dư phép năm        │  │
    │  │ Loại nghỉ | Được cấp | Đã dùng ...      │  │
    │  └─────────────────────────────────────────┘  │
    │                                               │
    │  ┌─────────────────────────────────────────┐  │
    │  │ Đề xuất thao tác                         │  │
    │  │ Chi tiết / thời hạn                      │  │
    │  │ [Xác nhận] [Bỏ đề xuất]                  │  │
    │  └─────────────────────────────────────────┘  │
    ├───────────────────────────────────────────────┤
    │ [Tin nhắn cho trợ lý...]               [Gửi]  │
    └───────────────────────────────────────────────┘

- Desktop: panel tối đa 620 × 820 px; CSS giới hạn theo viewport. Mobile (≤600 px): fixed panel rộng viewport trừ 20 px, cao tối đa 760 px.
- Result card hiển thị tiêu đề, các trường, danh sách đơn và lịch sử. Balance table có Loại nghỉ, Được cấp, Đã dùng, Đang chờ, Còn lại; cho cuộn ngang trên mobile.
- Pending action card hiển thị dữ liệu được chuẩn bị, thời hạn và nút xác nhận/bỏ đề xuất. Khi kết quả execution chưa rõ, hiển thị thao tác đối soát lại trên cùng thẻ.
- Enter gửi; Shift+Enter xuống dòng; message tối đa 2.000 ký tự.
- Demo mode chỉ hiện thông báo Agent chưa được bật; không gọi Agent API.



## 5. Luồng nghiệp vụ chính

### 5.1. Gửi đơn nghỉ

1. Người dùng mở Create Leave.
2. Frontend tải leave types đang hoạt động, balance và holidays.
3. Người dùng chọn loại nghỉ, ngày bắt đầu/kết thúc và nhập lý do.
4. Client ước tính workdays (loại weekends/holidays).
5. Client validate và gửi POST request.
6. Leave Service kiểm tra employee/type/holidays/policy từ HR Service.
7. Backend kiểm tra overlap và balance trong transaction.
8. Tạo request Pending, history và các yearly allocation tương ứng.
9. Frontend hiển thị thành công và điều hướng về My Leaves.

### 5.2. Approve hoặc reject

1. Manager/HR mở approval inbox.
2. Frontend gọi pending-approval.
3. Người duyệt mở modal xem employee, dates, type, reason.
4. Có thể nhập optional note.
5. Gửi PATCH /{id}/decision với decision=approve hoặc decision=reject.
6. Backend xác thực role, quyền trên employee, trạng thái Pending và chống tự duyệt.
7. Cập nhật status, balance, history.
8. Frontend toast kết quả và reload inbox.

### 5.3. Cancel request

Employee mở My Leaves → action chỉ hiển thị với request Pending của chính mình → xác nhận → backend kiểm tra ownership/status → chuyển trạng thái Cancelled và giải phóng pending balance.

## 6. API-to-screen traceability

| Màn hình / thao tác | Service/controller | Endpoint |
|---|---|---|
| Login | HR AuthenticationController | POST /api/v1/auth/login |
| Refresh session | HR AuthenticationController | POST /api/v1/auth/refresh |
| Logout | HR AuthenticationController | POST /api/v1/auth/logout |
| Current employee | HR CurrentEmployeeController | GET /api/v1/me |
| Direct reports | HR EmployeesController | GET /api/v1/employees?directReportsOnly=true |
| Change own password | HR CurrentEmployeeController | PUT /api/v1/me/password |
| Employee list/detail/create/update/deactivate | HR EmployeesController | GET/POST/PUT /api/v1/employees; POST /{id}/deactivate |
| Reset employee password | HR EmployeesController | PUT /api/v1/employees/{id}/password |
| Departments | HR DepartmentsController | GET/POST/PUT/DELETE /api/v1/departments |
| Leave types | HR LeaveTypesController | GET/POST/PUT /api/v1/leave-types |
| Leave policies | HR LeavePoliciesController | GET/POST/PUT /api/v1/leave-policies |
| Holidays | HR HolidaysController | GET/POST/PUT/DELETE /api/v1/holidays |
| Leave requests list/detail/create/cancel | Leave LeaveRequestsController | GET /api/v1/leave-requests; GET /{id}; POST; POST /{id}/cancel |
| My requests | Leave LeaveRequestsController | GET /api/v1/leave-requests/mine |
| Calendar | Leave LeaveRequestsController | GET /api/v1/leave-requests/calendar?from=&to= |
| Approval inbox | Leave LeaveRequestsController | GET /api/v1/leave-requests/pending-approval |
| Approval summary | Leave LeaveRequestsController | GET /api/v1/leave-requests/summary |
| Approve/reject | Leave LeaveRequestsController | PATCH /{id}/decision |
| My balance | Leave LeaveBalancesController | GET và POST /api/v1/leave-balances/mine?year= đều đồng bộ PolicyDays hiện hành từ HR; Entitled = max(PolicyDays, Used + Pending) |
| Agent session | HR AgentSessionsController | POST /api/v1/agent-sessions; GET /current; POST /revoke |
| Agent chat | AgentService.Api | POST /api/v1/agent/chat qua Nginx `/agent-api` |
| Agent confirm/cancel | HR PendingAgentActionsController | POST /api/v1/agent-actions/{id}/confirm và /cancel |
| Agent execute | AgentService.Api | POST /api/v1/agent-actions/{id}/execute; claim/execute theo cùng action ID |

Endpoints are relative to each service's API base URL.

## 7. Gaps và thứ tự đề xuất

| Ưu tiên | Phát hiện từ source | Đề xuất |
|---|---|---|
| Đã xử lý | Dashboard gắn nhãn balance cá nhân như số dư toàn tổ chức | Dùng nhãn “Số dư phép của tôi” cho balance của tài khoản hiện tại |
| Đã xử lý | Request summary không phân giải được approver ngoài directory | Ánh xạ `approverId`; nếu không tìm được thì dùng nhãn trung tính |
| Đã xử lý | Manager pending KPI đếm visible pending, có thể gồm request của chính manager | Dùng approvals inbox count |
| Đã xử lý | Donut bỏ Cancelled nhưng center total gồm tất cả request | Thêm slice Cancelled và tính tổng từ các trạng thái |
| Đã xử lý | Xem chi tiết request dùng window.alert | Thay bằng modal có role dialog, hỗ trợ Escape, giữ focus trong dialog và trả focus về nút mở |
| Đã xử lý | Export buttons chỉ toast báo API chưa có | Disable và ghi rõ chưa khả dụng cho tới khi có endpoint |
| Đã xử lý | Notification bell không có click handler | Disable, bỏ dấu chấm thông báo giả và ghi rõ chưa khả dụng |
| Đã xử lý | HR có thể mở /request dù chính sách không cho tự gửi đơn | Chặn route và ẩn CTA tạo đơn ở dashboard/lịch đối với HR |
| Đã xử lý | Có thể tạo các loại nghỉ ngoài danh mục nghiệp vụ | Giới hạn danh mục ở `ANNUAL`, `SICK`, `UNPAID`; xóa để ngừng hoạt động và cho phép khôi phục loại chuẩn |
| Hoãn theo quyết định | API reset password employee có nhưng UI thiếu | Chỉ thêm HR action sau khi backend hỗ trợ mật khẩu tạm thời và bắt buộc đổi mật khẩu |
| Đã xử lý | “Cài đặt” điều hướng tới /policies | Đổi thành “Chính sách nghỉ phép” và chỉ hiện với HR |
| Đã cập nhật | Danh sách Employees, Manager Team và Leave lists | Backend đã yêu cầu page/pageSize, giới hạn pageSize 1–100, filter/search và count ở server; frontend sử dụng paged API. Cần duy trì test contract và stable ordering |
| Đã cập nhật | Calendar và Approval Team scope | Cả hai luồng Leave dùng current reporting line; ApproverId là snapshot, không phải authorization hiện tại |
| P2 | Reason length khác nhau | UI giới hạn 600, backend tối đa 1.000; quyết định đồng bộ một giới hạn và cập nhật validation/test |
| P2 | Text “nhóm/tổ chức” không luôn khớp scope API | Dùng mô tả theo role/scope |

## 8. Acceptance checklist

### Agent widget
- [ ] Chỉ bật trong API mode; Demo mode hiển thị thông báo chưa kết nối.
- [ ] Số dư thể hiện đủ số được cấp, đã dùng, đang chờ và còn lại.
- [ ] Nhiều đơn nghỉ hiển thị thành các mục riêng; chi tiết và history tách dòng.
- [ ] Tạo/hủy/duyệt/từ chối chỉ chạy sau khi bấm nút trên đúng thẻ đề xuất.
- [ ] Timeout không rõ kết quả cho phép đối soát cùng action, không tạo đề xuất mới.



### Global
- [ ] Navigation được lọc theo permission/scope hiệu lực trong JWT và khớp điều kiện route guard.
- [ ] Sidebar có active, collapsed, mobile drawer và keyboard states.
- [ ] Focus-visible, labels và accessible names cho interactive controls.
- [ ] Data page có loading, empty, error và forbidden states.

### Leave flow
- [ ] Client label số ngày là ước tính.
- [ ] Server validation errors được hiển thị rõ.
- [ ] Pending/Approved/Rejected/Cancelled được thể hiện nhất quán.
- [ ] Chỉ request Pending của chính user mới có thể cancel.
- [ ] Manager chỉ thấy inbox thuộc scope; HR thấy toàn bộ pending.
- [ ] Không gửi trùng approve/reject khi đang submit.

### HR administration
- [ ] Create/edit employee validate required fields.
- [ ] Deactivated employee còn trong danh sách và có inactive status.
- [ ] Department uniqueness và delete conflict có thông báo rõ.
- [ ] Policy year rõ ràng trước khi quản lý multi-year.
- [ ] Holiday duplicate date được báo dễ hiểu.

### Data mode
- [ ] Demo badge và demo credential panel chỉ có trong demo mode.
- [ ] API mode không silent fallback về mock data.
- [ ] 401, 403, 409, timeout và network errors có feedback.

## 9. Source map

| Source | Nội dung định nghĩa |
|---|---|
| src/web/src/App.tsx | Routes và permission/scope guards |
| src/web/src/components/AppShell.tsx | Permission/scope-filtered sidebar, shell, profile menu |
| src/web/src/pages/*.tsx | Screen UI và interaction |
| src/web/src/services/hrService.ts | HR frontend API calls |
| src/web/src/services/leaveService.ts | Leave frontend API calls |
| src/web/src/components/AgentChatWidget.tsx | Floating Agent chat, result cards, pending action cards |
| src/web/src/services/agentService.ts | Session, chat, confirm/cancel và execute API calls |
| src/agent-service/AgentService.Api | Agent Loop, MCP tools và execution |
| src/hr-service/HrService.Api/Controllers/AgentSessionsController.cs | Agent session lifecycle |
| src/hr-service/HrService.Api/Controllers/PendingAgentActionsController.cs | Pending action lifecycle |
| src/web/src/services/mockStore.ts | Demo seed và localStorage |
| src/web/src/services/config.ts | Demo/API mode và API base URLs |
| src/hr-service/HrService.Api/Controllers | HR endpoint và role authorization |
| src/leave-service/LeaveService.Api/Controllers | Leave request/balance authorization |
| src/leave-service/LeaveService.Application/Services/LeaveRequestService.cs | Server-side validation và approval rules |
| src/leave-service/LeaveService.Infrastructure/Persistence/LeaveRequestRepository.cs | Visibility, overlap và balance persistence |
| src/web/src/styles/global.css | Visual tokens, layout, components, responsive rules |
