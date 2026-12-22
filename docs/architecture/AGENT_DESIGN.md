# Thiết kế tích hợp Agent — implementation hiện tại

**Trạng thái source:** Agent HR Leave đã được tích hợp vào master qua PR #31, squash commit 645f925e8ec65fd20800b478a6ea6cf58a6ab79a ngày 10/12/2026. Tài liệu mô tả implementation đã merge; các thay đổi MCP cache, downstream split và memory prompt sau đó vẫn cần được ghi ngày/source SHA khi chạy regression tiếp theo.

**Kiểm thử:** Bằng chứng lịch sử: Agent Service đạt 282/282 tests trên SHA b1a8a709648c0773d4fe82e7ea0d99e208055e24; HR Service đạt 245/245 và Leave Service đạt 182/182 trên SHA a8e7b24013a0ea331ac8ad7965fbe3fccea0e794. Đây là kết quả của các lượt chạy riêng cho bản trước đó, không phải full regression cho source hiện tại. Khi cập nhật source, chạy lại từng solution trên cùng checkout, ghi SHA và lưu kết quả test/TRX.

**Phạm vi hiện tại:** Agent dùng Gemini qua Agent Service và MCP Stateless, công bố 18 tools gồm 14 tool chỉ đọc và 4 tool đề xuất thao tác: tạo đơn, hủy đơn Pending của caller, duyệt đơn Pending mới nhất và duyệt/từ chối một đơn đã xác định. Không có RAG, vector database hoặc database riêng cho Agent.

**Lịch sử phạm vi:** PR #31 ban đầu tập trung vào đề xuất tạo đơn nghỉ. Hủy đơn và quyết định đơn được bổ sung sau đó qua migration 20261204050000_AllowLeaveCancelAgentActions và 20261204100000_AddLeaveDecisionAgentActions.
---

## 1. Mục tiêu và phạm vi

Agent hỗ trợ người dùng thao tác bằng tiếng Việt tự nhiên qua khung chat nổi trên Web:

- Tra cứu số dư phép của chính người đang đăng nhập; kết quả có số được cấp, đã dùng, đang chờ và còn lại theo từng loại nghỉ.
- Tra cứu đơn nghỉ cá nhân, lịch nghỉ cá nhân, chi tiết đơn và lịch sử xử lý.
- Tra cứu đơn nghỉ của nhân viên khác, hồ sơ nhân viên, thống kê nhân sự, inbox phê duyệt và tổng hợp đơn nghỉ khi permission/scope cho phép.
- Tra cứu lịch ngày lễ HR và các phiên bản chính sách nghỉ.
- Kiểm tra một ngày/khoảng ngày theo lịch HR, ngày làm việc và đơn nghỉ trùng.
- Chuẩn bị đề xuất tạo đơn, hủy đơn của chính người dùng hoặc duyệt/từ chối đơn Pending trong phạm vi quản lý.

Agent không có permission độc lập. HR và Leave vẫn là nguồn quyết định quyền, dữ liệu và quy tắc nghiệp vụ. Mọi thao tác ghi phải qua PendingAgentAction và nút xác nhận trên thẻ; nội dung chat như “xác nhận” không tự thực thi thao tác.

## 2. Nguyên lý

1. LLM hiểu ý định, duy trì ngữ cảnh và chọn tool; không dùng danh sách từ khóa để chặn hoặc định tuyến yêu cầu trước LLM.
2. Tool chỉ gọi API nghiệp vụ hiện có của HR/Leave. Agent không truy cập database trực tiếp, không tự tính số dư và không tự quyết định quyền.
3. Tool read-only không thay đổi trạng thái đơn. Các tool có tiền tố `propose_` chỉ chuẩn bị PendingAgentAction, không thực thi thao tác nghiệp vụ.
4. Backend xác minh lại quyền, trạng thái đơn, lịch, chính sách và số dư ở thời điểm cần thiết. Kết quả tra cứu trước đó không thay thế validation khi tạo đề xuất hoặc thực thi.
5. Đề xuất chỉ được xác nhận bằng nút trên thẻ. Web gọi HR để xác nhận action; sau đó mới gọi Agent execute.
6. Nếu kết quả execute không xác định do timeout/lỗi tạm thời, UI giữ nguyên action để đối soát lại bằng chính action đó; không tạo đề xuất mới.
7. LLM không nhận Human JWT, Agent JWT, signing key hoặc session secret. Tool result có thể chứa request ID nội bộ cần thiết để gọi tiếp tool chi tiết/hủy/duyệt; ID này chỉ dùng trong orchestration và không được hiển thị cho người dùng. Dữ liệu nhân viên chỉ được trả về trong scope mà HR/Leave cho phép.
8. MCP được host trong AgentService.Api và dùng HTTP Stateless. Mỗi request mang Bearer Agent token đã xác thực.
9. Không dùng RAG hoặc vector search cho dữ liệu giao dịch. Số dư, đơn nghỉ, chính sách và lịch đều lấy từ API authoritative tương ứng.

