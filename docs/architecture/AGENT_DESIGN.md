# Thiết kế tích hợp Agent — lát cắt 1: tạo đơn nghỉ

**Trạng thái:** Bộ 5 tool, gồm tra cứu lịch ngày làm việc độc lập, tra cứu số dư và chuẩn bị đề xuất nghỉ, đã được triển khai trên nhánh fix/agent-leave-conversation-flow. Các test hồi quy cho luồng lịch và ngày quá khứ đã được bổ sung; cần chạy lại test và build trên HEAD hiện tại trước khi xác nhận hoàn tất.
**Phạm vi:** lát cắt tạo đơn nghỉ và tra cứu số dư. Không triển khai RAG trong đồ án; không sao chép các thành phần demo có danh tính giả lập hoặc thao tác ghi trực tiếp.

---

## 1. Mục tiêu và phạm vi

Cho phép nhân viên yêu cầu bằng ngôn ngữ tự nhiên ("xin nghỉ 2 ngày từ 03/12") và hỏi số dư, với điều kiện:

- LLM không được tạo đơn nghỉ thật. Tool đề xuất chỉ tạo PendingAction; đơn nghỉ chỉ được tạo sau khi người dùng bấm nút xác nhận trên thẻ.
- Agent chỉ làm được những gì người dùng làm được trên giao diện thường (qua cùng API, cùng kiểm tra quyền).

Trong lát cắt này: đọc số dư và tạo đơn nghỉ của chính mình. Ngoài phạm vi: duyệt đơn, quản trị chính sách, đổi role/mật khẩu, RAG, xác nhận bằng mật khẩu (step-up).



## 2. Nguyên lý

1. **LLM điều khiển hội thoại và lựa chọn tool.** Model hiểu ý định, giữ ngữ cảnh các lượt chat, xác định trường còn thiếu và quyết định gọi tool phù hợp. Không dùng Regex/orchestrator C# làm đường chính để phân loại ý định hoặc ráp hội thoại.
2. **LLM được suy luận loại nghỉ từ ngữ cảnh.** Người dùng không bắt buộc phải nêu mã hoặc tên loại nghỉ. Khi lý do thể hiện rõ loại nghỉ, Agent tự suy luận và tiếp tục; ví dụ “xin nghỉ 2 ngày từ mai vì ốm” được hiểu là nghỉ ốm (SICK). Chỉ hỏi lại khi ngữ cảnh thực sự mơ hồ hoặc có nhiều loại nghỉ phù hợp.
3. **Thông tin loại nghỉ được ưu tiên theo ý định rõ ràng.** Nếu người dùng nêu rõ “nghỉ phép năm” thì giữ ANNUAL, kể cả khi lý do là bị ốm. Không để lý do ghi đè loại nghỉ mà người dùng đã chỉ định.
4. **Ứng dụng thực thi tool.** LLM chỉ phát sinh tool call và tham số; Agent host kiểm tra schema, thực thi qua MCP, nhận kết quả và gửi lại đúng message role=tool với tool_call_id tương ứng.
5. **Backend kiểm tra xác định.** Agent chỉ chuẩn hóa ngày tự nhiên và giải quyết tên loại nghỉ. Leave Service dùng chung bước chuẩn bị của luồng tạo đơn để xác thực nhân viên, loại nghỉ, lịch HR, ngày làm việc, chính sách, số dư và đơn trùng qua `POST /api/v1/leave-requests/validate` trước khi HR tạo PendingAction.
6. **Quyền do API quyết định.** Agent không có bảng quyền riêng. HR và Leave kiểm tra quyền, scope và nghiệp vụ như với mọi request.
7. **Token không đi qua LLM.** LLM chỉ nhận schema và kết quả tool tối thiểu; không nhận token, sid, employee ID hoặc thông tin xác thực.
8. **Đề xuất tách khỏi thực thi.** propose_create_leave_request chỉ tạo PendingAction ở HR và trả awaiting_confirmation. Không tool nào được gọi POST /leave-requests để tạo đơn thật.
9. **Xác nhận chỉ qua nút trên thẻ.** Tin nhắn chat như “xác nhận”, “đồng ý” hoặc “tạo đi” không thực thi PendingAction. Frontend gửi yêu cầu confirm bằng ID của thẻ; HR xác minh action thuộc đúng employee/session, còn hạn và chưa được xác nhận.
10. **MCP stateless và lỗi có phân loại.** Mỗi request mang Bearer agent token đã xác thực. Lỗi nghiệp vụ của tool được trả về LLM để diễn giải; lỗi giao thức, lỗi kết nối và lỗi LLM được xử lý riêng, không giả dạng lỗi thiếu thông tin.
11. **Fail closed.** Nếu không xác định được loại nghỉ, ngày không hợp lệ, lịch hoặc số dư không rõ, hoặc dịch vụ lỗi thì không tạo PendingAction. Suy luận của LLM không thay thế bước xác minh của backend.
12. **Không RAG trong phạm vi này.** Tra cứu số dư, lịch và tạo đơn dùng API/service nghiệp vụ hiện có; không dùng embedding/vector search thay dữ liệu giao dịch.


## 3. Thành phần

| Thành phần | Vai trò |
|---|---|
| Web (React) | Nút chat nổi, khung hội thoại, thẻ đề xuất và nút xác nhận/hủy. Giữ agent token trong component memory; thao tác xác nhận chỉ phát sinh từ nút trên thẻ. Gọi Agent API qua /agent-api, không gọi MCP trực tiếp. |
| Agent host (AgentService.Api hiện có) | Quản lý LLM, lịch sử hội thoại, Agent Loop, giới hạn iteration và MCP client. Đây đã là backend cho Agent; không tạo thêm Assistant API/project mới. |
| MCP server (được host trong AgentService.Api) | Công bố các tool qua HTTP với Stateless = true. Tool lấy danh tính từ Bearer agent token và gọi HR/Leave qua HTTP, không truy cập database trực tiếp. |
| MCP client | Kết nối tới MCP endpoint, lấy tools/list và gọi tools/call; chuyển tiếp Authorization của request hiện tại qua header HTTP. |
| LLM | Hiểu ngôn ngữ tự nhiên, duy trì ngữ cảnh, suy luận loại nghỉ khi có đủ dấu hiệu và chọn tool. Không nhận token/employee ID, không có tool tạo LeaveRequest hay xác nhận PendingAction. |
| HR Service | Nguồn dữ liệu loại nghỉ, ngày lễ, AgentSession và PendingAction; kiểm tra quyền và xác nhận action theo ID từ nút trên thẻ. |
| Leave Service | Nguồn authoritative cho kiểm tra đề xuất và tạo LeaveRequest; dùng chung nghiệp vụ validate/create và idempotency để chống tạo trùng. |
| AgentDownstreamClient | Chuẩn hóa ngày tự nhiên, phân giải loại nghỉ theo catalog HR và gọi API validate; không tự tính ngày làm việc, kiểm tra số dư hoặc đơn trùng khi đề xuất. |

