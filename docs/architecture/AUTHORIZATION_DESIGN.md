# Dynamic Authorization Design — V1

## 1. Mục tiêu và phạm vi

V1 thay thế dần phân quyền phụ thuộc Role enum bằng Dynamic RBAC kết hợp Resource-based Data Scope.

Mục tiêu:

- Thêm Role mới bằng dữ liệu trong HR_DB, không phải thêm enum hoặc viết nhánh if (role == ...).
- Một endpoint có thể phục vụ nhiều Role; backend tự kiểm tra Permission và Scope.
- Không trả dữ liệu ngoài phạm vi được cấp.
- Giữ quyền sở hữu dữ liệu: HR Service sở hữu HR_DB; Leave Service chỉ gọi HR Service qua HTTP, không truy cập trực tiếp HR_DB.
- Không thêm message broker hoặc cơ chế đồng bộ bất đồng bộ vào V1.

## 2. Nguồn dữ liệu và giao tiếp giữa service

HR Service là nguồn dữ liệu có thẩm quyền cho:

- Danh tính và trạng thái hoạt động của nhân viên.
- Role và Permission.
- Phòng ban và quan hệ quản lý hiện tại (Employee.ManagerId).

Leave Service sở hữu Leave_DB và không tạo bản sao quan hệ quản lý trong V1.

### Truy vấn danh sách

Khi Scope yêu cầu Team, Leave Service gọi HR Service một lần để lấy danh sách EmployeeId thuộc Team hiện tại, sau đó truyền danh sách này cho repository lọc trong SQL. Không gọi HR theo từng đơn.

Leave Team lookup dùng endpoint chuyên biệt `GET /api/v1/leave-scope/managers/{managerId}/employee-ids`. Endpoint chỉ trả ID, yêu cầu `leaves.read:Team` hoặc `leaves.decide:Team`, và chỉ cho phép người gọi truy vấn Team có `managerId` trùng employee ID trong JWT. Endpoint này không yêu cầu `employees.read`; quyền đọc hồ sơ nhân viên và quyền lấy ID để giới hạn Leave data được tách riêng.

### Quyết định phê duyệt

Khi Manager quyết định một đơn Pending, Leave Service gọi HR Service tại thời điểm quyết định để xác minh ManagerId hiện tại của nhân viên. Không dùng ApproverId snapshot hoặc dữ liệu cache để quyết định quyền.

Nếu HR Service không khả dụng, Leave Service trả 503 Dependency unavailable và không thay đổi trạng thái, số dư hoặc lịch sử đơn.

## 3. Schema authorization trong HR_DB

| Bảng | Trách nhiệm |
|---|---|
| Roles | Danh mục Role động |
| Permissions | Danh mục Permission dạng resource.action |
| UserRoles | Gán một hoặc nhiều Role cho nhân viên, hỗ trợ thời hạn và thu hồi |
| RolePermissions | Gán Permission cho Role |
| PermissionScopeRules | Danh mục Scope hợp lệ theo từng Permission |
| RolePermissionScopes | Gán Scope cho Role-Permission; khóa ngoại kép bảo đảm Permission được gán và Scope hợp lệ |
| AuthzAuditLog | Lưu người thực hiện, đối tượng bị thay đổi và giá trị trước/sau |

`Employee.Role` là trường enum legacy trong `Employees`, được giữ lại để tương thích trong giai đoạn chuyển đổi. Seeder dùng giá trị này để backfill assignment ban đầu vào `UserRoles`; sau backfill, nguồn xác định quyền backend là các UserRole assignment còn hiệu lực cùng Role/Permission/Scope trong database. Không được suy ra effective permission chỉ từ `Employee.Role`.

Hiện `Employee.Role` vẫn được dùng cho nhãn vai trò trong hồ sơ/danh sách, bộ lọc và thống kê nhân viên, DTO tạo/cập nhật, claim `role` tương thích trong JWT và một số kiểm tra nghiệp vụ legacy (ví dụ chặn đổi nhãn Manager khi còn direct reports). Giá trị này không tự đồng bộ với các Role assignment động được cấp qua `UserRoles`; hai nguồn có thể khác nhau. Các endpoint đã chuyển đổi và React permission-driven không dùng nó làm căn cứ authorization.