## 3. Thành phần và trách nhiệm

| Thành phần | Trách nhiệm |
|---|---|
| React Web | Nút chat nổi, transcript, thẻ kết quả, thẻ đề xuất và nút xác nhận/hủy/đối soát. Lưu Agent token trong component memory; lưu tối đa 20 tin nhắn chat trong `sessionStorage` của phiên trình duyệt; gọi Agent qua `/agent-api`. |
| AgentService.Api | Xác thực Agent JWT, kiểm tra session hiện hành, quản lý Agent Loop, gọi Gemini, MCP client, execute action và rate limit chat. |
| MCP server | Được host cùng AgentService.Api tại `/mcp`, Stateless HTTP; công bố 18 tool nghiệp vụ. |
| MCP client | Lấy tool list và gọi tools; chuyển tiếp Authorization của request hiện tại; reuse pooled `IHttpClientFactory` client. MCP session/tool object được cache tối đa 5 phút theo hash Bearer, không lưu Bearer thô. |
| Gemini | Hiểu ngôn ngữ tự nhiên, lựa chọn tool và soạn câu trả lời tiếng Việt. Không thực hiện ghi dữ liệu trực tiếp. |
| HR Service | Phát/thu hồi Agent session; lưu PendingAgentActions; kiểm tra grants, người dùng, session, expiry, xác nhận và claim thực thi. |
| Leave Service | Nguồn authoritative cho số dư, đơn nghỉ, lịch, lịch sử và các thao tác create/cancel/decision. |
| SQL Server | HR_DB lưu AgentSessions/PendingAgentActions cùng dữ liệu HR; Leave_DB tiếp tục lưu LeaveRequests, LeaveBalances, allocations và history. Không có database Agent thứ ba. |

Web/Nginx proxy `/agent-api/*` tới Agent Service. Agent gọi HR và Leave qua HTTP nội bộ với Bearer Agent token; không gọi trực tiếp DbContext hoặc repository của hai service.

### Ngữ cảnh hội thoại

- Mỗi lượt chat gửi tối đa 20 tin nhắn `user`/`assistant` gần nhất tới AgentLoop.
- Transcript được giữ trong `sessionStorage` để không mất khi refresh trang trong cùng phiên trình duyệt, nhưng được xóa khi đăng xuất hoặc hết phiên đăng nhập.
- Agent tự liên kết tham chiếu nhân viên trong transcript; nếu tham chiếu mơ hồ hoặc có nhiều nhân viên, Agent phải hỏi lại thay vì đoán.
- Không lưu transcript, nhân viên hoặc mã nhân viên trong database Agent. Không sử dụng dữ liệu của phiên chat cũ sau khi phiên trình duyệt kết thúc.

### Giới hạn tần suất chat

- Chỉ endpoint `POST /api/v1/agent/chat` áp dụng rate limit.
- Implement Redis dùng cửa sổ cố định 60 giây; tối đa 12 request trong cửa sổ, phân vùng theo employee ID hoặc IP fallback. Khi hết quota, API trả HTTP 429 cùng header `Retry-After`.
- Limiter chat sử dụng Redis cho deployment nhiều replica; cửa sổ được chia sẻ theo employee ID hoặc remote IP khi không có JWT claim. Implement hiện tại dùng Lua `INCR + EXPIRE` với cửa sổ 60 giây và giới hạn 12 request.
- Redis Lua script tăng số request và TTL atomically trong key `agent:chat:rate:<partition>`.
- Khi Redis không khả dụng, Agent chuyển sang in-memory limiter fallback cho process hiện tại, ghi log, và vẫn giữ giới hạn 12 request trong cửa sổ cục bộ thay vì cho request chạy không giới hạn.
- Nếu Redis chưa được cấu hình, Agent sử dụng in-memory limiter làm fallback; fallback này chỉ áp dụng trong từng tiến trình.
- Endpoint execute và MCP không dùng chính sách rate limit chat này.

## 4. Danh mục MCP tools hiện tại

Agent hiện công bố **18 tool**. Backend tiếp tục áp dụng permission/scope trên các API đích; danh sách tool không phải danh sách quyền được cấp cho mọi tài khoản.