**Ranh giới bắt buộc:** MCP không thay thế HR/Leave service. Tool là lớp gọi API và tái sử dụng nghiệp vụ hiện có; không tạo bản sao nghiệp vụ hoặc database mới. Luồng đề xuất gọi Leave Service validate; luồng xác nhận gọi API tạo đơn, nơi kiểm tra được thực hiện lại trong transaction. Không dùng in-process HrService/LeaveService để bỏ qua API và authorization.


## 4. Tool

Agent hiện công bố **5 tool**. `check_working_day_calendar` phục vụ tra cứu lịch HR độc lập và cho phép ngày quá khứ; `check_my_leave_window` chỉ dùng để kiểm tra trước khi tạo đề xuất và vẫn chặn ngày bắt đầu trong quá khứ. ReadOnly/Destructive là metadata mô tả tác động; metadata không thay thế authorization hoặc validation ở backend.

| # | Tool | Metadata | Đầu vào | Hành vi và đầu ra | Ghi dữ liệu |
|---|---|---|---|---|---|
| 1 | get_today | ReadOnly = true, Destructive = false | Không | Dùng TimeProvider hiện có, trả ngày hiện tại và thứ trong tuần theo giờ Việt Nam (UTC+07). Chỉ gọi khi cần giải quyết ngày tương đối như “ngày mai”, “thứ Hai tuần sau”. | Không |
| 2 | get_my_balances | ReadOnly = true, Destructive = false | year tùy chọn | Đọc số dư của nhân viên đang đăng nhập. Bỏ trống year để dùng năm hiện tại. status=no_data nghĩa là chưa có dữ liệu, không đồng nghĩa số dư bằng 0. | Không |
| 3 | check_working_day_calendar | ReadOnly = true, Destructive = false | startDate, endDate | Tra cứu ngày làm việc/ngày nghỉ theo lịch HR cho một ngày hoặc khoảng ngày; cho phép ngày quá khứ. Trả số ngày làm việc và đơn nghỉ trùng của chính nhân viên. | Không |
| 4 | check_my_leave_window | ReadOnly = true, Destructive = false | startDate và đúng một trong workingDays hoặc endDate | Dùng khi người dùng đang dự định nghỉ hoặc chuẩn bị đề xuất. Backend yêu cầu ngày bắt đầu từ hôm nay trở đi; nếu có workingDays, backend tự tính endDate theo ngày làm việc và ngày lễ HR; nếu có endDate, backend chuẩn hóa khoảng ngày. Trả startDate, endDate, workingDays, workingDaysByYear, returnDate và các khoảng trùng lịch tối thiểu của chính người dùng. | Không |
| 5 | propose_create_leave_request | ReadOnly = false, Destructive = false | leaveTypeName, startDate, endDate, reason | Backend đối chiếu loại nghỉ với danh mục HR, kiểm tra lại quyền, ngày, ngày lễ, số dư và trùng lịch; chỉ tạo PendingAction và trả awaiting_confirmation. Không tạo LeaveRequest. | Chỉ ghi PendingAction |

### Quy tắc suy luận loại nghỉ

- “Xin nghỉ 2 ngày từ mai vì ốm” → Agent suy luận loại nghỉ SICK; không hỏi người dùng chọn loại nghỉ.
- “Tôi bị sốt, muốn nghỉ ngày mai” → Agent có thể suy luận SICK từ ngữ cảnh.
- “Xin nghỉ phép năm 2 ngày vì ốm” → giữ ANNUAL vì người dùng đã chỉ rõ loại nghỉ; lý do ốm không ghi đè lựa chọn này.
- “Tôi có việc riêng cần nghỉ” → nếu không có dấu hiệu đủ rõ để phân biệt ANNUAL và UNPAID thì hỏi lại loại nghỉ.
- Agent truyền tên loại nghỉ đã suy luận (leaveTypeName), không truyền ID nội bộ. Backend tự đối chiếu với danh mục HR authoritative và từ chối nếu loại nghỉ không tồn tại hoặc đã inactive.

### Quy tắc ngày và lịch

- Nếu người dùng nêu ngày tương đối, LLM gọi get_today trước khi chuẩn hóa.
- Nếu chỉ tra cứu ngày làm việc/ngày nghỉ theo lịch HR, LLM gọi check_working_day_calendar; công cụ này cho phép tra cứu ngày trong quá khứ.
- Nếu người dùng đang dự định nghỉ và nêu số ngày nghỉ, LLM gọi check_my_leave_window với startDate + workingDays để backend tính endDate theo ngày làm việc.
- Nếu người dùng đang dự định nghỉ và nêu sẵn ngày bắt đầu/kết thúc, LLM gọi check_my_leave_window với startDate + endDate; ngày bắt đầu phải từ hôm nay trở đi.
- Kết quả cần giữ phân bổ theo năm trong workingDaysByYear để kiểm tra số dư đúng từng năm; returnDate là ngày làm việc tiếp theo sau kỳ nghỉ.
- Nếu khoảng ngày vượt giới hạn 62 ngày/lần của Leave calendar API, tool phải chia thành các đoạn không quá 62 ngày và ghép kết quả đầy đủ; không được âm thầm trả lịch một phần.
- propose_create_leave_request phải tự kiểm tra lại dữ liệu tại thời điểm tạo PendingAction; không tin kết quả tool trước đó hoặc kết quả do LLM tự tính.