Scope được lưu dưới dạng chuỗi có constraint: Self, Team, Department, All. V1 chỉ bật các Scope đã được định nghĩa nghiệp vụ và đã được service hỗ trợ. Chưa cấp Department trước khi chốt quy tắc phòng ban hiện tại hay snapshot.

## 4. Hợp nhiều Role

- Effective permissions là hợp Permission của tất cả Role còn hiệu lực của User.
- Effective scopes của một Permission là hợp các Scope từ các Role có Permission đó.
- Không xếp hạng Scope bằng enum hoặc số thứ tự.
- Repository áp dụng hợp điều kiện bằng OR và luôn lọc trong SQL.
- Không có Permission hoặc không có Scope hợp lệ thì từ chối (fail closed).

## 5. Permission baseline

Permission sử dụng mã resource.action:

- employees.read
- employees.create
- employees.update
- employees.deactivate
- employees.password.reset
- leaves.read
- leaves.create
- leaves.decide
- leaves.cancel
- roles.manage
- departments.create, departments.update, departments.delete
- holidays.create, holidays.update, holidays.delete
- leave-policies.create, leave-policies.update
- leave-types.create, leave-types.update

V1 sử dụng leaves.decide cho cả approve và reject; thao tác quyết định vẫn ghi rõ trạng thái và Actor vào LeaveRequestHistory.

### Role và Scope được seed trong V1

Các Role hệ thống ban đầu là Employee, Manager, HR và Auditor. Bảng dưới đây là baseline quyền; Scope chỉ được hợp nhất giữa các Role mà người dùng đang sở hữu.

| Role | Permission | Scope |
|---|---|---|
| Employee | employees.read | Self |
| Employee | leaves.read | Self |
| Employee | leaves.create | Self |
| Employee | leaves.cancel | Self |
| Manager | employees.read | Self, Team |
| Manager | leaves.read | Self, Team |
| Manager | leaves.create | Self |
| Manager | leaves.cancel | Self |
| Manager | leaves.decide | Team |
| HR | employees.read | All |
| HR | employees.create | All |
| HR | employees.update | All |
| HR | employees.deactivate | All |
| HR | employees.password.reset | All |
| HR | leaves.read | All |
| HR | leaves.create | Self |
| HR | leaves.decide | All |
| HR | leaves.cancel | Self |
| HR | roles.manage | All |
| HR | departments.create, departments.update, departments.delete | All |
| HR | holidays.create, holidays.update, holidays.delete | All |
| HR | leave-policies.create, leave-policies.update | All |
| HR | leave-types.create, leave-types.update | All |
| Auditor | employees.read | All |
| Auditor | leaves.read | All |

Danh mục Scope hợp lệ của V1:

- employees.read: Self, Team, All.
- leaves.read: Self, Team, All.
- leaves.decide: Team, All.
- employees.create, employees.update, employees.deactivate, employees.password.reset, roles.manage: All.
- departments.create, departments.update, departments.delete: All.
- holidays.create, holidays.update, holidays.delete: All.
- leave-policies.create, leave-policies.update: All.
- leave-types.create, leave-types.update: All.
- leaves.create, leaves.cancel: Self.

Department chưa được cấp cho Permission nào trong V1. Chỉ mở Scope này sau khi chốt và triển khai quy tắc Department theo từng resource.

Backfill từ Employee.Role chỉ tạo UserRole nếu cặp EmployeeId/RoleId chưa từng tồn tại. Bản ghi đã thu hồi hoặc hết hạn không bị seeder tự động khôi phục; điều này bảo đảm khởi động lại ứng dụng không cấp lại quyền đã bị thu hồi. Seeder có thể chạy lặp lại mà không nhân bản Role, Permission, Scope hoặc Role assignment.

## 6. Authorization Service — trạng thái triển khai

Authorization Service nằm ở Application layer và chỉ đọc quyền hiệu lực qua IAuthorizationRepository.

Repository chỉ trả các cặp Permission/Scope khi đáp ứng toàn bộ điều kiện:

- Nhân viên đang hoạt động.
- UserRole chưa bị thu hồi.
- UserRole chưa hết hạn tại thời điểm truy vấn (ExpiresAtUtc > UTC now).
- Role đang hoạt động.
- Permission đang hoạt động.
- Role-Permission có Scope được gán.

Authorization Service hợp các Scope trùng Permission giữa nhiều Role, loại bỏ Scope trùng và mặc định không có quyền nếu không có Scope hợp lệ. V1 hiện hỗ trợ Self, Team và All; Department bị từ chối cho đến khi có bộ lọc thực thi theo từng resource.

Authorization Service đã được nối vào luồng phát access token của AuthenticationService. Cả login và refresh đều gọi lại GetEffectiveAuthorizationAsync trước khi phát JWT; refresh không sao chép claim perm từ access token cũ.

HR Employees API đã chuyển sang Permission + Scope:
- GET collection và GET theo ID dùng `employees.read`, giới hạn Self/Team/All.
- POST, PUT, deactivate và reset-password lần lượt yêu cầu `employees.create`, `employees.update`, `employees.deactivate` và `employees.password.reset` với Scope All.
- Trên nhánh `feature/consolidate-employees-team-api`, danh sách nhân viên và direct reports dùng chung `GET /api/v1/employees`. Thêm `directReportsOnly=true` để giới hạn direct reports đang active của caller; backend tự lấy employee ID từ JWT, bắt buộc `employees.read:Team`, và áp dụng chung search/filter/sort/pagination/`X-Total-Count`. Không nhận `managerId` từ client. Endpoint phân trang riêng `GET /api/v1/me/team` đã bị xóa; trang frontend `/my-team` vẫn tồn tại và gọi API dùng chung.
- EmployeeLookupController dùng `employees.read` cho tra cứu theo ID; với scope Team, chỉ tra cứu direct report đang active theo `ManagerId` hiện tại. Lookup ID kiểm tra quyền trên cùng employee snapshot vừa đọc để tránh race khi deactivate/reassign. Batch lookup áp dụng cùng active/current-manager rule. Scope All vẫn đọc được hồ sơ inactive. Service kiểm tra Self/Team/All từ perm, không đọc role claim.

Các thao tác ghi ở Departments, Holidays, LeavePolicies và LeaveTypes cũng dùng policy riêng: departments.create/update/delete, holidays.create/update/delete, leave-policies.create/update và leave-types.create/update; các policy ghi dùng Scope All. HR system role được seed đầy đủ các quyền này. Employee.Role enum vẫn là dữ liệu tương thích/backfill trong giai đoạn chuyển tiếp, nhưng không còn là điều kiện authorization cho các endpoint nêu trên. Đọc danh mục leave type với includeInactive cũng kiểm tra leave-types.update:All thay vì role claim.

Leave Service dựng LeaveAccess từ claim authz_v=1 và perm. LeaveRequestsController áp dụng policy theo từng hành động: leaves.read cho danh sách/lịch/chi tiết, leaves.read với Self hoặc All cho /mine, leaves.create:Self cho tạo, leaves.decide:Team hoặc All cho hộp chờ/approve/reject và leaves.cancel:Self cho hủy. LeaveRequestService và repository nhận LeaveAccess thay vì bool isHr. Danh sách, lịch và chi tiết đều lọc cùng quy tắc Self/Team/All; endpoint /mine luôn giới hạn EmployeeId của người gọi. All scope cho phép đọc toàn cục; Self/Team giới hạn theo quyền cụ thể.

Với leaves.decide:Team, hộp chờ gọi endpoint Leave Team scope của HR để lấy danh sách EmployeeId theo ManagerId hiện tại; endpoint chỉ trả ID và kiểm tra `leaves.decide:Team`. Với `leaves.read:Team`, danh sách và truy vấn chi tiết theo ID cũng dùng endpoint này và kiểm tra đúng permission đọc. Khi approve/reject, Leave Service gọi HR Service để xác minh nhân viên còn hoạt động và ManagerId hiện tại tại thời điểm quyết định; Repository yêu cầu kết quả xác minh này và không fallback sang ApproverId snapshot. Khi HR Service không khả dụng, thao tác phụ thuộc Team bị từ chối và không thay đổi dữ liệu. Với leaves.decide:All hoặc leaves.read:All, không cần lookup Team vì quyền đã bao phủ toàn cục.