| Nhóm | Tool | Công dụng và giới hạn chính |
|---|---|---|
| Ngày và lịch | `get_hr_holidays` | Đọc ngày lễ HR đã cấu hình trong khoảng tối đa 366 ngày. |
| Ngày và lịch | `check_working_day_calendar` | Tra cứu lịch HR cho một ngày/khoảng ngày cụ thể, kể cả ngày quá khứ; trả ngày làm việc, ngày không làm việc và đơn nghỉ trùng thuộc scope được phép. |
| Ngày và lịch | `check_my_leave_window` | Kiểm tra độc lập khoảng nghỉ từ hôm nay trở đi của caller; chọn workingDays hoặc endDate. Chỉ dùng khi người dùng muốn xem lịch/ngày quay lại/đơn trùng; không phải bước bắt buộc trước khi tạo đề xuất. |
| Ngày và lịch | `get_my_leave_calendar` | Tra cứu lịch nghỉ của chính caller, tối đa 62 ngày. |
| Chính sách và số dư | `get_leave_policies` | Tra cứu các phiên bản chính sách HR theo năm; bỏ trống year để dùng năm hiện tại. |
| Chính sách và số dư | `get_my_balances` | Tra cứu số dư của caller; bỏ trống year để dùng năm hiện tại. `status=no_data` nghĩa là chưa có dữ liệu, không phải số dư bằng 0. |
| Nhân viên | `search_employee_information` | Tra cứu hồ sơ theo họ tên/mã nhân viên; yêu cầu employees.read Team hoặc All. Nếu trùng tên phải hỏi người dùng chọn, không tự chọn. |
| Nhân viên | `list_managed_employees` | Liệt kê nhân viên trực tiếp trong scope Team/All bằng `directReportsOnly=true`; dùng cho câu hỏi danh sách hoặc “những người tôi phụ trách”. |
| Nhân viên | `get_employee_summary` | Thống kê nhân sự qua HR overview; yêu cầu employees.read Team hoặc All. Số liệu Team và All phải được diễn giải đúng phạm vi. |
| Đơn nghỉ | `get_my_leave_requests` | Tra cứu đơn của caller, lọc trạng thái tùy chọn; mặc định 10 và tối đa 20 đơn mới nhất. ID trả về chỉ dùng nội bộ để gọi tool tiếp theo, không hiển thị cho người dùng. Không suy luận tổng số từ số dòng trả về. |
| Đơn nghỉ | `search_employee_leave_requests` | Tìm đơn theo nhân viên trong scope cho phép; mặc định 10, tối đa 20. Cần bộ lọc trạng thái/loại/khoảng ngày; ngoại lệ `recent=true` cho yêu cầu đơn gần đây/mới nhất. Hỏi chọn theo mã nếu trùng tên; ID đơn chỉ dùng nội bộ, không hiển thị. |
| Đơn nghỉ | `get_leave_request_details` | Đọc chi tiết và lịch sử xử lý của một đơn đã được tra cứu; backend xác minh scope. |
| Đơn nghỉ | `get_leave_request_summary` | Thống kê đơn và số nhân viên duy nhất theo Pending/Approved/Rejected/Cancelled; có thể lọc khoảng ngày giao với thời gian nghỉ hoặc một trạng thái. `leaves.read` và `leaves.decide` được áp dụng theo từng metric; chỉ gọi là toàn hệ thống khi scope tương ứng là All. |
| Phê duyệt | `get_pending_leave_approvals` | Đọc tối đa 20 đơn Pending trong inbox của caller có leaves.decide Team hoặc All. |
| Phê duyệt | `propose_approve_latest_leave_request` | Chuẩn bị đề xuất duyệt đơn Pending mới nhất trong inbox; không thực thi trước khi xác nhận. |
| Phê duyệt | `propose_leave_decision` | Chuẩn bị đề xuất approve/reject một đơn Pending đã xác định; ghi chú tùy chọn. |
| Thao tác cá nhân | `propose_cancel_leave_request` | Chuẩn bị đề xuất hủy đơn Pending của chính caller; không hủy trực tiếp. |
| Thao tác cá nhân | `propose_create_leave_request` | Kiểm tra dữ liệu nghỉ và chuẩn bị đề xuất tạo đơn của caller; không tạo LeaveRequest trực tiếp. |

### Quy tắc nghiệp vụ cho model