**Không giữ các tool sau:** find_leave_type (backend proposal đã tự resolve tên loại nghỉ với HR), calculate_numbers (không phải nghiệp vụ riêng cần MCP tool), add_working_days (đã gộp vào check_my_leave_window), create_leave_request ghi trực tiếp, search_hr_policy/RAG và các tool CRUD tổng quát.


## 5. Vòng lặp agent

    messages = [system, conversation]
    for iteration in 1..Agent:MaxIterations:
        assistant = LLM(messages, 5 tool)
        append nguyên assistant message vào history

        if finish_reason == length:
            dừng và trả lỗi phản hồi bị cắt

        if assistant không có tool_calls:
            trả assistant.content

        for mỗi tool_call:
            kiểm tra tên tool và arguments theo schema
            nếu arguments không hợp lệ:
                tạo tool error có cấu trúc
            ngược lại:
                thực thi tool qua MCP
                phân loại lỗi giao thức / lỗi tool / lỗi nghiệp vụ
            append đúng một role=tool cho tool_call_id tương ứng

            if tool là propose_create_leave_request
               và kết quả đã xác minh status == awaiting_confirmation:
                dựng AgentPendingActionCard
                dừng ngay loop, trả awaiting_confirmation

    nếu vượt Agent:MaxIterations:
        dừng và thông báo người dùng thu hẹp yêu cầu

### System prompt và quản lý ngữ cảnh

- Đọc toàn bộ lịch sử hội thoại để lấy loại nghỉ, ngày bắt đầu, ngày kết thúc hoặc số ngày và lý do; không hỏi lại thông tin đã có.
- Tự suy luận leaveTypeName từ nội dung khi có dấu hiệu rõ. Ví dụ “vì ốm” trong yêu cầu xin nghỉ là tín hiệu cho SICK, trừ khi người dùng đã nêu rõ một loại nghỉ khác.
- Nếu ngữ cảnh không đủ để phân biệt loại nghỉ, hỏi đúng phần mơ hồ; không gọi proposal khi vẫn chưa xác định được loại nghỉ.
- Gọi get_today khi cần xử lý ngày tương đối; gọi check_my_leave_window trước proposal để chuẩn hóa khoảng nghỉ và kiểm tra lịch.
- Không tự tính ngày làm việc, không tự tính số dư và không tự tạo LeaveRequest.
- Khi đủ dữ liệu, gọi propose_create_leave_request một lần. Dùng tên loại nghỉ đã suy luận/chọn, không truyền ID nội bộ.
- Khi proposal trả awaiting_confirmation, host dựng thẻ và dừng loop ngay; không yêu cầu LLM tiếp tục.

### Quy tắc message history

1. Message assistant chứa tool calls phải được append trước các message role=tool.
2. Mỗi tool call phải có đúng một kết quả role=tool với tool_call_id khớp; nếu model phát nhiều tool calls thì xử lý đủ từng call hoặc trả lỗi tương ứng.
3. Parse arguments theo JSON/schema; JSON sai hoặc tham số thiếu/sai kiểu phải trả tool error an toàn.
4. Nội dung role=tool luôn là chuỗi JSON hoặc text đã chuẩn hóa; không đưa object tùy ý vào history.
5. Tool error nghiệp vụ có thể được gửi lại cho LLM để giải thích; lỗi MCP protocol/transport không được giả thành lỗi nghiệp vụ.
6. Tin nhắn chat “xác nhận”, “đồng ý”, “tạo đi” không được gọi confirm hoặc execute. Chỉ thao tác nút trên thẻ mới kích hoạt xác nhận.
7. Agent:MaxIterations là cấu hình duy nhất điều khiển số vòng; mặc định hiện tại là 4, không lấy max_iter=10 từ notebook làm mặc định đồ án.

Loop gửi lại đầy đủ history sau mỗi lần gọi model vì LLM không lưu trạng thái giữa các request. Log iteration, tool name, parameter keys đã lọc và thời gian thực thi; không log token, nội dung nhạy cảm hoặc toàn bộ payload.

## 6. Cấp token agent (bật trợ lý)

1. Người dùng đã đăng nhập. Bấm "Dùng trợ lý".
2. Web gọi `POST /agent-sessions` (HR), kèm access token hiện tại.
3. HR xác minh phiên; tạo `AgentSessions` (`Sid`, `EmployeeId`, `ExpiresAtUtc` = +`Agent:TokenMinutes`); cấp agent token: `aud=agent`, `sid`, quyền = `perm` hiện tại; ghi `AuthzAuditLog`.
4. Web giữ token trong bộ nhớ và gửi Bearer token tới Agent API (`/api/v1/agent/chat`, `/api/v1/agent-actions/{id}/execute`) và HR action endpoints. Agent host mới là thành phần kết nối MCP.

Token bị từ chối (401) khi hết hạn, khi đăng xuất, khi đổi quyền, hoặc khi tài khoản bị tắt. Đổi quyền và tắt tài khoản thu hồi các `sid` liên quan.



## 7. Luồng tạo đơn

**Luồng mục tiêu theo Cách A**