Các endpoint đã chuyển sang Permission + Scope không sử dụng claim role để authorization. Role claim vẫn có thể được giữ tạm cho hiển thị UI hoặc controller ngoài phạm vi migration; mục tiêu là không dùng role claim trong quyết định truy cập nghiệp vụ.

### API quản lý gán Role

Các endpoint quản lý UserRoles:

- GET /api/v1/roles: trong workflow HR hiện tại chỉ trả Role `Manager` khi cấu hình catalog khớp đúng allowlist quyền Team.
- GET /api/v1/employees/{employeeId}/roles: xem các Role đang hiệu lực của nhân viên.
- POST /api/v1/employees/{employeeId}/roles: workflow HR chỉ cho gán `Manager` cho hồ sơ đang hoạt động có `Employee.Role = Manager`; không nhận role khác hoặc ExpiresAtUtc.
- DELETE /api/v1/employees/{employeeId}/roles/{roleCode}: workflow HR chỉ cho thu hồi `Manager`, không cho thu hồi Employee/HR/Auditor.

Toàn bộ endpoint yêu cầu `roles.manage:All` trong JWT và service đọc lại quyền hiện tại từ HR_DB trước khi thực hiện. Không cho phép thao tác trên tài khoản của chính người gọi. Người cấp phải có đủ Permission/Scope của role đích; `All` của người cấp bao phủ scope hẹp hơn của cùng permission.

**Allowlist Manager cho workflow này phải khớp chính xác** (không được thêm hoặc bớt grant):
- `employees.read:Self`, `employees.read:Team`.
- `leaves.read:Self`, `leaves.read:Team`.
- `leaves.create:Self`, `leaves.cancel:Self`.
- `leaves.decide:Team`.

Không cấp `roles.manage`, bất kỳ scope `All`, HR hoặc Auditor qua màn hình này. Backend fail closed nếu Role Manager trong catalog có grant khác allowlist. Không cộng dồn Manager nếu target đang có role đặc quyền khác. Manager không tự hết hạn; cần thu hồi chủ động sau khi bàn giao đội nhóm.

Khi thu hồi, backend từ chối nếu nhân viên còn direct reports đang hoạt động. Nếu hợp lệ, `UserRole.RevokedAtUtc`, `RevokedByEmployeeId` và `Employee.Role = Employee` được lưu trong cùng transaction; thao tác ghi `AuthzAuditLog`. Không thể sửa hạ phân loại hồ sơ Manager trong Employee CRUD khi RBAC Manager còn hiệu lực. Employee CRUD cũng không được dùng để tạo/nâng tài khoản HR; HR profile hiện có giữ phân loại read-only. Khi tạo bất kỳ nhân viên mới nào, EmployeeService tạo assignment baseline Employee trong cùng transaction với hồ sơ; nếu phân loại hồ sơ là Manager thì HR vẫn phải cấp RBAC Manager riêng qua workflow này. Vì employee đã có UserRole history, seeder không tự cấp Manager sau lần restart tiếp theo.

Các thao tác gán, gia hạn bản ghi hết hạn và thu hồi ghi `AuthzAuditLog` cùng lần SaveChanges với thay đổi UserRoles. API hiện không cung cấp CRUD Role/Permission catalog; tạo Role mới và chỉnh RolePermissions/RolePermissionScopes vẫn là phạm vi quản trị danh mục riêng.

Quyền trong access token đã phát không bị thay đổi tại chỗ. Login/refresh tiếp theo tính lại Permission từ UserRoles; access token cũ vẫn có hiệu lực đến khi hết hạn.

Các controller ghi Employees, Departments, Holidays, LeavePolicies, LeaveTypes và EmployeeLookupController đã chuyển sang policy theo Permission. Trong phạm vi HR/Leave endpoints của V1, không còn dùng [Authorize(Roles = "HR")] hay User.IsInRole("HR") để cấp quyền nghiệp vụ.

## 7. JWT và hiệu lực quyền

HR Service phát Permission và Scope hiệu lực vào JWT dưới dạng claim có cấu trúc và phiên bản schema:

- authz_v = 1.
- perm là một mảng JSON; mỗi phần tử có p là mã Permission và s là danh sách Scope.
- Ví dụ: [{"p":"leaves.read","s":["Self","Team"]}].
- Không có Permission hiệu lực thì không phát claim perm.
- Claim role được giữ tạm cho giao diện và các controller HR chưa chuyển đổi. Các endpoint đã chuyển sang Permission + Scope không sử dụng claim role để authorization. Mục tiêu cuối cùng của V1 vẫn là loại bỏ Role claim khỏi mọi quyết định authorization.

Login và refresh đều gọi lại AuthorizationService.GetEffectiveAuthorizationAsync trước khi phát token. Vì vậy sau khi Role bị thu hồi, access token phát lại từ refresh chỉ chứa Permission còn hiệu lực; không sao chép quyền từ token cũ.

Access JWT được kiểm tra cục bộ tại mỗi service. Thay đổi Role/Permission có hiệu lực khi access token mới được phát hành; thu hồi refresh token không vô hiệu hóa access token đã được cấp. V1 giữ access-token lifetime ngắn hiện có và ghi nhận giới hạn này.

## 8. Quy tắc Team

Một nhân viên chỉ đủ điều kiện được chọn làm ManagerId khi đang hoạt động và có UserRole hiệu lực cấp leaves.decide với Scope Team hoặc All; không kiểm tra Employee.Role enum.

Team được định nghĩa theo quan hệ quản lý hiện tại:

- Employees Team: Employees.ManagerId == ActorId.
- Leave Team: EmployeeId của đơn phải thuộc danh sách nhân viên hiện đang có ManagerId == ActorId trong HR Service. Leave Service nhận danh sách ID qua `GET /api/v1/leave-scope/managers/{managerId}/employee-ids`; đây là API chỉ phục vụ scope của Leave, không cấp quyền đọc hồ sơ nhân viên.

LeaveRequests.ApproverId là snapshot tại thời điểm tạo đơn, chỉ phục vụ lịch sử. Không dùng trường này làm điều kiện authorization hoặc Team filter.

## 9. Thứ tự triển khai V1

1. Thêm schema authorization và migration HR_DB; giữ tương thích Role enum.
2. Seed Role/Permission/Scope baseline và backfill UserRoles từ Employee.Role.
3. Thêm Authorization Service để hợp Permission và Scope, mặc định deny.
4. Phát perm claim từ HR login/refresh; cập nhật token tests.
5. Refactor HR Employees API sang Permission + Scope; dùng `directReportsOnly=true` cho direct reports và gỡ endpoint phân trang đội nhóm riêng.
6. Cung cấp API quản lý UserRoles có kiểm tra quyền hiện tại, chống leo thang đặc quyền, audit và bảo vệ quản trị viên cuối cùng.
7. Chuyển HR write endpoints và EmployeeLookupController sang policy Permission; chuyển Leave API/repository sang LeaveAccess từ perm, giữ HR lookup cho Team inbox và quyết định Team.
8. Chạy test HR/Leave và Web với skipped = 0; workload Approval sustained đã được đo bằng `constant-vus` ở 50 và 150 VU × 5 phút. Mức đánh giá hiện dừng tại 150 VU, không mở rộng tải hoặc soak test.

Outbox, asynchronous read model, backfill/reconciliation giữa hai service không thuộc V1; chỉ xem xét nếu benchmark chứng minh HTTP lookup là nút thắt.

## 10. Ràng buộc bảo mật

- Không cho phép gán Role hoặc Permission vượt quá quyền người cấp.
- Không cho phép người dùng tự cấp quyền cho chính mình.
- Không xóa quản trị viên cuối cùng.
- Ghi audit cho thay đổi Role/Permission/Scope.
- Không trả PasswordHash hoặc entity trực tiếp.
- Resource không tồn tại hoặc ngoài quyền có thể trả 404 để tránh lộ sự tồn tại; thiếu permission trả 403.
- Không tin cậy role/scope do client gửi trong query hoặc body.


## As-built boundary và phần chưa triển khai (27/11/2026)