- Khi hỏi năm nay/năm hiện tại, gọi `get_my_balances` không truyền year. Không tự đặt quota; SICK có thể có hạn mức theo chính sách HR, còn UNPAID không có quota năm.
- Khi hỏi đơn của người khác, phải xác định nhân viên và có bộ lọc trước khi gọi `search_employee_leave_requests`. Nếu tên trùng, hỏi chọn theo mã nhân viên.
- Khi hỏi danh sách nhân viên trực tiếp, nhân viên được quản lý/phụ trách hoặc “gồm những ai”, phải dùng `list_managed_employees`. Không thay danh sách bằng tổng số hoặc department summary.
- Không suy luận thống kê toàn hệ thống từ danh sách có giới hạn. Phải dùng summary tool và nói rõ scope.
- Khi duyệt đơn cụ thể, phải xác định đúng một đơn Pending. Yêu cầu duyệt đơn mới nhất không nêu nhân viên có thể dùng tool đề xuất đơn mới nhất; nếu nhiều đơn phù hợp thì hỏi người dùng, không tự chọn.
- Khi tạo nghỉ, chỉ suy luận loại nghỉ nếu có dấu hiệu rõ: lý do ốm/sốt là SICK; nếu người dùng nêu rõ ANNUAL thì giữ ANNUAL; UNPAID chỉ chọn khi người dùng nói rõ hoặc xác nhận.
- Ngày hiện tại, ngày mai, ngày mốt và lịch tuần được chèn vào system prompt theo UTC+07 bởi `VietnameseDateContext`; không còn MCP tool `get_today`. Agent chuẩn hóa ngày về ISO yyyy-MM-dd, nhưng không tự tính working days, ngày lễ, ngày quay lại hoặc số dư.
- Trước khi gọi MCP, Agent chuẩn hóa các tham số ngày cho toàn bộ tool có bộ lọc ngày; chấp nhận ISO, d/M, d-M, d tháng m và ngày tương đối phổ biến. Khoảng ngày tường minh như "từ ngày X đến ngày Y" hoặc "X - Y" được giữ nguyên hai đầu mút; Agent không đổi thành workingDays và không tự kéo dài qua cuối tuần/ngày lễ.
- Với yêu cầu nghỉ tương lai không ghi năm, nếu tháng đã qua trong năm hiện tại thì dùng lần xuất hiện kế tiếp; năm ghi rõ trong ngày hoặc ngữ cảnh gần nhất không bị tự động thay đổi. Tra cứu/lọc lịch vẫn dùng năm hiện tại khi thiếu năm.
- Khi người dùng chỉ nêu thời lượng, Agent mới truyền workingDays để Leave Service tự tính endDate theo lịch HR. Khoảng ngày có 0 ngày làm việc vẫn trả chi tiết cuối tuần/ngày lễ ở bước kiểm tra; Validate/Create vẫn từ chối tạo đơn 0 ngày công.
- Lý do tạo đơn phải có căn cứ từ nội dung người dùng. Agent chặn lý do trống hoặc placeholder tự suy diễn như "lý do việc cá nhân"; cần hỏi lại trước khi tạo PendingAgentAction.
- `check_my_leave_window` chỉ phục vụ tra cứu khoảng nghỉ độc lập; `propose_create_leave_request` tự kiểm tra lịch HR, ngày làm việc, số dư và đơn trùng nên không gọi trước công cụ kiểm tra này. Kết quả lịch/đơn có cấu trúc được Agent format trước khi trả người dùng.
- Mọi câu trả lời phải ngắn gọn, dùng tiếng Việt; không lộ UUID, token, API name hoặc thông tin nội bộ. Danh sách đơn hiển thị loại nghỉ, khoảng ngày, số ngày làm việc, trạng thái và lý do; không hiển thị ID dù ID có trong tool result để orchestration. Chi tiết đơn và các mốc history trình bày thành các dòng riêng.

## 5. Agent Loop

1. Nhận từ 1 đến 20 message; message cuối phải là user; mỗi message có role user/assistant và nội dung 1–2.000 ký tự.
2. Kết nối MCP Stateless bằng Authorization hiện tại và lấy danh sách tools.
3. Gửi system prompt, tối đa 20 message hội thoại và tool list cho Gemini qua `IChatClient`.
4. Với tool call, kiểm tra tool name/arguments; chạy tool qua MCP và append kết quả role=tool đúng tool call.
5. Phân loại lỗi model, lỗi MCP/transport và lỗi nghiệp vụ; không biến lỗi hệ thống thành câu hỏi bổ sung thông tin.
6. Nếu một trong bốn tool đề xuất tạo/hủy/duyệt/từ chối trả về PendingAction hợp lệ, dừng loop và trả `awaiting_confirmation` cùng thẻ đề xuất.
7. Nếu model trả câu trả lời thông thường, trả `completed`. Nếu output bị cắt hoặc vượt MaxIterations, trả lỗi có mã an toàn.