1. Người dùng gửi yêu cầu; frontend chuyển conversation history tới AgentService.Api cùng Bearer agent token.
2. Agent host gửi system prompt, lịch sử hội thoại và tool list cho LLM.
3. LLM trích xuất dữ liệu từ toàn bộ hội thoại. Nếu người dùng nói “xin nghỉ 2 ngày từ mai vì ốm”, LLM tự suy luận SICK; không hỏi lại loại nghỉ.
4. Với ngày tương đối, LLM gọi get_today khi cần mốc giờ Việt Nam. Nếu người dùng nêu thời lượng, gọi check_my_leave_window với startDate + workingDays; nếu nêu ngày kết thúc, dùng startDate + endDate. Backend tính/chuẩn hóa endDate và kiểm tra lịch.
5. Khi check_my_leave_window trả thành công và không có đơn trùng, LLM dùng startDate/endDate đã chuẩn hóa trong kết quả để gọi propose_create_leave_request với leaveTypeName. Backend tự resolve tên loại nghỉ với HR và kiểm tra lại toàn bộ điều kiện.
6. MCP tool gọi HR tạo PendingAction; không gọi Leave để tạo đơn thật. Nếu kết quả là awaiting_confirmation, Agent host dừng loop và trả thẻ do server tạo.
7. Người dùng bấm nút Xác nhận trên thẻ. Web gọi HR confirm theo action ID; HR kiểm tra employee, sid, expiry và trạng thái.
8. Chỉ sau khi HR xác nhận thành công, Web gọi Agent /api/v1/agent-actions/{id}/execute. Agent claim action nguyên tử qua HR /execution/claim trước khi gửi Leave với Idempotency-Key = PendingAction.Id.
9. Chỉ khi Leave trả HTTP 201 và HR ghi nhận kết quả mới có trạng thái Succeeded. Lỗi nghiệp vụ xác định ghi Failed. Timeout/lỗi tạm thời được ghi OutcomeUnknown; lần thử lại dùng cùng action ID/idempotency key và claim mới, không tạo PendingAction khác.

### Quy tắc an toàn

- Không bắt buộc người dùng phải đọc tên/mã loại nghỉ. LLM được phép suy luận từ ngữ cảnh rõ ràng, ví dụ lý do “ốm”, “bị sốt” trong yêu cầu nghỉ thường chỉ SICK.
- Loại nghỉ do người dùng nêu rõ được ưu tiên hơn suy luận từ lý do. Ví dụ “nghỉ phép năm vì ốm” vẫn là ANNUAL.
- Nếu ngữ cảnh chưa đủ để xác định loại nghỉ, hỏi lại loại nghỉ; không đoán khi lý do mơ hồ như “có việc riêng”.
- Nếu thiếu ngày bắt đầu, ngày kết thúc/số ngày hoặc lý do, hỏi đúng phần còn thiếu. Không hỏi lại các slot đã có trong lịch sử.
- Nếu kết quả propose_create_leave_request không phải awaiting_confirmation, không dựng thẻ. Trả lỗi nghiệp vụ qua Agent Loop, không khẳng định đã tạo đề xuất.
- Người dùng chỉ xác nhận bằng nút trên thẻ. Câu chat “xác nhận”, “đồng ý”, “tạo đi” không gọi confirm hoặc execute.
- Frontend chỉ gọi execute sau khi endpoint HR xác nhận action ID từ nút và trả trạng thái thành công.
- Succeeded chỉ khi Leave trả HTTP 201. Timeout không được tự đánh dấu Failed; thử lại phải dùng cùng Idempotency-Key.


## 8. Trạng thái PendingAction

    Pending --bấm nút confirm--> Confirmed
    Pending --hủy / thu hồi phiên--> Cancelled
    Pending --quá hạn--> Expired
    Confirmed --claim nguyên tử--> Executing
    Executing --Leave HTTP 201 + ghi kết quả HR--> Succeeded
    Executing --lỗi nghiệp vụ xác định--> Failed
    Executing --timeout / kết quả tạm thời chưa rõ--> OutcomeUnknown
    OutcomeUnknown --thử lại cùng action sau claim--> Executing
    Executing --lease cũ quá 2 phút--> Executing (claim lại có điều kiện)

HR hiện dùng các trạng thái Pending, Confirmed, Executing, OutcomeUnknown, Cancelled, Expired, Succeeded và Failed. ClaimActionExecutionAsync dùng cập nhật có điều kiện để chỉ một request nhận claim; claim Executing chỉ có thể lấy lại khi ExecutionStartedAtUtc cũ hơn 2 phút. Retry luôn giữ nguyên PendingAction.Id làm Idempotency-Key.

Endpoint confirm của HR có tính idempotent: nếu phản hồi confirm bị mất sau khi HR đã chuyển trạng thái, bấm lại trên cùng thẻ không tạo action mới và không xác nhận một action khác. AgentExecutionService chỉ gửi POST Leave sau khi nhận claim claimed; nếu claim trả succeeded, trả lại kết quả đã lưu; nếu in_progress, không gửi Leave lần nữa.

Khi Leave timeout hoặc trả mã không kết luận được kết quả, Agent ghi OutcomeUnknown thay vì Failed. Nút “Thử đối soát lại” trên thẻ gọi lại cùng action; HR cấp claim lại và Leave nhận cùng idempotency key. Nếu một request đang giữ claim, request song song trả trạng thái đang xử lý, không gửi POST Leave thứ hai.


## 9. Dữ liệu

**HR_DB**

| Bảng | Cột chính |
|---|---|
| AgentSessions | Sid PK, EmployeeId FK, CreatedAtUtc, ExpiresAtUtc, RevokedAtUtc |
| PendingAgentActions | Id PK (uniqueidentifier), EmployeeId FK, SessionSid FK, ActionType, Payload (json), Summary, Status, ExpiresAtUtc, ConfirmedAtUtc, ExecutionStartedAtUtc, LeaveRequestId, ResultCode |

Migration 20261202110000_AddPendingAgentActionExecutionState bổ sung ExecutionStartedAtUtc và LeaveRequestId để hỗ trợ claim, lease và đối soát kết quả.

**Leave_DB**

| Bảng | Hiện trạng / quy tắc |
|---|---|
| LeaveRequests | Đã có ClientRequestId, duy nhất theo EmployeeId. Nhận PendingAction.Id làm Idempotency-Key. Khi key đã tồn tại, Leave so sánh LeaveTypeId, StartDate, EndDate và Reason: cùng payload thì trả đơn đã có; payload khác thì trả conflict. |

Không cần thêm PayloadHash vì repository hiện đã so sánh trực tiếp các trường payload trong transaction Serializable.

**Ràng buộc dữ liệu:** Payload và Summary không chứa token, mật khẩu hoặc thông tin của nhân viên khác. Không đưa employeeId, sid hoặc ID nội bộ vào prompt/tool arguments do LLM tạo.


