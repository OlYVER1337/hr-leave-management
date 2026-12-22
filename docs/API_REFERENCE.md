# Tài liệu tham chiếu API

## 1. Base URL, xác thực và quy ước chung

Khi chạy Docker Compose local:

| Service | Base URL | Qua Web/Nginx |
|---|---|---|
| HR Service | http://localhost:8081 | /hr-api tại http://localhost:3000 |
| Leave Service | http://localhost:8082 | /leave-api tại http://localhost:3000 |
| Web | http://localhost:3000 | — |

OpenAPI JSON và Swagger UI chỉ được map khi service chạy ở Development: HR và Leave đều dùng /openapi/v1.json và /swagger.

Các route bảo vệ nhận:

    Authorization: Bearer <access-token>

HR Service phát access JWT và đặt refresh token trong HttpOnly cookie. Refresh token không được trả về JSON. JWT hiện có:
- sub: EmployeeId
- authz_v=1: phiên bản cấu trúc authorization claim
- perm: mảng JSON permission và scope hiệu lực, ví dụ [{"p":"leaves.read","s":["Self","Team"]}]
- Role claim legacy vẫn tồn tại để tương thích giao diện; các endpoint đã chuyển đổi authorize bằng permission/scope, không dựa vào Role claim.

Scope đang thực thi: Self, Team, All. Department có trong schema/rule catalog nhưng chưa được triển khai thành bộ lọc nghiệp vụ. Quyền hiệu lực là hợp quyền từ các Role assignment còn hiệu lực; thiếu permission/scope hoặc claim không hợp lệ thì mặc định deny.

Danh sách phân trang:
- Phải truyền cả page và pageSize.
- page >= 1; pageSize từ 1 đến 100.
- Response trả item ở body và tổng số trong X-Total-Count.
- List endpoint không có page/pageSize trả HTTP 400 theo contract hiện tại.

## 2. HR Service

### 2.1. Authentication và hồ sơ hiện tại

| Method / route | Authorization | Mô tả |
|---|---|---|
| POST /api/v1/auth/login | Public | Xác thực email/password; phát access token và refresh HttpOnly cookie |
| POST /api/v1/auth/refresh | Refresh cookie | Xoay vòng refresh token và phát access JWT mới với quyền tính lại |
| POST /api/v1/auth/logout | Refresh cookie | Thu hồi refresh token và xóa cookie |
| GET /api/v1/me | Authenticated | Đọc hồ sơ của caller |
| PUT /api/v1/me/password | Authenticated | Đổi mật khẩu của caller |

### 2.2. Employee và lookup

| Method / route | Permission/scope | Mô tả |
|---|---|---|
| GET /api/v1/employees?page=1&pageSize=20[&directReportsOnly=true] | employees.read:Self/Team/All; filter direct reports yêu cầu Team | Danh sách trong phạm vi quyền; hỗ trợ filter/search/sort |
| GET /api/v1/employees/overview?page=1&pageSize=20 | employees.read:Self/Team/All | Trang dữ liệu, totalCount và summary |
| GET /api/v1/employees/{id} | employees.read:Self/Team/All | Hồ sơ trong phạm vi được phép |
| POST /api/v1/employees | employees.create:All | Tạo nhân viên; mã được backend sinh |
| PUT /api/v1/employees/{id} | employees.update:All | Cập nhật hồ sơ |
| POST /api/v1/employees/{id}/deactivate | employees.deactivate:All | Vô hiệu hóa nhân viên và thu hồi refresh token |
| PUT /api/v1/employees/{id}/password | employees.password.reset:All | Đặt lại mật khẩu nhân viên |
| POST /api/v1/lookup/employees/batch | employees.read:Self/Team/All | Lookup tối đa 100 ID; Team chỉ gồm direct report active theo ManagerId hiện tại; All có thể đọc inactive |
| GET /api/v1/lookup/employees/{id} | employees.read:Self/Team/All | Snapshot theo scope; Team chỉ đọc direct report active theo ManagerId hiện tại; All có thể đọc inactive |