Host mặc định `Agent:MaxIterations=12`, `Agent:MaxToolCalls=12` và `Agent:Temperature=0` trong `appsettings.json`. Effective limit được clamp tối đa 12. Docker Compose có thể ghi đè MaxIterations qua `AGENT_MAX_ITERATIONS` (mặc định 12) và Temperature qua `AGENT_TEMPERATURE` (mặc định 0). Mỗi chat request nhận tối đa 20 message; mỗi message tối đa 2.000 ký tự; LLM output giới hạn 512 token mỗi lượt. LLM inference và tool chỉ đọc có thể retry tối đa 2 lần với lỗi tạm thời; tool ghi không retry tự động.

## 6. Tạo và xác minh Agent session

1. Người dùng đăng nhập Web bằng Human JWT và mở khung Agent.
2. Web gọi HR `POST /api/v1/agent-sessions` bằng Human JWT.
3. HR kiểm tra employee active và quyền hiện hành. Có thể tạo phiên nếu user có ít nhất một quyền được hỗ trợ: leaves.read Self/Team/All, leaves.create Self, leaves.cancel Self hoặc leaves.decide Team/All.
4. HR lưu AgentSessions, ghi AuthzAuditLog và cấp Agent JWT chứa `aud=agent`, `token_use=agent`, `sid` và permission/scope hiện hành.
5. Web giữ token trong memory, gửi Bearer token cho Agent chat/execute và HR action endpoints.

Thời hạn mặc định: Agent token 15 phút; PendingAgentAction 5 phút. **Human JWT chỉ dùng để gọi HR `POST /api/v1/agent-sessions` và `POST /api/v1/agent-sessions/revoke`.** Chat, MCP `/mcp`, execute và các downstream Agent endpoints được đánh dấu bằng Agent Access Policy bắt buộc Agent JWT có `aud=agent` và `token_use=agent`; không có fallback dùng Human access token qua proxy. `AgentSessionMiddleware` từ chối token sai/thiếu `token_use=agent` bằng HTTP 401 rồi gọi HR `GET /api/v1/agent-sessions/current` ở mỗi request. HR `AgentSessionService.IsCurrentAsync` kiểm tra session còn hiệu lực, đọc effective grants hiện tại và so sánh với grants trong token; nếu grants thay đổi, HR thu hồi toàn bộ Agent session. Bằng chứng test trong source gồm `IsCurrentAsync_RevokesAllSessionsWhenEffectivePermissionsChange`, `IsCurrentAsync_RejectsActiveSessionWhenManagerApprovalGrantWasRemoved`, `IsCurrentAsync_ReturnsFalseWhenSessionHasBeenRevoked` và `AgentSessionMiddlewareTests.InvokeAsync_RejectsRevokedOrUnauthorizedAgentSession`. Hành vi này đã được triển khai và có test. Bằng chứng lịch sử Agent 282/282 trên SHA b1a8a709648c0773d4fe82e7ea0d99e208055e24 thuộc bản trước đó; chạy lại solution và lưu kết quả/TRX cùng SHA source hiện tại trước khi nghiệm thu.

Lưu ý: khả năng tra cứu nhân viên khác/thống kê nhân sự vẫn cần employees.read Team/All riêng; quyền tạo Agent session không tự cấp employees.read.

## 7. Luồng đọc và luồng thao tác

### Tra cứu

- Balance: `get_my_balances` đọc dữ liệu Leave sau khi đồng bộ PolicyDays authoritative từ HR.
- Tra cứu đơn: dùng get_my_leave_requests hoặc search_employee_leave_requests tùy đối tượng; truy vấn chi tiết dùng get_leave_request_details với ID từ kết quả hợp lệ.
- Hồ sơ/thống kê: dùng search_employee_information/get_employee_summary/list_managed_employees và tuân theo employees.read scope.
- Inbox/tổng hợp đơn: dùng get_pending_leave_approvals/get_leave_request_summary; backend áp dụng decision/read scope tương ứng.
- Lịch/policy: dùng get_my_leave_calendar, check_working_day_calendar, get_hr_holidays hoặc get_leave_policies theo đúng câu hỏi và giới hạn khoảng ngày.

### Tạo, hủy và quyết định đơn

1. LLM thu thập ngữ cảnh và gọi đúng một trong bốn tool đề xuất:
   - `propose_create_leave_request`: nghỉ của caller, leaves.create Self.
   - `propose_cancel_leave_request`: đơn Pending của caller, leaves.cancel Self.
   - `propose_leave_decision` hoặc `propose_approve_latest_leave_request`: đơn Pending trong phạm vi leaves.decide Team/All.