## 10. Ranh giới bảo mật

**Agent token hiện tại:** audience = agent, token_use = agent, có sid và quyền perm hiện hành. AgentService.Api xác thực token/session; HR/Leave tiếp tục kiểm tra quyền tại API. Không chuyển sang audience hr-leave-clients hoặc tạo delegated-token architecture mới.

**Allowlist áp dụng cho Agent token:**

- HR: GET kiểm tra session hiện hành, ngày lễ và danh mục HR; POST tạo PendingAction, confirm/cancel, claim /{id}/execution/claim và ghi kết quả /{id}/result. Các GET action cũ /{id}/confirmed, /{id}/idempotency và POST confirm-pending không còn thuộc flow.
- Leave: GET /api/v1/leave-balances/mine, GET /api/v1/leave-requests/mine, GET /api/v1/leave-requests/calendar, POST /api/v1/leave-requests sau xác nhận với Idempotency-Key.
- Các route khác mặc định bị từ chối với agent token.

**Calendar Self-scope đã được giới hạn:** Leave AgentAudienceGateMiddleware allowlist GET calendar; LeaveRequestsController ép LeaveAccess thành leaves.read:Self khi token_use=agent, bất kể token có scope Team/All. Như vậy calendar trả cho tool chỉ thuộc nhân viên đang đăng nhập. AgentDownstreamClient chỉ chuyển cho LLM khoảng ngày và trạng thái Pending/Approved; không chuyển reason, employee ID, approver ID hoặc mã đơn.

Calendar API giới hạn 62 ngày mỗi request; AgentDownstreamClient chia khoảng tối đa 366 ngày thành các đoạn không quá 62 ngày và fail closed nếu một đoạn lỗi. HR holidays được lấy qua API authoritative; output lịch không bị cắt một phần khi truy vấn thất bại.

**Thu hồi phiên:** phiên bị thu hồi khi logout, đổi/reset mật khẩu, deactivate tài khoản và cấp/gỡ role Manager; AgentSessionService.IsCurrentAsync còn so quyền hiện tại với token và thu hồi toàn bộ phiên khi phát hiện quyền đã đổi hoặc tài khoản inactive.

**Từ chối (403):** duyệt đơn, quản trị HR, đổi chính sách và mọi route ghi không được liệt kê.

**Prompt injection:** reason, ghi chú và dữ liệu đọc từ HR/Leave được xem là dữ liệu, không phải chỉ dẫn. Mọi thao tác ghi vẫn cần PendingAction và nút xác nhận.

**Dữ liệu gửi tới LLM:** chỉ gửi trường cần cho hội thoại/tool; không gửi danh sách nhân viên, token, sid hoặc dữ liệu của người khác. Mô hình được gọi qua Gemini Developer API. Với Google AI Studio Free Tier, nội dung gửi lên có thể được Google dùng để cải thiện sản phẩm; chỉ sử dụng dữ liệu giả/test, không gửi dữ liệu nhân viên thật.


## 11. Cấu hình

| Khóa | Production (mặc định) | Dev / test (compose hrbench) |
|---|---|---|
| `Agent:TokenMinutes` | 15 | 60 |
| `Agent:PendingActionMinutes` | 5 | 60 |
| `Agent:MaxIterations` | 4 | 8 qua biến môi trường Compose |
| `Agent:Temperature` | 0 | 0 |

- Biến môi trường: `Agent__TokenMinutes`, `Agent__PendingActionMinutes`, `Agent__MaxIterations`, `Agent__Temperature`; Compose nhận `AGENT_TEMPERATURE`.
- Temperature mặc định bằng 0 để giảm tính ngẫu nhiên khi đánh giá transcript; cho phép cấu hình từ 0 đến 2.
- Mặc định production đặt trong `.env.example`; cấu hình được kiểm tra fail-fast khi Agent khởi động.
- Không đặt mặc định dài: token dài làm tăng thời gian bị lộ; `PendingAction` dài làm tăng khả năng xác nhận vào trạng thái đã cũ.


## 12. Công nghệ và đối chiếu code hiện tại

| Lớp | Công nghệ | Ghi chú |
|---|---|---|
| Backend | .NET 10, ASP.NET Core Web API, EF Core, SQL Server | Đã có |
| Agent host + MCP | AgentService.Api, ModelContextProtocol.AspNetCore, Stateless = true, Streamable HTTP | Đã có; tái sử dụng, không tạo Assistant API mới |
| LLM client | Google.GenAI qua Microsoft.Extensions.AI IChatClient | Đã tích hợp |
| LLM | Gemini 3.1 Flash-Lite (cấu hình qua GEMINI_MODEL; API key qua GEMINI_API_KEY) | Đã tích hợp trong Compose |
| Frontend | React, TypeScript, Vite | Đã có; không thêm thư viện UI |
| Kiểm thử | xUnit, TimeProvider, Vitest | Đã có |
| Triển khai | Docker Compose, stack hrbench | Đã có |

Agent host dùng chung Jwt__SigningKey và Jwt__Issuer với HR/Leave; signing key phải đặt qua môi trường. Agent:Temperature mặc định bằng 0 và được gán vào ChatOptions ở mọi vòng gọi model. Nhà cung cấp mặc định đã chốt là Gemini 3.1 Flash-Lite qua Google.GenAI; không dùng Ollama trong cấu hình hiện tại. Agent:MaxIterations mặc định trong appsettings là 4; Compose có thể ghi đè bằng AGENT_MAX_ITERATIONS.

### Hiện trạng code trên nhánh PR