Danh sách nhân viên và direct reports dùng chung `GET /api/v1/employees?page=1&pageSize=20`. Thêm `directReportsOnly=true` để chỉ lấy direct reports đang hoạt động của caller; backend tự lấy actor ID từ JWT và bắt buộc `employees.read:Team`. Bộ lọc này dùng chung search, role/status/department filter, sort, pagination và `X-Total-Count`; không nhận `managerId` từ client. Trang giao diện `/my-team` vẫn tồn tại nhưng không phải API riêng. `GET /api/v1/me/team` đã được loại khỏi controller/runtime/OpenAPI; việc hợp nhất đã merge qua [PR #19](https://github.com/OlYVER1337/hr-leave-management/pull/19).

### 2.3. Quản lý Role assignment

Các route sau yêu cầu `roles.manage:All`:

| Method / route | Mô tả |
|---|---|
| GET /api/v1/roles | Workflow HR chỉ trả Manager nếu role có đúng allowlist và người cấp sở hữu đủ các permission/scope đó |
| GET /api/v1/employees/{employeeId}/roles | Role assignments còn hiệu lực của nhân viên |
| POST /api/v1/employees/{employeeId}/roles | Chỉ cấp Manager cho hồ sơ active có phân loại Manager; không nhận thời hạn |
| DELETE /api/v1/employees/{employeeId}/roles/{roleCode} | Chỉ thu hồi Manager khi nhân viên không còn direct reports đang hoạt động |

Body cấp Manager:

    {
      "roleCode": "Manager",
      "expiresAtUtc": null
    }

Allowlist bắt buộc đúng và đủ: `employees.read:Self/Team`, `leaves.read:Self/Team`, `leaves.create:Self`, `leaves.cancel:Self`, `leaves.decide:Team`. Nếu catalog Manager có thêm hoặc thiếu bất kỳ grant nào, backend fail closed. Không cấp HR, Auditor, role khác hoặc Scope All qua workflow này; không tự cấp cho chính mình, không cộng dồn lên người đang có role đặc quyền khác và không cho Manager tự hết hạn. Actor phải có đủ quyền được trao. Khi thu hồi hợp lệ, `Employee.Role` được đồng bộ về Employee cùng transaction với UserRole revoke; thay đổi được ghi AuthzAuditLog.

Nhân viên mới nhận baseline Employee assignment trong transaction tạo hồ sơ. Chọn phân loại Manager trong Employee form không tự cấp quyền duyệt; HR phải cấp Manager riêng qua Role Assignment UI. Seeder chỉ backfill legacy khi nhân viên chưa có bất kỳ UserRole history nào, tránh tự cấp Manager sau restart.

Giới hạn: API hiện không có endpoint tạo Role mới hoặc sửa RolePermissions/RolePermissionScopes. React Role Assignment UI cho phép HR cấp/thu hồi Manager theo allowlist Self/Team và đã merge qua [PR #27](https://github.com/OlYVER1337/hr-leave-management/pull/27); đây không phải UI quản trị grants tùy ý.

### 2.4. Department và leave catalog

| Method / route | Permission/scope | Mô tả |
|---|---|---|
| GET /api/v1/departments[/{id}] | Authenticated | Đọc phòng ban |
| POST /api/v1/departments | departments.create:All | Tạo phòng ban |
| PUT /api/v1/departments/{id} | departments.update:All | Cập nhật phòng ban |
| DELETE /api/v1/departments/{id} | departments.delete:All | Xóa theo điều kiện nghiệp vụ |
| GET /api/v1/leave-catalog?year=2027[&authoritative=true] | Authenticated | Trả leaveTypes và leavePolicies; authoritative=true bypass Redis và đọc SQL trực tiếp |
| GET /api/v1/leave-catalog?includeInactive=true | leave-types.update:All bổ sung | Bao gồm leave type inactive |
| GET /api/v1/leave-types[/{id}] | Authenticated | Đọc loại nghỉ; includeInactive=true cần leave-types.update:All |
| POST /api/v1/leave-types | leave-types.create:All | Tạo/khôi phục loại nghỉ chuẩn |
| PUT /api/v1/leave-types/{id} | leave-types.update:All | Cập nhật trạng thái active của loại nghỉ chuẩn |
| GET /api/v1/leave-policies[/{id}] | Authenticated | Đọc các phiên bản; GET list hỗ trợ year, asOfDate và authoritative=true |
| POST /api/v1/leave-policies | leave-policies.create:All | Tạo một phiên bản policy cho loại nghỉ chuẩn trừ balance; có thể là phiên bản đầu tiên hoặc phiên bản tiếp theo trong năm |
| PUT /api/v1/leave-policies/{id} | leave-policies.update:All | Tạo phiên bản mới cho cùng loại nghỉ và năm của policy `{id}`; không ghi đè phiên bản được tham chiếu |
| PUT /api/v1/leave-policies/{id}/edit | leave-policies.update:All | Chỉnh trực tiếp phiên bản tương lai chưa có hiệu lực; giữ nguyên loại nghỉ, năm và ngày hiệu lực |
| DELETE /api/v1/leave-policies/{id} | leave-policies.update:All | Xóa phiên bản tương lai khi chưa có allocation tham chiếu; nếu đã effective hoặc còn tham chiếu thì từ chối |
| GET /api/v1/holidays[/{id}] | Authenticated | Đọc ngày lễ |
| POST /api/v1/holidays | holidays.create:All | Thêm ngày lễ |
| PUT /api/v1/holidays/{id} | holidays.update:All | Cập nhật ngày lễ |
| DELETE /api/v1/holidays/{id} | holidays.delete:All | Xóa ngày lễ |

Ba loại nghỉ chuẩn là ANNUAL, SICK, UNPAID. Không cho phép loại nghỉ tùy ý; UNPAID không có quota policy. authoritative=true bypass Redis và đọc SQL trực tiếp. Leave Service dùng authoritative read khi tính nghiệp vụ.

Leave Policy được lưu theo phiên bản, mỗi bản ghi có `EffectiveFrom`, `CreatedAtUtc` và `Reason`. Các thao tác tạo phiên bản:

- `POST /api/v1/leave-policies` tạo một version cho `leaveTypeId` và `year` trong request. Có thể dùng để tạo version đầu tiên hoặc thêm version tiếp theo; chỉ từ chối nếu đã tồn tại version cùng loại nghỉ/năm có cùng ngày hiệu lực.
- `PUT /api/v1/leave-policies/{id}` tra cứu version `{id}` rồi tạo một version mới cho đúng loại nghỉ và năm đó. Request không được chuyển version sang loại nghỉ hoặc năm khác; bản ghi gốc không bị sửa.
- `PUT /api/v1/leave-policies/{id}/edit` chỉnh trực tiếp một version đã có nhưng chỉ khi `EffectiveFrom` còn ở tương lai. Thao tác này chỉ cập nhật số ngày và lý do; không đổi loại nghỉ, năm hoặc ngày hiệu lực.

Cả `POST` và `PUT /{id}` đều có thể thêm version cho năm hiện tại hoặc năm tương lai; năm đã kết thúc chỉ được xem. `EffectiveFrom` phải thuộc đúng năm policy đã chọn và không sớm hơn ngày nghiệp vụ cho phép (UTC+07:00): năm hiện tại bắt đầu sớm nhất từ hôm nay, năm tương lai bắt đầu sớm nhất từ ngày 01/01 của chính năm đó. Version đã có hiệu lực không được chỉnh sửa hoặc xóa. Version tương lai chỉ được xóa khi chưa có allocation tham chiếu; nếu đã có tham chiếu, HR từ chối với HTTP 409. GET hỗ trợ `asOfDate` để lấy phiên bản mới nhất có `EffectiveFrom` không sau ngày chỉ định; có `asOfDate` thì endpoint tự dùng đường đọc authoritative kể cả khi không truyền `authoritative=true`.

Body mẫu cho POST/PUT:

    {
      "leaveTypeId": 1,
      "year": 2027,
      "daysPerYear": 15,
      "effectiveFrom": "2027-01-01",
      "reason": "Điều chỉnh chính sách nghỉ phép"
    }

`reason` không bắt buộc (tối đa 500 ký tự); nếu bỏ trống HR Service gán lý do mặc định. Trong balance response, `policyDays` là quota HR hiện hành, `entitled` là hạn mức được bảo toàn theo Used + Pending, còn `available` luôn không âm.

### 2.5. Agent session và đề xuất thao tác

Agent không có quyền nghiệp vụ độc lập. Khi tạo phiên, HR lấy toàn bộ permission/scope hiệu lực của nhân viên đang đăng nhập và đưa vào Agent JWT. Phiên chỉ được tạo cho nhân viên active có ít nhất một quyền nghỉ phép được Agent hỗ trợ: `leaves.read:Self/Team/All`, `leaves.create:Self`, `leaves.cancel:Self` hoặc `leaves.decide:Team/All`. Mỗi lần xác thực phiên, HR so sánh grants trong token với quyền hiện hành; nếu quyền thay đổi, phiên Agent bị thu hồi. Human JWT chỉ dùng để tạo/thu hồi session; `POST /api/v1/agent/chat`, `/mcp`, execute và Agent downstream allowlist routes yêu cầu Agent JWT có `aud=agent` và `token_use=agent`.

| Method / route | Authorization | Mô tả |
|---|---|---|
| POST /api/v1/agent-sessions | Human JWT | Tạo phiên Agent ngắn hạn từ quyền hiện tại của người dùng |
| GET /api/v1/agent-sessions/current | Agent JWT | Kiểm tra phiên còn hiệu lực và grants chưa thay đổi |
| POST /api/v1/agent-sessions/revoke | Human JWT | Thu hồi các phiên Agent của người dùng |
| POST /api/v1/agent-actions | Agent session + `leaves.create:Self` | Tạo đề xuất `LEAVE_CREATE`, chưa tạo đơn nghỉ |
| POST /api/v1/agent-actions/cancel-leave | Agent session + `leaves.cancel:Self` | Tạo đề xuất `LEAVE_CANCEL`, chưa hủy đơn |
| POST /api/v1/agent-actions/decision-leave | Agent session + `leaves.decide:Team/All` | Tạo đề xuất `LEAVE_DECISION` để duyệt/từ chối, chưa thay đổi đơn |
| POST /api/v1/agent-actions/{id}/confirm | Agent session | Xác nhận đề xuất thuộc đúng người dùng và phiên hiện tại |
| POST /api/v1/agent-actions/{id}/cancel | Agent session | Hủy đề xuất đang chờ xác nhận |
| POST /api/v1/agent-actions/{id}/execution/claim | Agent session | Claim thực thi nguyên tử; ngăn hai lần thực thi đồng thời |
| GET /api/v1/agent-actions/{id}/idempotency | Agent session + `leaves.create:Self` | Đọc payload tạo đơn đang thực thi để đối soát idempotency |
| POST /api/v1/agent-actions/{id}/result | Agent session + quyền của loại đề xuất | Ghi nhận thành công, thất bại hoặc kết quả chưa xác định |

Đề xuất chỉ được thực thi sau khi người dùng bấm nút xác nhận trên thẻ trong giao diện Agent; tin nhắn xác nhận trong chat không thay thế thao tác này. Với `LEAVE_DECISION`, Agent gọi API quyết định hiện có `PATCH /api/v1/leave-requests/{id}/decision`. Leave Service vẫn xác minh đơn đang Pending, cấm người duyệt tự duyệt đơn của mình và kiểm tra lại quan hệ Manager hiện tại đối với Team scope. Việc tạo `LEAVE_DECISION` chỉ bổ sung trạng thái xác nhận nội bộ ở HR, không tạo API nghiệp vụ duyệt đơn mới.

## 3. Leave Service

| Method / route | Permission/scope | Mô tả |
|---|---|---|
| GET /api/v1/leave-requests?page=1&pageSize=20 | leaves.read:Self/Team/All | List phân trang, lọc status, leaveTypeId, employeeId, from, to (khoảng ngày tối đa 366 ngày); employeeId và ngày chỉ thu hẹp kết quả sau khi áp dụng Self/Team/All |
| GET /api/v1/leave-requests/calendar?from=YYYY-MM-DD&to=YYYY-MM-DD | leaves.read:Self/Team/All | Calendar; cần đủ from/to, tối đa 62 ngày |
| GET /api/v1/leave-requests/{id} | leaves.read:Self/Team/All | Chi tiết đơn kèm `history`; request ngoài scope trả 404 |
| GET /api/v1/leave-requests/mine?page=1&pageSize=20 | leaves.read:Self/All | Chỉ request của caller |
| POST /api/v1/leave-requests/check-window | leaves.read:Self/Team/All | Kiểm tra lịch nghỉ read-only; trả endDate, workingDays, workingDaysByYear, returnDate, ngày không làm việc và đơn trùng; giới hạn 366 ngày lịch |
| POST /api/v1/leave-requests/validate | leaves.create:Self | Kiểm tra trước khi tạo bằng cùng nghiệp vụ của luồng tạo; không ghi LeaveRequest hoặc giữ số dư |
| POST /api/v1/leave-requests | leaves.create:Self | Tạo request cho caller; kiểm tra xung đột và số dư lại trong transaction |
| GET /api/v1/leave-requests/pending-approval?page=1&pageSize=20 | leaves.decide:Team/All | Inbox; Team lấy từ reporting line hiện tại ở HR |
| GET /api/v1/leave-requests/summary | leaves.decide:Team/All | Pending theo decide scope; Approved/Total theo read scope, null nếu thiếu leaves.read |
| PATCH /api/v1/leave-requests/{id}/decision | leaves.decide:Team/All | decision=approve/reject và note tùy chọn |
| POST /api/v1/leave-requests/{id}/cancel | leaves.cancel:Self | Chủ đơn hủy khi Pending |
| GET /api/v1/leave-balances/mine?year=2026 | leaves.read:Self/All | Đồng bộ PolicyDays hiện hành từ HR rồi trả balance của caller |
| POST /api/v1/leave-balances/mine/synchronize?year=2026 | leaves.read:Self/All | Khởi tạo/đồng bộ balance của caller; vẫn chỉ tác động dữ liệu của chính caller |

Request body của `POST /api/v1/leave-requests/check-window` gồm `startDate`, và đúng một trong `workingDays` hoặc `endDate`; `allowPastDates` chỉ bật cho tra cứu lịch HR. Agent dùng endpoint này thay vì tự tính ngày làm việc, ngày lễ, ngày quay lại hoặc lọc đơn trùng.

Response của API chi tiết có cấu trúc:

    {
      "id": "...",
      "employeeId": "...",
      "approverId": "...",
      "departmentId": 1,
      "leaveTypeId": 1,
      "startDate": "2026-12-01",
      "endDate": "2026-12-01",
      "totalDays": 1,
      "reason": "Việc gia đình",
      "status": "Pending",
      "createdAtUtc": "...",
      "balances": [],
      "history": [
        {
          "id": "...",
          "actorId": "...",
          "action": "Created",
          "fromStatus": null,
          "toStatus": "Pending",
          "note": null,
          "createdAtUtc": "..."
        }
      ]
    }

`history` được bổ sung ở cấp gốc response `LeaveRequestResponse` của API chi tiết; các trường request hiện có giữ nguyên để tương thích client, còn API danh sách không serialize trường này. Mảng history được sắp xếp theo `CreatedAtUtc`, sau đó `Id`; nếu chưa có sự kiện thì trả mảng rỗng. Backend xác thực quyền trên request theo Self/Team/All trước khi trả cả thông tin và lịch sử. Không có route `/history` riêng.

Ví dụ quyết định:

    PATCH /api/v1/leave-requests/{id}/decision
    Authorization: Bearer <access-token>
    Content-Type: application/json

    {
      "decision": "approve",
      "note": "Đã sắp xếp nhân sự thay ca."
    }

Trạng thái LeaveRequestStatus: 0 Pending, 1 Approved, 2 Rejected, 3 Cancelled.

### 3.1. Quy tắc nghiệp vụ

- Employee phải active; leave type phải active.
- GET balance và POST synchronize đều lấy catalog authoritative từ HR qua HTTP trước khi đọc/cập nhật số dư; Leave Service không truy cập HR_DB trực tiếp.
- Balance lưu `PolicyDays`, `Used`, `Pending`; `Entitled = max(PolicyDays, Used + Pending)`, `Available = Entitled - Used - Pending`. Khi HR hạ quota xuống thấp hơn tổng Used + Pending, PolicyDays vẫn được cập nhật; Entitled tạm thời bằng Used + Pending để không tạo số dư âm.
- Luồng tạo đơn chọn policy version có EffectiveFrom mới nhất nhưng không sau ngày tạo đơn UTC+07:00. Mỗi yearly allocation lưu PolicyVersionId và PolicyDaysAtCreation để truy vết; request cũ không bị đổi policy đã áp dụng.
- Khi duyệt, từ chối hoặc hủy đơn, Leave lấy policy hiện hành từ HR và cập nhật PolicyDays trong cùng transaction với Used/Pending. Nếu HR unavailable, thao tác cần refresh fail closed.
- EndDate không trước StartDate; range tối đa 366 ngày; reason bắt buộc, tối đa 1.000 ký tự.
- Backend tính ngày làm việc: thứ Hai–thứ Sáu, bỏ holidays từ HR; request không có ngày làm việc bị từ chối.
- Request trừ balance được chia allocation theo từng năm; mỗi allocation lưu ID phiên bản policy được áp dụng lúc tạo đơn.
- Không cho request Pending/Approved chồng ngày của cùng nhân viên.
- Create reserve Pending; Approve chuyển Pending sang Used; Reject/Cancel giải phóng Pending.
- Create/decision/cancel và balance/history cùng transaction; RowVersion, unique index, Serializable transaction và retry bảo vệ cạnh tranh.
- ApproverId trên request chỉ là snapshot lúc tạo, không phải nguồn authorization hiện tại.
- Với Team scope, Leave gọi HR để lấy membership hiện tại; khi quyết định đơn, xác minh Employee còn active và ManagerId vẫn là actor. HR unavailable thì fail closed, trả 503.
- Leave Service không truy cập HR_DB trực tiếp.

Balance row được tạo khi nhân viên gọi POST `/api/v1/leave-balances/mine/synchronize`, GET `/api/v1/leave-balances/mine` hoặc tạo request thuộc leave type trừ quota. GET và POST đều đồng bộ PolicyDays từ HR authoritative trước khi trả số dư; CreateAsync, decision và cancel refresh quota trong transaction cập nhật balance.

History ghi Created/Approved/Rejected/Cancelled và được trả kèm `request` trong response `GET /api/v1/leave-requests/{id}`; danh sách request không tải kèm history.

## 4. Agent Service

Agent Service chạy cùng Docker Compose và nhận request qua Nginx `/agent-api`. Từ máy host, base URL là `http://localhost:8083`. Agent dùng Agent JWT do HR cấp; token có audience `agent`, claim `token_use=agent`, `sid` và permission/scope hiện hành. Không dùng Human JWT trực tiếp cho chat hoặc execute.

| Method / route | Authorization | Mô tả |
|---|---|---|
| GET /health/ready | Public health check | Trả trạng thái ready của Agent Service. |
| POST /api/v1/agent/chat | Agent JWT + rate limit | Chạy hội thoại LLM/MCP; trả câu trả lời hoặc thẻ PendingAction chờ xác nhận. |
| POST /api/v1/agent-actions/{id}/execute | Agent JWT + session hiện hành | Claim action qua HR, thực hiện thao tác tương ứng qua Leave và ghi nhận kết quả. |
| /mcp | Agent JWT | MCP HTTP Stateless endpoint; không phải API nghiệp vụ cho Web client. |

### Chat request

Body nhận mảng `messages`:

    {
      "messages": [
        { "role": "user", "content": "Kiểm tra số dư phép năm nay của tôi" }
      ]
    }

Validation:
- Từ 1 đến 20 message; message cuối phải có role `user`.
- Role chỉ nhận `user` hoặc `assistant`.
- Mỗi message có nội dung từ 1 đến 2.000 ký tự.
- Chat giới hạn 12 request trong cửa sổ Redis cố định 60 giây, phân vùng theo employee ID hoặc IP fallback. Khi Redis lỗi hoặc chưa cấu hình, dùng in-memory limiter process-local thay vì mở traffic hoàn toàn. Khi vượt ngưỡng trả HTTP 429 cùng `Retry-After`.

Response thông thường:

    {
      "status": "completed",
      "text": "..."
    }

Response cần xác nhận thao tác:

    {
      "status": "awaiting_confirmation",
      "text": "...",
      "pendingAction": {
        "id": "...",
        "summary": "...",
        "expiresAtUtc": "...",
        "status": "Pending",
        "actionType": "LEAVE_CREATE",
        "decision": null
      }
    }

MCP công bố **18 tool** gồm **14 tool chỉ đọc** và **4 tool đề xuất**: `propose_create_leave_request`, `propose_cancel_leave_request`, `propose_approve_latest_leave_request`, `propose_leave_decision`. Bốn tool đề xuất ánh xạ vào ba `actionType`: `LEAVE_CREATE`, `LEAVE_CANCEL`, `LEAVE_DECISION` (duyệt đơn mới nhất và duyệt/từ chối đơn cụ thể cùng dùng `LEAVE_DECISION`). Danh mục kỹ thuật và giới hạn từng tool được duy trì tại [Agent design](architecture/AGENT_DESIGN.md). Web chỉ gọi HR confirm khi người dùng bấm nút trên thẻ; tin nhắn chat không phải xác nhận.

### Execute

Web chỉ gọi execute sau khi HR confirm thành công:
`POST /api/v1/agent-actions/{id}/execute`.

Agent claim action nguyên tử qua HR trước khi gọi Leave:
- `LEAVE_CREATE`: gọi API tạo đơn hiện có với idempotency key gắn với PendingAction.
- `LEAVE_CANCEL`: gọi API hủy đơn Pending của caller.
- `LEAVE_DECISION`: gọi API duyệt/từ chối đơn Pending trong phạm vi được phép.

Nếu kết quả downstream chưa xác định, API trả lỗi có mã `leave_result_unknown`; Web giữ nguyên action để đối soát lại bằng cùng action ID. Không tạo đề xuất mới cho đến khi trạng thái cũ được xác minh.

## 5. Lỗi HTTP

| Status | Ý nghĩa thường gặp |
|---:|---|
| 400 | Binding, pagination hoặc request format không hợp lệ |
| 401 | Thiếu/sai/hết hạn token hoặc credentials không hợp lệ |
| 403 | Thiếu permission/scope hoặc không thỏa authorization |
| 404 | Không tồn tại hoặc record ngoài data scope |
| 409 | Conflict trạng thái/unique/concurrency/nghiệp vụ |
| 422 | Validation nghiệp vụ thất bại |
| 503 | HR Service dependency không khả dụng |
| 500 | Lỗi không mong muốn; chi tiết chỉ có trong server log |

Application errors dùng Problem Details (application/problem+json). Client nên xử lý theo HTTP status và validation fields, không phụ thuộc title/detail như error code.

## 6. Chức năng chưa có

- Export/report backend riêng; KPI hiện tổng hợp từ các API hiện có.
- Notification API/backend delivery.
- Role/Permission catalog CRUD chưa có. React Role Assignment UI đã merge qua PR #27 và chỉ cấp/thu hồi Manager theo allowlist Self/Team; không phải UI quản trị grants tùy ý.
- API/worker đồng bộ tất cả LeaveBalance khi policy thay đổi.