2. HR tạo PendingAgentAction và trả thẻ chứa loại thao tác, tóm tắt, ngày/loại nghỉ/nhân viên phù hợp và thời hạn.
3. Người dùng kiểm tra thẻ và bấm nút xác nhận phù hợp. Gõ “xác nhận” trong chat không gọi confirm/execute.
4. Web gọi HR `POST /api/v1/agent-actions/{id}/confirm`. HR xác minh employee, sid, expiry và trạng thái.
5. Web gọi Agent `POST /api/v1/agent-actions/{id}/execute`. Agent claim action nguyên tử qua HR trước khi gọi Leave Service.
6. Leave Service xác minh nghiệp vụ và permission lần cuối; Agent ghi kết quả action về HR rồi cập nhật thẻ.
7. Nếu kết quả chưa xác định, thẻ hỗ trợ “Thử đối soát lại” bằng chính action ID; không tạo action khác.

Create gọi Leave POST /api/v1/leave-requests với idempotency key của PendingAction. Cancel gọi endpoint cancel hiện có; approve/reject gọi PATCH /api/v1/leave-requests/{id}/decision. Agent không thay thế workflow hoặc validation của Leave Service.

## 8. Trạng thái PendingAgentAction

    Pending --confirm button--> Confirmed
    Pending --cancel / revoke session--> Cancelled
    Pending --expiry--> Expired
    Confirmed --atomic claim--> Executing
    Executing --success--> Succeeded
    Executing --definitive business failure--> Failed
    Executing --uncertain downstream result--> OutcomeUnknown
    OutcomeUnknown --reconcile same action--> Executing

HR lưu các trạng thái Pending, Confirmed, Executing, OutcomeUnknown, Cancelled, Expired, Succeeded và Failed. Claim dùng cập nhật có điều kiện; action đang Executing có lease để có thể đối soát khi request trước không hoàn tất. Execute không tự gửi lại thao tác ghi chỉ vì timeout; trạng thái chưa rõ phải được đối soát bằng cùng action.

## 9. Dữ liệu và idempotency

**HR_DB**

| Bảng | Vai trò |
|---|---|
| AgentSessions | Sid, EmployeeId, CreatedAtUtc, ExpiresAtUtc, RevokedAtUtc; gắn phiên Agent với người dùng. |
| PendingAgentActions | EmployeeId, SessionSid, ActionType, Payload, Summary, Status, ExpiresAtUtc, ConfirmedAtUtc, ExecutionStartedAtUtc, LeaveRequestId, ResultCode. |

**Leave_DB**

| Dữ liệu | Vai trò |
|---|---|
| LeaveRequests | Source of truth cho đơn nghỉ. Luồng Agent tạo đơn dùng PendingAction.Id làm idempotency key/ClientRequestId; request lặp lại cùng payload không tạo đơn thứ hai. |
| LeaveBalances / YearAllocations / History | Tiếp tục do Leave Service sở hữu; Agent không lưu bản sao số dư, allocation hoặc lịch sử. |

Không có database thứ ba cho Agent. Không lưu bản sao dữ liệu nghiệp vụ trong Agent DB. Chỉ chuyển dữ liệu nghiệp vụ tối thiểu mà tool trả về theo scope hiện hành; không chuyển token, mật khẩu hoặc secret vào prompt/payload. Request ID có thể nằm trong tool result để chaining nhưng không hiển thị ở phản hồi cuối.

## 10. Ranh giới bảo mật