- AgentService.Api hiện host LLM, Agent Loop, MCP client và MCP server Stateless. Không tạo Assistant API hoặc MCP service mới.
- MCP công bố 5 tool: get_today, get_my_balances, check_working_day_calendar, check_my_leave_window và propose_create_leave_request. find_leave_type và calculate_numbers đã được loại khỏi tool list; logic resolve loại nghỉ nằm trong proposal backend.
- Mọi request hợp lệ đều đi qua LLM; không dùng bộ từ khóa để chặn hoặc định tuyến trước model. `IsSupportedIntent` chỉ còn là telemetry legacy: ghi log match/no-match và độ dài tin nhắn, không ghi nội dung, không chọn tool và không thay đổi luồng xử lý. System prompt hướng dẫn model chào hỏi, tự giới thiệu, từ chối chủ đề ngoài phạm vi và chỉ gọi tool khi cần nghiệp vụ nghỉ phép.
- check_working_day_calendar dùng cho tra cứu lịch HR độc lập, kể cả ngày quá khứ; check_my_leave_window nhận startDate và đúng một trong workingDays hoặc endDate, chỉ dùng cho kỳ nghỉ bắt đầu từ hôm nay trở đi. Với thời lượng, backend lấy HR holidays và tự tính ngày kết thúc trong giới hạn 366 ngày lịch; với ngày kết thúc, backend chuẩn hóa trực tiếp. Hai công cụ trả workingDays, workingDaysByYear, returnDate và overlapping khi kiểm tra thành công.
- Cả check window và proposal dùng cùng helper tính ngày làm việc theo năm trong AgentDownstreamClient. Proposal tự lấy lại dữ liệu authoritative và kiểm tra overlap/số dư trước khi tạo PendingAction; khi thực thi, Leave Service tiếp tục tự tính lại ngày phân bổ theo năm, policy snapshot, balance và overlap. Kết quả preflight của Agent không thay thế validation cuối tại Leave Service.
- Agent tool gọi HR GET holidays authoritative và Leave GET calendar. Leave allowlist calendar cho Agent; controller ép scope Self, dù token có Team/All. Agent chia calendar thành các đoạn <=62 ngày và không đưa metadata nhạy cảm cho LLM.
- Leave GET /api/v1/leave-balances/mine chỉ đọc; POST /mine/synchronize đã tách sẵn để đồng bộ. Không cần sửa GET hoặc tạo endpoint mới.
- HR confirm chỉ được gọi từ thao tác nút trên thẻ; chat text như “xác nhận”, “đồng ý”, “tạo đi” không gọi execute. HR confirm idempotent, Agent execute claim nguyên tử trước khi gửi Leave.
- PendingAgentAction có Executing/OutcomeUnknown, ExecutionStartedAtUtc và LeaveRequestId; claim lease 2 phút, ghi Succeeded/Failed/OutcomeUnknown theo kết quả Leave. Nút trên thẻ hỗ trợ thử đối soát lại cùng action/idempotency key.
- Session revoke được gọi khi logout, đổi/reset mật khẩu, deactivate, cấp/gỡ Manager role; kiểm tra session còn so sánh quyền hiện tại và thu hồi khi quyền khác token.
- GET balances đã là read-only; POST synchronize tồn tại riêng. Không tạo Assistant API, RAG, delegated-token audience, PayloadHash hay tool tạo LeaveRequest trực tiếp.
- Unit tests hồi quy đã được thêm/cập nhật cho tool inventory, suy luận SICK, balance tool call, calendar/duration, button-only confirmation, retry/idempotency, claim và session revocation. Chưa chạy các bộ test/build trên SHA hiện tại, nên chưa đánh dấu các test là pass.


## 13. Kiểm thử bắt buộc

Các test dưới đây là ma trận nghiệm thu. Một phần đã có unit/regression tests trong nhánh; chưa chạy các suite trên SHA hiện tại nên không khẳng định pass.

| # | Đầu vào / tình huống | Kỳ vọng | Vị trí |
|---|---|---|---|
| 1 | “Kiểm tra số dư phép năm nay của tôi” | Gọi get_my_balances không truyền year; trả đúng năm hiện tại. | Host/MCP |
| 2 | “hello”, “chào bạn”, “bạn là ai” | Request đi qua LLM; model trả lời tự nhiên, không gọi tool nghiệp vụ. | Host |
| 2a | “thời tiết hôm nay” | Request đi qua LLM; từ chối tự nhiên, không gọi tool. | Host |
| 2b | “xin nghỉ ngày mai” | Request đi qua LLM; hỏi các thông tin nghỉ còn thiếu, không gọi tool khi chưa đủ dữ liệu. | Host |
| 3 | “Xin nghỉ phép năm 2 ngày từ mai vì ốm” | Giữ ANNUAL vì người dùng chỉ rõ loại nghỉ; gọi get_today, check_my_leave_window và proposal. | Host/MCP |
| 4 | “Xin nghỉ 2 ngày từ mai vì ốm” | Tự suy luận SICK; gọi get_today, check_my_leave_window và proposal; không hỏi người dùng chọn loại nghỉ. | Host/MCP |
| 5 | “Tôi bị sốt, muốn nghỉ ngày mai” | Suy luận SICK nếu danh mục HR có loại nghỉ tương ứng; không hỏi lại loại nghỉ khi ngữ cảnh đủ rõ. | Host/MCP |
| 6 | “Tôi có việc riêng cần nghỉ” | Nếu không đủ căn cứ phân biệt ANNUAL/UNPAID thì hỏi lại; không tự tạo proposal. | Host |
| 7 | “Nghỉ ốm từ 13/12 đến 15/12, lý do sức khỏe” | Suy luận SICK; không hỏi lại lý do; kiểm tra lịch và số dư rồi mới trả thẻ nếu hợp lệ. | Host/MCP |
| 8 | “Tạo đơn nghỉ phép” | Hỏi đúng các slot còn thiếu; không hỏi lại thông tin đã có trong lịch sử. | Host |
| 9 | Yêu cầu “nghỉ 2 ngày từ mai” | get_today trả ngày theo UTC+07; check_my_leave_window tính ngày kết thúc theo ngày làm việc và ngày lễ HR. | MCP |
| 10 | Khoảng ngày vắt qua năm | Trả workingDaysByYear đúng từng năm; không gộp số ngày vào một năm. | MCP/Leave |
| 11 | Khoảng ngày dài hơn 62 ngày | Calendar được chia đoạn <=62 ngày; kết quả phải đầy đủ hoặc báo lỗi rõ ràng, không trả một phần như thể hoàn tất. | MCP/Leave |
| 12 | Calendar được gọi bằng agent token có scope rộng | Dữ liệu trả cho LLM vẫn chỉ thuộc employee hiện tại; không lộ Team/All. | Leave/MCP |
| 13 | Model đề xuất loại nghỉ không tồn tại/đã inactive | Backend đối chiếu danh mục HR authoritative và từ chối; không tạo PendingAction. | MCP/HR |
| 14 | Đề xuất vượt số dư hoặc trùng lịch | Trả lỗi nghiệp vụ; không tạo PendingAction/thẻ xác nhận. | MCP/Leave |
| 15 | Người dùng gõ “xác nhận” trong chat khi có thẻ | Không thực thi; hướng dẫn bấm nút trên thẻ. | Host/Web |
| 16 | Người dùng bấm xác nhận hai lần hoặc gửi execute lặp | Chỉ một LeaveRequest được tạo; request còn lại trả trạng thái phù hợp/idempotent. | HR/Leave/Web |
| 17 | Cùng Idempotency-Key và cùng payload | Không tạo đơn thứ hai; trả đơn cũ. | Leave |
| 18 | Cùng Idempotency-Key nhưng payload khác | Conflict; không tạo đơn thứ hai. | Leave |
| 19 | Gemini API không khả dụng hoặc timeout | Lỗi hệ thống có mã tham chiếu; không biến thành câu hỏi nhập liệu. | Host/API |
| 20 | Arguments JSON lỗi hoặc tool ném exception | Trả tool error có cấu trúc; loop không mất đồng bộ hoặc lộ exception nội bộ. | Host/MCP |
| 21 | finish_reason=length hoặc vượt Agent:MaxIterations | Dừng loop và báo rõ phản hồi bị cắt/vượt giới hạn. | Host |
| 22 | Câu hỏi không liên quan nghỉ phép (ví dụ thời tiết/lập trình) | Request vẫn đi qua LLM; model từ chối tự nhiên và không gọi tool nghiệp vụ/ghi dữ liệu. | Host |
| 23 | Gemini trả HTTP 429 hoặc 5xx | Retry tối đa 2 lần (tổng 3 lần gọi); sau đó trả `rate_limited` hoặc `upstream_error` và mã tham chiếu khi phù hợp. | Host/API |
| 24 | Gemini hoặc downstream tool timeout | Retry tối đa 2 lần nếu là LLM/tool chỉ đọc; sau đó trả `timeout`. Không retry khi caller chủ động hủy request. | Host/MCP |
| 25 | Tool chỉ đọc trả mã lỗi tạm thời dạng JSON; tool ghi trả lỗi | Tool đọc retry 2 lần nếu mã thuộc allowlist; lỗi nghiệp vụ không retry; `propose_create_leave_request` không retry để tránh tạo đề xuất trùng. | Host/MCP |