### Đã có
- HR_DB có bảy bảng Dynamic Authorization: `Roles`, `Permissions`, `UserRoles`, `RolePermissions`, `PermissionScopeRules`, `RolePermissionScopes`, `AuthzAuditLog`.
- AuthorizationSeeder seed baseline Employee, Manager, HR, Auditor và permission/scope; chỉ backfill từ `Employee.Role` khi nhân viên chưa có bất kỳ UserRole history nào. Khi đã có assignment (kể cả revoked/expired), seeder không suy diễn/cấp thêm role từ trường legacy.
- Login/refresh tính lại quyền và phát `authz_v=1` cùng claim `perm`.
- HR/Leave API và React menu, route guard, action đã dùng Permission + Scope; backend là lớp enforcement cuối cùng.
- Backend có API xem/gán/thu hồi UserRole assignment; grant/revoke dùng transaction, kiểm tra quyền hiện tại của actor, chống self-grant và privilege escalation, bảo vệ quản trị viên cuối cùng, đồng thời ghi audit.
- Danh sách nhân viên và direct reports đã hợp nhất qua `GET /api/v1/employees` với `directReportsOnly=true` trong [PR #19](https://github.com/OlYVER1337/hr-leave-management/pull/19); route cũ `GET /api/v1/me/team` đã bị loại khỏi controller/runtime/OpenAPI. Manager direct-report request đã được xác nhận HTTP 200 với `managerId` khớp JWT `sub` trên HR Bench.

### Giới hạn hiện tại
- Chưa có API/UI CRUD catalog để tạo Role tùy ý, activate/deactivate Role/Permission hoặc chỉnh `RolePermissions`/`RolePermissionScopes`.
- React Role Assignment UI đã merge qua [PR #27](https://github.com/OlYVER1337/hr-leave-management/pull/27). UI chỉ cấp/thu hồi Manager theo allowlist Self/Team ở trên; không cấp HR/Auditor/All. CRUD Role/Permission catalog tùy ý vẫn chưa có.
- `Employee.Role` và JWT Role claim legacy vẫn được giữ cho nhãn hiển thị/tương thích, lọc/thống kê, DTO và backfill; không phải nguồn authorization. Trong workflow HR Manager mới, hồ sơ phải được phân loại Manager trước khi gán RBAC Manager; khi thu hồi RBAC Manager hợp lệ, service đồng bộ hồ sơ về Employee trong cùng transaction. Các thay đổi ngoài workflow này không tự đồng bộ.
- Department scope có trong schema nhưng chưa có bộ lọc dữ liệu được triển khai.
- Access JWT đã phát không bị thu hồi tức thời khi gán/thu hồi Role hoặc deactivate; token cũ còn hiệu lực đến expiry. Login/refresh tiếp theo mới tính quyền hiện tại.

Chưa mô tả V1 là hệ thống CRUD Role/Permission tùy ý end-to-end cho tới khi catalog management được triển khai.


### Trạng thái source sau merge

Dynamic Authorization V1 đã được tích hợp vào `master` qua PR #6. Permission-driven React UI được tích hợp qua [PR #18](https://github.com/OlYVER1337/hr-leave-management/pull/18); Role Assignment UI Manager được tích hợp qua [PR #27](https://github.com/OlYVER1337/hr-leave-management/pull/27), merge commit `7b2d876fa091bdf60c387a94b9b429b322aaf597`. React dùng permission/scope từ JWT cho menu, route và action; Role legacy chỉ còn vai trò tương thích/hiển thị.

Việc gộp direct reports vào `GET /api/v1/employees?directReportsOnly=true` đã merge qua PR #19. Role Assignment UI Manager đã merge qua PR #27; Department scope và Role/Permission catalog CRUD vẫn là các giới hạn riêng.

## Benchmark Approval sustained — 25/11/2026

PR #13 bổ sung workload `constant-vus` trong `scripts/load-test/approval-sustained.js`. Kết quả 50 VU và 150 VU, seed, metadata và giới hạn evidence được lưu tại [benchmark results](../testing/dynamic-authorization-benchmark-results.md) và `../testing/evidence/dynamic-authorization/`.

| Mức tải | Completed approvals | Throughput | P95 | Error rate |
|---|---:|---:|---:|---:|
| 50 VU × 5 phút | 14.688 | 48,96/s | 32,0955 ms | 0% |
| 150 VU × 5 phút | 43.622 | 145,41/s | 46,40 ms | 0% |

150 VU là mức cuối cùng của riêng workload `constant-vus` trong đợt đánh giá 25/11. Kết quả này là benchmark local, không chứng minh production capacity; SHA của lượt 150 VU không trùng PR head tại thời điểm rà soát, HR/Leave image IDs chưa được thu thập và summary JSON không thay thế raw k6 observations. Đây không phải cặp benchmark arrival-rate 50/100 VU ngày 26/11: cặp mới dùng source SHA `d34ca9100f1db34261b7792dcc2058855bcd29aa`, cùng immutable image IDs, 5.000 × 20 seed và hoàn tất 15.000/15.000 approvals ở mỗi pool với 0 dropped/0 errors. Xem [benchmark results, Mục 15](../testing/dynamic-authorization-benchmark-results.md#15-approval-constant-arrival-rate--kết-quả-xác-nhận-cuối-cùng-26112026). Chưa có CPU/RAM và SQL telemetry đồng bộ để kết luận bottleneck hoặc production capacity.


## 15. Agent endpoint access bằng Authorization Policy

Agent không dùng danh sách URL/method viết thủ công trong `AgentAudienceGateMiddleware`. Mỗi endpoint chỉ khai báo **một policy**. Khi endpoint đồng thời cần Agent Access và permission nghiệp vụ, dùng policy ghép có tiền tố `agent:accessible:`; `AgentAccessiblePolicyProvider` lấy policy permission hiện có và kết hợp requirement tương ứng.

Ví dụ:
- HR: `[Authorize(Policy = AgentPolicies.AccessibleEmployeesRead)]` ghép Agent Session validation với `PermissionPolicies.EmployeesRead`.
- Leave: `[Authorize(Policy = AgentPolicies.LeavesRead)]` ghép Agent Access marker với `LeavePermissionPolicies.LeavesRead`.
- Endpoint chỉ có kiểm tra nghiệp vụ nội bộ hoặc inline scope validation có thể dùng `[Authorize(Policy = AgentPolicies.Accessible)]`.

Chi tiết:
- HR Service: composed policy thêm `AgentSessionRequirement` và tái sử dụng `AgentSessionAuthorizationHandler`. HR JWT được requirement cho qua để tiếp tục qua permission policy; Agent JWT phải vượt qua `AgentSessionService.IsCurrentAsync` để xác minh session, trạng thái nhân viên và effective grants hiện tại.
- Leave Service: composed policy bọc policy permission hiện có. Middleware nhận diện policy theo tiền tố `agent:accessible:`, sau đó gọi HR `GET /api/v1/agent-sessions/current` cho Agent JWT; HR tiếp tục là nguồn xác thực Session.
- Endpoint chỉ dành cho Agent, như `GET /api/v1/agent-sessions/current`, dùng policy riêng `AgentPolicies.AgentSession`. Các action của `PendingAgentActionsController` cũng chỉ có một policy ở cấp action: `CreateLeave`, `CancelLeave`, `DecideLeave` kết hợp Agent Bearer scheme, Session requirement và permission tương ứng; `Confirm`, `Cancel`, `Claim`, `Result` dùng `AgentSession` để yêu cầu Agent Session. Không còn Session policy ở cấp Controller nên không chạy kiểm tra Session hai lần.
- Các policy `CreateLeave`, `CancelLeave`, `DecideLeave` tự kết hợp kiểm tra Agent Session và permission; từng action chỉ cần một `[Authorize]`.
- Cả hai Gate middleware chạy sau Routing và Authentication, trước Authorization. Gate chỉ xác định endpoint có được Agent truy cập; permission/scope policy vẫn quyết định dữ liệu và thao tác nghiệp vụ.
- Agent Bearer JWT phải có `aud=agent` và `token_use=agent`; `token_use` được kiểm tra sau khi chữ ký, issuer và audience đã được xác thực.
- Không gắn policy Agent ở cấp Controller nếu Controller có action không dành cho Agent.
- Thêm endpoint Agent mới chỉ cần chọn policy ghép tương ứng hoặc policy `Accessible`; không cần sửa URL allowlist trong middleware.