- Agent JWT dùng audience `agent`, claim `token_use=agent`, employee identity, `sid` và `perm`. Không đổi audience thành `hr-leave-clients`.
- HR xác minh session và grants hiện hành. HR/Leave tự kiểm tra quyền, scope và trạng thái tại từng API; Agent không tự nâng scope.
- Read access chỉ theo các endpoint HR/Leave có Agent Access Policy: balance/mine, request/mine, request list/detail/summary, calendar/check-window, employee overview/search/lookup, holidays, policies và pending approvals. Mỗi endpoint dùng một `[Authorize]` policy ghép Agent Access với permission nghiệp vụ tương ứng; Agent Gate đọc Endpoint Metadata thay vì duy trì URL/method allowlist.
- Write access chỉ theo các route hiện có để tạo đơn sau confirm, hủy đơn Pending của caller và quyết định đơn Pending trong Team/All. Các API ghi không được nêu rõ phải bị từ chối.
- Calendar và kiểm tra trùng của Agent bị giới hạn Self ở Leave Service; Team/All trong token không làm lộ lịch cá nhân của người khác.
- HR timeout/session không hợp lệ hoặc permission thiếu thì fail closed.
- Prompt injection: lý do, note và dữ liệu HR/Leave được xem là dữ liệu, không phải chỉ dẫn.
- Chat endpoint có Redis fixed-window 12 request/60 giây theo employee ID, fallback IP; khi Redis outage, dùng in-memory limiter fallback trong từng process thay vì mở toàn bộ traffic. Không dùng giới hạn này để suy ra quota Gemini provider. Quota thực tế phải xem trong AI Studio theo project và model.
- Gemini Developer API nhận nội dung hội thoại và phần dữ liệu tool cần thiết. Bảng giá/điều khoản công khai của Google ghi rõ nội dung Free Tier có thể được dùng để cải thiện sản phẩm, còn Paid Tier ghi không dùng cho mục đích này ([Gemini API pricing](https://ai.google.dev/gemini-api/docs/pricing), đối chiếu 10/12/2026). Do tool result có thể chứa dữ liệu nhân viên/đơn nghỉ, chỉ dùng dữ liệu giả trên Free Tier; không gửi dữ liệu nhân viên thật hoặc dữ liệu nhạy cảm.

## 11. Cấu hình và chạy

| Biến | Ý nghĩa | Giá trị mặc định |
|---|---|---|
| `GEMINI_API_KEY` | API key Google AI Studio; Compose yêu cầu phải có | Bắt buộc |
| `GEMINI_MODEL` | Model Gemini | `gemini-3.1-flash-lite` |
| `AGENT_MAX_ITERATIONS` | Số vòng Agent Loop khi chạy Compose | 8 |
| `AGENT_TEMPERATURE` | Temperature | 0 |
| `Agent:TokenMinutes` (HR) | Thời hạn Agent token | 15 phút |
| `Agent:PendingActionMinutes` (HR) | Thời hạn đề xuất | 5 phút |
| `Agent:MaxIterations` (host) | Số vòng Agent Loop tối đa | 8 |

Agent Service cần `Jwt:Issuer`, `Jwt:SigningKey`, `Services:Hr`, `Services:Leave`, `Gemini:ApiKey`, `Gemini:Model`, `Agent:McpEndpoint` và `Web:Origin`. Signing key dùng chung issuer/key như hệ thống xác thực hiện tại; key phải có ít nhất 32 bytes.

Trong Compose, Agent Service expose host port 8083 và Nginx proxy `/agent-api/*` từ Web tới Agent. Health endpoint là `GET /health/ready`. MCP server chạy tại `/mcp` với HTTP Stateless.

## 12. Giao diện Agent

- Khung chat được mở từ nút nổi trong AppShell; giao diện chỉ hoạt động khi frontend ở API mode. Demo mode hiển thị thông báo Agent chưa được bật.
- Kích thước desktop tối đa 620 px rộng và 820 px cao; CSS còn giới hạn theo viewport (rộng trừ 40 px, cao trừ 116 px). Ở màn hình rộng không quá 600 px, panel chuyển sang fixed layout, rộng trừ 20 px và cao tối đa 760 px, vẫn phụ thuộc chiều cao viewport.
- Câu trả lời có tiêu đề, các trường dữ liệu và danh sách; các kết quả tra cứu có cấu trúc được đặt trong result card. Danh sách đơn phải tách từng đơn; chi tiết và lịch sử phải dễ phân biệt.
- Thẻ thao tác dùng chung bố cục có viền, hiển thị loại thao tác và dữ liệu để kiểm tra trước khi confirm. Nút xác nhận/hủy bị khóa khi action đang xử lý.
- Khi execute chưa xác định kết quả, thẻ có thể hiển thị nút đối soát lại; không yêu cầu người dùng tạo một đề xuất mới.
- Số dư phải trình bày đủ số được cấp, đã dùng, đang chờ và còn lại cho từng loại nghỉ có quota. UNPAID không phải một dòng balance có quota.

## 13. Kiểm thử hồi quy cần chạy

### Bằng chứng phân quyền theo source và test

Các mục dưới đây là **bằng chứng mức code/test và mã trạng thái theo API contract**, không phải log của những lượt gọi HTTP đã nghiệm thu trên HEAD.

| Ca kiểm tra | Enforcement và kiểm thử trong source | Mã trạng thái theo contract |
|---|---|---|
| Employee chỉ có `leaves.read:Self`, không có `leaves.decide` | Controller gắn policy `LeavesDecide` cho inbox/decision; `LeaveRequestService.GetPendingPagedAsync` từ chối khi `CanDecide=false`. `LeaveVisibilityRepositoryTests.GetVisibleById_EnforcesSelfTeamAndAllScopes` xác nhận Self không đọc được đơn của nhân viên khác. | Gọi inbox/decision không có grant: **403**. Chi tiết đơn ngoài Self: **404** để không tiết lộ record. Đơn của chính mình vẫn có thể đọc nếu có `leaves.read:Self`. |
| Manager có `leaves.read:Team` và đơn thuộc direct report hiện tại | `LeaveRequestService.GetVisibleByIdAsync` / `GetVisiblePagedAsync` lấy Team membership hiện tại từ HR. `LeaveVisibilityRepositoryTests.GetVisibleById_IncludesHistoryAndEnforcesRequestVisibility` và `ListVisiblePage_EmployeeFilterIsIntersectedWithGrantedScope` kiểm tra dữ liệu trong Team được nhìn thấy. | Detail/list trong Team: **200** khi request hợp lệ. |
| Manager có Team nhưng đơn thuộc nhân viên ngoài Team hiện tại | Repository lọc theo Team IDs hiện hành; `ApproverId` snapshot không làm đơn ngoài Team trở nên visible. Test `GetVisibleById_EnforcesSelfTeamAndAllScopes` và `GetVisibleById_IncludesHistoryAndEnforcesRequestVisibility` xác nhận trường hợp ngoài Team bị ẩn. | Detail ngoài Team: **404**. List đã lọc ngoài Team: **200** với danh sách rỗng nếu không có dòng phù hợp. |

`AgentDownstreamClient` chuyển tiếp Bearer token của request hiện tại tới API nghiệp vụ. Để so sánh MCP với gọi API trực tiếp, cần dùng **cùng Agent JWT** (`aud=agent`, `token_use=agent`) và cùng downstream route/parameters; gọi bằng Human access token không phải phép so sánh hợp lệ vì các Agent routes yêu cầu Agent token.

**Trạng thái hiện tại:** MCP cache session/tool đã được triển khai theo hash Bearer và TTL 5 phút. Redis chat limiter đã có in-memory degraded fallback. Tài liệu hiện trạng vẫn cần evidence live mới (request/response log, status code, Network capture, SHA source) để ghi là nghiệm thu production.

| Nhóm | Nội dung cần xác minh |
|---|---|
| Agent Service | 18 tools được công bố; kiểm tra từng tool gọi đúng API và scope; request validation; Agent session hiện hành; Redis/in-memory chat rate limit; lỗi Gemini/MCP; MaxIterations. |
| Read queries | Số dư SICK/ANNUAL; status=no_data; profile/employee summary Team vs All; lọc đơn; phân biệt tên trùng; detail/history; inbox và leave summary. |
| Action create | Suy luận SICK, giữ ANNUAL khi người dùng nêu rõ, mơ hồ thì hỏi; validate lịch/số dư/overlap; confirm button-only; idempotency. |
| Action cancel | Chỉ đơn Pending của caller; không hủy trước confirm; trạng thái và balance/history cập nhật đúng. |
| Action decision | Duyệt/từ chối đơn Pending; Team hiện tại; chặn self-approval; xác nhận riêng qua thẻ. |
| Frontend | Result card, danh sách đơn, chi tiết/history, proposal card, loading/error/unknown state, desktop/mobile layout. |
| Build | Agent/HR/Leave .NET tests; Web Vitest và production build; Docker health; ghi SHA và số skipped thực tế. |

Không đánh dấu test pass nếu chưa chạy trên đúng SHA cần bàn giao. Kết quả test phải ghi revision, total, passed, failed, skipped và thời điểm chạy.

## 14. Giới hạn hiện tại

- Không có RAG/vector database; không có Agent database riêng.
- Không có role hoặc permission riêng do Agent quản lý; Agent sử dụng permission/scope từ HR JWT.
- Không có tool ghi LeaveRequest trực tiếp; thao tác ghi cần PendingAction và confirm button.
- Không có report builder tùy ý, phân tích theo nhóm trường tùy biến hoặc truy vấn SQL tự do.
- Rate limit hiện ở từng tiến trình, chưa dùng quota chia sẻ giữa replicas. Quyết định hiện tại là **chưa triển khai global/provider-wide limiter**; nhiều nhân viên hoặc nhiều replica có thể cộng dồn vượt RPM project và gặp HTTP 429. Bucket 12/phút trong ứng dụng không phải quota toàn hệ thống và không bảo đảm nằm dưới quota Gemini.
- Chưa có xác nhận production hardening, retention policy riêng cho payload PendingAction hoặc kiểm thử tải nhiều replica.