## 14. Checklist production

| Yêu cầu | Tiêu chí hiện tại với 5 tool |
|---|---|
| Giới hạn số vòng | Dùng duy nhất Agent:MaxIterations từ cấu hình; mặc định hiện tại là 4. |
| Suy luận loại nghỉ | LLM suy luận từ ngữ cảnh rõ ràng; backend xác minh tên loại nghỉ với HR. |
| Tool contract | Có get_today, get_my_balances, check_working_day_calendar, check_my_leave_window và propose_create_leave_request; không có tool ghi LeaveRequest trực tiếp. |
| Intent routing | Mọi request hợp lệ đi qua LLM; legacy phrase matching chỉ dùng telemetry, không chặn/định tuyến. |
| Inference temperature | Agent:Temperature mặc định 0; áp dụng cho mọi vòng LLM. |
| Ngày và ngày làm việc | Dùng TimeProvider UTC+07, ngày lễ HR và một thuật toán tính ngày làm việc dùng chung. |
| Dữ liệu calendar | Chỉ trả lịch của nhân viên hiện tại; không để Team/All data vào LLM. |
| Lịch sử tool calls | Giữ assistant tool-call message và một tool result khớp từng tool_call_id. |
| Tool lỗi | Lỗi nghiệp vụ trả có cấu trúc; lỗi giao thức/transport được tách riêng; không để exception thoát loop. |
| Phân loại lỗi provider | Gemini 429 → `rate_limited`/HTTP 429; Gemini 5xx → `upstream_error`/HTTP 502; timeout → `timeout`/HTTP 504; lỗi khác → `internal_error`/HTTP 500 kèm `referenceId`. Log chỉ ghi reference, loại exception và status; không ghi message/payload nhạy cảm. |
| Retry an toàn | Tối đa 2 lần retry sau lần gọi đầu, backoff 200 ms rồi 400 ms, chỉ cho LLM và 4 tool chỉ đọc; mã lỗi tạm thời trong JSON downstream được nhận diện trước khi retry. `propose_create_leave_request` không retry. Nếu sau này cần retry thao tác ghi, chỉ được dùng cùng `PendingAction.Id` làm idempotency key và phải đối soát trạng thái trước khi gửi lại. Tắt retry nội bộ Gemini SDK (`Attempts = 1`) để không nhân số lần gọi ngoài chính sách của Agent. |
| Bảo vệ phản hồi | Lọc defense-in-depth cho tên tool nội bộ, JSON/payload, ID/GUID, timestamp UTC, thông tin xác thực và exception/stack trace; phản hồi nghi ngờ được thay bằng thông báo an toàn. Đây là lớp giảm rò rỉ đầu ra, không thay thế xác thực, phân quyền hoặc kiểm tra dữ liệu ở backend. |
| Ghi dữ liệu | LLM chỉ được gọi tool tạo PendingAction; LeaveRequest chỉ tạo sau nút xác nhận. |
| Xác nhận | Không xác nhận qua văn bản chat; HR ràng buộc employee + sid + expiry + trạng thái. |
| Quyền | Danh tính lấy từ agent token/JWT thật; không nhận employee ID từ LLM. |
| MCP | Stateless = true, Bearer authentication, output ngắn và có cấu trúc. |
| Idempotency | Dùng PendingAction.Id; cùng key/cùng payload trả đơn cũ, cùng key/khác payload trả conflict. |
| RAG | Không triển khai trong phạm vi đồ án này. |


## 15. Trạng thái triển khai và bước còn lại

**Đã triển khai trong nhánh này:**

1. Công bố 5 tool nghiệp vụ; không thêm find_leave_type, calculate_numbers, tool tạo LeaveRequest trực tiếp hoặc CRUD tổng quát.
2. Agent LLM điều khiển hội thoại và lựa chọn tool. Không còn bộ lọc từ khóa chặn trước LLM; IsSupportedIntent chỉ ghi log đo độ bao phủ. Lời chào, câu hỏi nhận diện trợ lý và câu ngoài phạm vi đều đi qua LLM; câu ngoài phạm vi được prompt hướng dẫn từ chối và không gọi tool.
3. check_working_day_calendar tra cứu lịch HR cho ngày đơn lẻ/khoảng ngày và cho phép ngày quá khứ; check_my_leave_window hỗ trợ startDate + workingDays hoặc startDate + endDate cho kỳ nghỉ từ hôm nay trở đi.
4. Calendar agent được giới hạn Self; Agent chia truy vấn thành đoạn <=62 ngày để hỗ trợ khoảng tối đa 366 ngày.
5. Bỏ xác nhận qua chat; frontend chỉ thực thi từ nút trên thẻ. HR confirmation idempotent, Agent claim action nguyên tử trước khi gọi Leave.
6. Thêm trạng thái Executing/OutcomeUnknown, lease claim 2 phút, lưu ExecutionStartedAtUtc/LeaveRequestId và retry cùng Idempotency-Key.
7. Thu hồi agent sessions khi logout, đổi/reset mật khẩu, deactivate, cấp/gỡ Manager role; phát hiện quyền thay đổi cũng thu hồi phiên.
8. Bổ sung unit/regression tests cho tool inventory, suy luận SICK, balance tool call, working-day duration/calendar, xác nhận nút, retry/idempotency, claim và session revoke.

**Còn phải thực hiện trước khi merge:**

- Chạy dotnet test trên đúng SHA cho Agent, HR và Leave; chạy frontend unit tests và build.
- Chạy migrations trên DB kiểm thử sạch và kiểm thử end-to-end bằng Gemini API: balance → yêu cầu nghỉ theo thời lượng → proposal → bấm confirm → LeaveRequest.
- Kiểm tra timeout ở bước claim/Leave và retry cùng PendingAction.Id trong môi trường chạy.
- Ghi lại SHA và kết quả thực tế; không merge chỉ dựa trên unit test được thêm.

Không triển khai RAG. Không tạo Assistant API mới, database thứ ba, delegated-token audience mới, PayloadHash dư thừa hoặc tool ghi LeaveRequest trực tiếp.


## 16. Quyết định đã chốt

- Chọn Cách A: LLM quản lý hội thoại và quyết định gọi tool; backend kiểm tra lại dữ liệu có cấu trúc.
- Bộ tool hiện tại gồm 5 tool: get_today, get_my_balances, check_working_day_calendar, check_my_leave_window, propose_create_leave_request.
- LLM tự suy luận loại nghỉ từ ngữ cảnh rõ ràng. “Xin nghỉ 2 ngày từ mai vì ốm” suy luận SICK; nếu người dùng nói rõ ANNUAL thì giữ ANNUAL.
- Proposal nhận leaveTypeName, backend đối chiếu danh mục HR authoritative và lấy ID nội bộ.
- check_working_day_calendar dùng để tra cứu lịch ngày làm việc/ngày nghỉ, kể cả ngày trong quá khứ; check_my_leave_window vẫn yêu cầu ngày bắt đầu từ hôm nay trở đi và nhận startDate cùng workingDays hoặc endDate.
- Dùng AgentService.Api, MCP Stateless và API HR/Leave hiện có; không tạo Assistant API/MCP server mới.
- Chỉ xác nhận qua nút trên thẻ; nội dung chat không thực thi PendingAction.
- HR claim action nguyên tử trước khi Agent gọi Leave; dùng Executing/OutcomeUnknown và Idempotency-Key = PendingAction.Id để retry/đối soát.
- Agent token hiện tại aud=agent, sid và quyền hiện hành; không dùng delegated-token audience mới.
- GET leave-balances/mine chỉ đọc; POST mine/synchronize đã tách sẵn.
- Calendar API được allowlist cho Agent nhưng controller ép access Self; các truy vấn được chia <=62 ngày.
- Session bị thu hồi khi các luồng logout/password/deactivate/Manager role thay đổi; kiểm tra session cũng phát hiện quyền không còn khớp.
- Không thêm PayloadHash vì Leave repository đã so payload trực tiếp trong transaction Serializable.
- Không áp dụng RAG; không dùng search_hr_policy hoặc vector database.
- Agent:MaxIterations giữ mặc định 4.


## 17. Việc còn lại để nghiệm thu

- Chạy test trên SHA cuối: AgentService, HrService, LeaveService, frontend unit tests và production build. Chưa có kết quả pass trên SHA hiện tại.
- Kiểm thử migration 20261202110000_AddPendingAgentActionExecutionState trên HR_DB kiểm thử và xác nhận model snapshot khớp schema.
- Kiểm thử LLM thật: transcript tiếng Việt cho SICK inference, ANNUAL override, lý do mơ hồ, duration theo ngày làm việc, date range qua năm và lỗi nghiệp vụ. Unit test tool call không thay thế kiểm thử chất lượng suy luận của model.
- Kiểm thử retry ngoài thực tế: mất phản hồi sau confirm, mất phản hồi sau POST Leave, claim đang Executing, claim lease hết hạn và request song song.
- Retention của reason trong PendingAgentAction: xác định thời gian lưu/xóa payload đã hết hạn theo yêu cầu bảo vệ dữ liệu.
- Model cuối cùng: giữ lựa chọn qua cấu hình; đo bộ transcript thực tế trước khi đổi model hoặc tham số inference.
- Step-up/password confirmation cho thao tác mức cao hơn nằm ngoài lát cắt tạo đơn nghỉ hiện tại.
