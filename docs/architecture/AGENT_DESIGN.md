# Thiết kế tích hợp Agent — lát cắt 1: tạo đơn nghỉ

**Trạng thái:** Cách A đã được chốt làm kiến trúc mục tiêu. Chưa triển khai chuyển đổi toàn bộ Agent Loop/tool theo tài liệu này; các mục kiểm thử bên dưới là tiêu chí nghiệm thu, không phải kết quả test đã chạy.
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
5. **Backend kiểm tra xác định.** LLM có thể suy luận tên loại nghỉ và chuẩn hóa yêu cầu, nhưng backend phải xác thực loại nghỉ đang hoạt động với danh mục HR, kiểm tra ngày, lịch, số dư, trùng lịch và quyền trước khi tạo PendingAction.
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
| Leave Service | Nguồn dữ liệu số dư, lịch nghỉ và nghiệp vụ tạo LeaveRequest sau khi action được xác nhận; dùng idempotency để chống tạo trùng. |
| Bộ kiểm tra ngày/nghiệp vụ | Kiểm tra lại ngày chuẩn hóa, số ngày làm việc và dữ liệu do model truyền vào; không làm bộ phân tích ý định hoặc tự chọn loại nghỉ. |

**Ranh giới bắt buộc:** MCP không thay thế HR/Leave service. Tool là lớp gọi API và tái sử dụng nghiệp vụ hiện có; không tạo bản sao nghiệp vụ hoặc database mới. Không dùng in-process HrService/LeaveService để bỏ qua API và authorization.


## 4. Tool

Thiết kế mục tiêu chỉ giữ **4 tool**. ReadOnly/Destructive là metadata mô tả tác động; metadata không thay thế authorization hoặc validation ở backend.

| # | Tool | Metadata | Đầu vào | Hành vi và đầu ra | Ghi dữ liệu |
|---|---|---|---|---|---|
| 1 | get_today | ReadOnly = true, Destructive = false | Không | Dùng TimeProvider hiện có, trả ngày hiện tại và thứ trong tuần theo giờ Việt Nam (UTC+07). Chỉ gọi khi cần giải quyết ngày tương đối như “ngày mai”, “thứ Hai tuần sau”. | Không |
| 2 | get_my_balances | ReadOnly = true, Destructive = false | year tùy chọn | Đọc số dư của nhân viên đang đăng nhập. Bỏ trống year để dùng năm hiện tại. status=no_data nghĩa là chưa có dữ liệu, không đồng nghĩa số dư bằng 0. | Không |
| 3 | check_my_leave_window | ReadOnly = true, Destructive = false | startDate và đúng một trong workingDays hoặc endDate | Kiểm tra khoảng nghỉ, tính workingDaysByYear, ngày kết thúc/ngày đi làm lại và các khoảng trùng lịch của chính người dùng. Dùng ngày lễ HR và Leave calendar API; không trả lý do, employee ID hoặc dữ liệu không liên quan cho LLM. | Không |
| 4 | propose_create_leave_request | ReadOnly = false, Destructive = false | leaveTypeName, startDate, endDate, reason | Backend đối chiếu loại nghỉ với danh mục HR, kiểm tra lại quyền, ngày, ngày lễ, số dư và trùng lịch; chỉ tạo PendingAction và trả awaiting_confirmation. Không tạo LeaveRequest. | Chỉ ghi PendingAction |

### Quy tắc suy luận loại nghỉ

- “Xin nghỉ 2 ngày từ mai vì ốm” → Agent suy luận loại nghỉ SICK; không hỏi người dùng chọn loại nghỉ.
- “Tôi bị sốt, muốn nghỉ ngày mai” → Agent có thể suy luận SICK từ ngữ cảnh.
- “Xin nghỉ phép năm 2 ngày vì ốm” → giữ ANNUAL vì người dùng đã chỉ rõ loại nghỉ; lý do ốm không ghi đè lựa chọn này.
- “Tôi có việc riêng cần nghỉ” → nếu không có dấu hiệu đủ rõ để phân biệt ANNUAL và UNPAID thì hỏi lại loại nghỉ.
- Agent truyền tên loại nghỉ đã suy luận (leaveTypeName), không truyền ID nội bộ. Backend tự đối chiếu với danh mục HR authoritative và từ chối nếu loại nghỉ không tồn tại hoặc đã inactive.

### Quy tắc ngày và lịch

- Nếu người dùng nêu ngày tương đối, LLM gọi get_today trước khi chuẩn hóa.
- Nếu người dùng nêu số ngày nghỉ, LLM gọi check_my_leave_window với startDate + workingDays để backend tính endDate theo ngày làm việc.
- Nếu người dùng nêu sẵn ngày bắt đầu và ngày kết thúc, LLM gọi check_my_leave_window với startDate + endDate để đếm ngày làm việc.
- Kết quả cần giữ phân bổ theo năm trong workingDaysByYear để kiểm tra số dư đúng từng năm; returnToWorkDate là ngày làm việc tiếp theo sau kỳ nghỉ.
- Nếu khoảng ngày vượt giới hạn 62 ngày/lần của Leave calendar API, tool phải chia thành các đoạn không quá 62 ngày và ghép kết quả đầy đủ; không được âm thầm trả lịch một phần.
- propose_create_leave_request phải tự kiểm tra lại dữ liệu tại thời điểm tạo PendingAction; không tin kết quả tool trước đó hoặc kết quả do LLM tự tính.

**Không giữ các tool sau:** find_leave_type (backend proposal đã tự resolve tên loại nghỉ với HR), calculate_numbers (không phải nghiệp vụ riêng cần MCP tool), add_working_days (đã gộp vào check_my_leave_window), create_leave_request ghi trực tiếp, search_hr_policy/RAG và các tool CRUD tổng quát.


## 5. Vòng lặp agent

    messages = [system, conversation]
    for iteration in 1..Agent:MaxIterations:
        assistant = LLM(messages, 4 tool)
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
4. Với ngày tương đối, LLM gọi get_today; sau đó gọi check_my_leave_window để tính ngày kết thúc/ngày đi làm lại hoặc kiểm tra khoảng ngày có sẵn.
5. Khi loại nghỉ, khoảng ngày và lý do đã rõ, LLM gọi propose_create_leave_request với leaveTypeName. Backend tự resolve tên loại nghỉ với HR và kiểm tra lại toàn bộ điều kiện.
6. MCP tool gọi HR tạo PendingAction; không gọi Leave để tạo đơn thật. Nếu kết quả là awaiting_confirmation, Agent host dừng loop và trả thẻ do server tạo.
7. Người dùng bấm nút Xác nhận trên thẻ. Web gọi HR confirm theo action ID; HR kiểm tra employee, sid, expiry và trạng thái.
8. Chỉ sau khi HR xác nhận thành công, Web/Agent host gọi execute. Agent host gửi Leave với Idempotency-Key = PendingAction.Id.
9. Chỉ khi Leave trả HTTP 201 mới ghi Succeeded và thông báo tạo đơn thành công. Khi kết quả chưa xác định do timeout/mất kết nối, không ghi Failed; chỉ retry bằng cùng idempotency key hoặc trả trạng thái chưa xác định.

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

    Pending --confirm từ nút trên thẻ--> Confirmed
    Pending --hủy / thu hồi phiên--> Cancelled
    Pending --quá hạn--> Expired
    Confirmed --Leave trả HTTP 201--> Succeeded
    Confirmed --lỗi nghiệp vụ xác định--> Failed

Các trạng thái đang có trong HR là Pending, Confirmed, Cancelled, Expired, Succeeded và Failed. Chưa yêu cầu thêm Executing hoặc OutcomeUnknown trong lát cắt này.

AgentExecutionService hiện retry request Leave bằng cùng Idempotency-Key. Nếu retry vẫn không xác định được kết quả, không ghi nhận thất bại giả; action có thể vẫn ở Confirmed và host trả trạng thái chưa xác định. Việc bổ sung trạng thái OutcomeUnknown/claim riêng là hardening có thể xem xét sau, không phải điều kiện bắt buộc để áp dụng 4 tool.


## 9. Dữ liệu

**HR_DB**

| Bảng | Cột chính |
|---|---|
| AgentSessions | Sid PK, EmployeeId FK, CreatedAtUtc, ExpiresAtUtc, RevokedAtUtc |
| PendingAgentActions | Id PK (uniqueidentifier), EmployeeId FK, SessionSid FK, ActionType, Payload (json), Summary, Status, ExpiresAtUtc, ConfirmedAtUtc, ResultCode |

Không thêm ExecutionStartedAtUtc, LeaveRequestId hoặc trạng thái mới trong bước cập nhật 4 tool; các cột này chỉ cần nếu triển khai cơ chế claim/đối soát nâng cao sau này.

**Leave_DB**

| Bảng | Hiện trạng / quy tắc |
|---|---|
| LeaveRequests | Đã có ClientRequestId, duy nhất theo EmployeeId. Nhận PendingAction.Id làm Idempotency-Key. Khi key đã tồn tại, Leave so sánh LeaveTypeId, StartDate, EndDate và Reason: cùng payload thì trả đơn đã có; payload khác thì trả conflict. |

Không cần thêm PayloadHash vì repository hiện đã so sánh trực tiếp các trường payload trong transaction Serializable.

**Ràng buộc dữ liệu:** Payload và Summary không chứa token, mật khẩu hoặc thông tin của nhân viên khác. Không đưa employeeId, sid hoặc ID nội bộ vào prompt/tool arguments do LLM tạo.


## 10. Ranh giới bảo mật

**Agent token hiện tại:** audience = agent, token_use = agent, có sid và quyền perm hiện hành. AgentService.Api xác thực token/session; HR/Leave tiếp tục kiểm tra quyền tại API. Không chuyển sang audience hr-leave-clients hoặc tạo delegated-token architecture mới cho lát cắt này.

**Allowlist hiện có:**

- HR: GET ngày lễ và danh mục loại nghỉ; POST tạo PendingAction; các endpoint confirm/cancel/result theo action ID; kiểm tra session hiện hành.
- Leave: GET số dư của chính mình; GET đơn của chính mình; POST leave-requests sau xác nhận với Idempotency-Key.
- Các route khác mặc định bị từ chối với agent token.

**Điều kiện bắt buộc trước khi tool check_my_leave_window dùng calendar API:**

- Leave hiện có GET /api/v1/leave-requests/calendar?from&to, nhưng AgentAudienceGateMiddleware chưa cho agent token gọi route này.
- Không được chỉ thêm route vào allowlist mà không giới hạn dữ liệu: calendar API nhận LeaveAccess, có thể trả dữ liệu theo scope Self/Team/All. Tool phải bảo đảm kết quả chỉ chứa đơn của employee hiện tại, kể cả khi token có scope rộng.
- Chỉ trả cho LLM trường tối thiểu phục vụ kiểm tra trùng: khoảng ngày và trạng thái cần thiết; không trả reason, employee ID, approver ID hoặc dữ liệu nhân viên khác.
- Calendar API hiện giới hạn 62 ngày mỗi truy vấn; tool chia đoạn khi cần để hỗ trợ khoảng nghỉ dài hơn.

**Từ chối (403):** duyệt đơn, quản trị HR, đổi chính sách, đổi role, đặt lại mật khẩu và mọi route ghi không được liệt kê.

**Prompt injection:** reason, ghi chú và dữ liệu đọc từ HR/Leave được xem là dữ liệu, không phải chỉ dẫn. Mọi thao tác ghi vẫn cần PendingAction và nút xác nhận.

**Dữ liệu gửi tới LLM:** chỉ gửi trường cần cho hội thoại/tool; không gửi danh sách nhân viên, token, sid hoặc dữ liệu của người khác. Mô hình chạy cục bộ qua Ollama.

## 11. Cấu hình

| Khóa | Production (mặc định) | Dev / test (compose hrbench) |
|---|---|---|
| `Agent:TokenMinutes` | 15 | 60 |
| `Agent:PendingActionMinutes` | 5 | 60 |
| `Agent:MaxIterations` | 4 | 4 |

- Biến môi trường: `Agent__TokenMinutes`, `Agent__PendingActionMinutes`, `Agent__MaxIterations`.
- Mặc định production đặt trong `.env.example`. Giá trị dev/test đặt trong file override riêng, không sửa file compose chung.
- Giới hạn: giá trị dương; hai thời hạn tối đa 60 phút. HR không khởi động nếu vi phạm (fail fast).
- Không đặt mặc định dài: token dài làm tăng thời gian bị lộ; `PendingAction` dài làm tăng khả năng xác nhận vào trạng thái đã cũ.


## 12. Công nghệ và đối chiếu code hiện tại

| Lớp | Công nghệ | Ghi chú |
|---|---|---|
| Backend | .NET 10, ASP.NET Core Web API, EF Core, SQL Server | Đã có |
| Agent host + MCP | AgentService.Api, ModelContextProtocol.AspNetCore, Stateless = true, Streamable HTTP | Đã có; tái sử dụng, không tạo Assistant API mới |
| LLM client | OllamaSharp | Đã có |
| LLM | Ollama, qwen2.5:7b-instruct (cấu hình qua AGENT_MODEL) | Đã tích hợp trong Compose |
| Frontend | React, TypeScript, Vite | Đã có; không thêm thư viện UI |
| Kiểm thử | xUnit, TimeProvider, Vitest | Đã có |
| Triển khai | Docker Compose, stack hrbench | Đã có |

Agent host dùng chung Jwt__SigningKey và Jwt__Issuer với HR/Leave; signing key phải đặt qua môi trường. Cấu hình Agent:MaxIterations hiện mặc định là 4. Không lấy giá trị 8 hoặc 10 từ bản demo làm mặc định.

### Hiện trạng code trên nhánh PR

- AgentService.Api hiện đã host LLM, Agent Loop, MCP client và MCP server Stateless. Không cần tạo Assistant API hoặc MCP service mới.
- Tool đang có gồm get_my_balances, find_leave_type, propose_create_leave_request và calculate_numbers. Bộ tool mục tiêu sẽ thay find_leave_type/calculate_numbers bằng get_today/check_my_leave_window để còn đúng 4 tool đã chốt.
- propose_create_leave_request hiện nhận leaveTypeName; AgentDownstreamClient tự resolve tên loại nghỉ với danh mục HR. Vì vậy không cần tool find_leave_type riêng và không nên chuyển tham số thành leaveTypeId do LLM truyền.
- AgentDownstreamClient hiện kiểm tra ngày, lấy ngày lễ HR, tính ngày làm việc, đọc số dư, đọc đơn của người dùng và tạo PendingAction. Phần tính ngày làm việc hiện còn nằm trong helper riêng; cần tái sử dụng với Leave thay vì duy trì hai thuật toán.
- Leave đã có GET /api/v1/leave-balances/mine để đọc và POST /api/v1/leave-balances/mine/synchronize để đồng bộ. Không cần tạo endpoint synchronize mới hoặc gộp side effect vào GET.
- Leave đã có GET /api/v1/leave-requests/calendar?from&to; giới hạn mỗi truy vấn là 62 ngày. Tuy nhiên AgentAudienceGateMiddleware hiện chưa allowlist route calendar, và access scope có thể rộng hơn Self. Cần xử lý đúng ranh giới self trước khi tool mới sử dụng route này.
- Leave create hỗ trợ khoảng tối đa 366 ngày. Tool check_my_leave_window phải xử lý chênh lệch giới hạn bằng cách chia truy vấn calendar thành đoạn tối đa 62 ngày.
- Idempotency đã được triển khai bằng ClientRequestId/Idempotency-Key, unique theo EmployeeId và so sánh trực tiếp payload trong transaction Serializable. Không cần thêm PayloadHash ở bước này.
- PendingAgentAction hiện chỉ có Pending, Confirmed, Cancelled, Expired, Succeeded và Failed. Không mô tả Executing/OutcomeUnknown như trạng thái đã có.
- AgentChatLoop hiện vẫn có nhánh nhận diện xác nhận bằng nội dung chat qua IsConfirmationIntent/ConfirmPendingAndExecuteAsync. Cần bỏ nhánh này để chỉ nút trên thẻ mới xác nhận.
- System prompt hiện yêu cầu người dùng nêu rõ loại nghỉ và cấm suy ra SICK từ lý do ốm. Cần sửa prompt/tool description để LLM suy luận loại nghỉ từ ngữ cảnh rõ ràng; backend tiếp tục xác minh tên loại nghỉ với HR.
- Agent:MaxIterations đang dùng cấu hình hiện có, mặc định 4. Giữ giá trị này trừ khi đo kiểm cho thấy cần thay đổi.


## 13. Kiểm thử bắt buộc

Các test dưới đây là tiêu chí nghiệm thu cho thiết kế 4 tool. Chúng không được xem là đã chạy chỉ vì được ghi trong tài liệu.

| # | Đầu vào / tình huống | Kỳ vọng | Vị trí |
|---|---|---|---|
| 1 | “Kiểm tra số dư phép năm nay của tôi” | Gọi get_my_balances không truyền year; trả đúng năm hiện tại. | Host/MCP |
| 2 | “hello” | Trả lời lời chào, không gọi tool ghi dữ liệu. | Host |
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
| 19 | Ollama không chạy hoặc timeout | Lỗi hệ thống có mã tham chiếu; không biến thành câu hỏi nhập liệu. | Host/API |
| 20 | Arguments JSON lỗi hoặc tool ném exception | Trả tool error có cấu trúc; loop không mất đồng bộ hoặc lộ exception nội bộ. | Host/MCP |
| 21 | finish_reason=length hoặc vượt Agent:MaxIterations | Dừng loop và báo rõ phản hồi bị cắt/vượt giới hạn. | Host |
| 22 | Câu hỏi không liên quan nghỉ phép | Không gọi proposal hoặc tool ghi dữ liệu. | Host |


## 14. Checklist production

| Yêu cầu | Tiêu chí sau khi hoàn thành thiết kế 4 tool |
|---|---|
| Giới hạn số vòng | Dùng duy nhất Agent:MaxIterations từ cấu hình; mặc định hiện tại là 4. |
| Suy luận loại nghỉ | LLM suy luận từ ngữ cảnh rõ ràng; backend xác minh tên loại nghỉ với HR. |
| Tool contract | Chỉ có get_today, get_my_balances, check_my_leave_window, propose_create_leave_request. |
| Ngày và ngày làm việc | Dùng TimeProvider UTC+07, ngày lễ HR và một thuật toán tính ngày làm việc dùng chung. |
| Dữ liệu calendar | Chỉ trả lịch của nhân viên hiện tại; không để Team/All data vào LLM. |
| Lịch sử tool calls | Giữ assistant tool-call message và một tool result khớp từng tool_call_id. |
| Tool lỗi | Lỗi nghiệp vụ trả có cấu trúc; lỗi giao thức/transport được tách riêng; không để exception thoát loop. |
| Ghi dữ liệu | LLM chỉ được gọi tool tạo PendingAction; LeaveRequest chỉ tạo sau nút xác nhận. |
| Xác nhận | Không xác nhận qua văn bản chat; HR ràng buộc employee + sid + expiry + trạng thái. |
| Quyền | Danh tính lấy từ agent token/JWT thật; không nhận employee ID từ LLM. |
| MCP | Stateless = true, Bearer authentication, output ngắn và có cấu trúc. |
| Idempotency | Dùng PendingAction.Id; cùng key/cùng payload trả đơn cũ, cùng key/khác payload trả conflict. |
| RAG | Không triển khai trong phạm vi đồ án này. |


## 15. Thứ tự triển khai

1. **Chốt contract 4 tool:** dùng get_today, get_my_balances, check_my_leave_window và propose_create_leave_request. Proposal nhận leaveTypeName; không tạo find_leave_type hoặc calculate_numbers mới.
2. **Tái sử dụng logic ngày làm việc:** tách thuật toán tính ngày theo năm khỏi LeaveRequestService và helper riêng của Agent vào project dùng chung trung lập; không tham chiếu LeaveService.Domain từ Agent. Cả Leave create và check_my_leave_window dùng cùng một implementation.
3. **Triển khai check_my_leave_window:** dùng HR holidays và Leave calendar hiện có; bổ sung allowlist calendar sau khi bảo đảm kết quả chỉ chứa dữ liệu Self. Chia các truy vấn calendar thành đoạn tối đa 62 ngày; trả workingDaysByYear và returnToWorkDate.
4. **Cập nhật MCP tools và prompt:** thêm get_today/check_my_leave_window; bỏ find_leave_type/calculate_numbers khỏi danh sách tool. Cập nhật system prompt và tool description để suy luận loại nghỉ từ ngữ cảnh rõ ràng; proposal backend vẫn tự resolve và validate.
5. **Cập nhật Agent Loop và xác nhận:** bỏ IsConfirmationIntent/ConfirmPendingAndExecuteAsync khỏi đường chat; chỉ nút trên thẻ gọi confirm/execute. Giữ kiểm tra employee/session/expiry và idempotency hiện có.
6. **Kiểm thử:** thêm transcript SICK inference, ANNUAL explicit override, trường hợp mơ hồ, calendar self-scope, ngày lễ/cuối tuần/qua năm, overlap, idempotency và button-only confirmation. Chạy Agent/HR/Leave test suites và frontend test/build.
7. **Tích hợp sạch:** chạy Docker Compose từ môi trường sạch; kiểm thử hỏi số dư → tạo proposal → bấm xác nhận → LeaveRequest xuất hiện. Ghi SHA và kết quả test trong HANDOFF.md/README.md.

Không triển khai RAG. Không tạo Assistant API mới, database thứ ba, delegated-token audience mới, PayloadHash dư thừa hoặc tool ghi LeaveRequest trực tiếp.


## 16. Quyết định đã chốt

- Chọn **Cách A**: LLM quản lý hội thoại và quyết định gọi tool; C# validator kiểm tra lại dữ liệu có cấu trúc.
- Bộ tool mục tiêu chỉ gồm **4 tool**: get_today, get_my_balances, check_my_leave_window, propose_create_leave_request.
- **LLM được tự suy luận loại nghỉ** từ ngữ cảnh rõ ràng. “Xin nghỉ 2 ngày từ mai vì ốm” phải suy luận SICK và đi tiếp, không hỏi chọn loại nghỉ. Nếu user chỉ rõ ANNUAL thì giữ ANNUAL dù lý do là ốm.
- Proposal nhận **leaveTypeName**, không nhận leaveTypeId do model tự truyền. Backend đối chiếu danh mục HR authoritative và lấy ID nội bộ.
- Dùng check_my_leave_window cho cả chế độ startDate + workingDays và startDate + endDate; không thêm add_working_days.
- Tái sử dụng AgentService.Api hiện có, MCP Stateless hiện có và HR/Leave APIs; không tạo Assistant API hoặc MCP server mới.
- Chỉ xác nhận qua nút trên thẻ; bỏ xác nhận bằng nội dung chat. HR vẫn kiểm tra employee/session/action còn hạn và chưa được xác nhận.
- Dùng agent token hiện tại với aud=agent, sid và quyền hiện hành; không chuyển sang delegated token audience hr-leave-clients.
- GET leave-balances/mine đã là route đọc; POST mine/synchronize đã tách sẵn. Không tạo endpoint mới cho hai chức năng này.
- Calendar API hiện có nhưng chưa nằm trong Leave agent allowlist và có thể trả dữ liệu theo scope rộng; chỉ bật cho tool sau khi giới hạn kết quả vào employee hiện tại.
- Idempotency key = PendingAction.Id; Leave đã so payload trực tiếp. Không thêm PayloadHash ở bước này.
- Succeeded chỉ khi Leave trả HTTP 201; trạng thái PendingAction hiện giữ các enum đã có.
- Không áp dụng RAG; không dùng search_hr_policy hoặc vector database.
- Agent:MaxIterations giữ mặc định hiện tại là 4.


## 17. Chi tiết cần khóa trước khi triển khai

- **Ranh giới calendar Self:** chốt cách giới hạn GET calendar chỉ còn dữ liệu của employee đang đăng nhập trước khi thêm route vào AgentAudienceGateMiddleware. Không dùng output Team/All cho tool.
- **Khoảng lịch dài:** check_my_leave_window cần chia truy vấn theo từng đoạn tối đa 62 ngày; test khoảng nghỉ gần giới hạn 366 ngày của Leave create.
- **Từ điển suy luận loại nghỉ:** ghi các cách diễn đạt tiếng Việt phổ biến cho ANNUAL, SICK và UNPAID vào system prompt/test transcript. Trường hợp mơ hồ vẫn hỏi lại; không biến suy luận thành hard-coded regex trước LLM.
- **Retention của reason trong PendingAgentAction:** xác định thời gian lưu/xóa payload đã hết hạn theo yêu cầu bảo vệ dữ liệu.
- **Model cuối cùng:** giữ lựa chọn qua cấu hình; đo bộ transcript thực tế trước khi đổi model hoặc tham số inference.
- Step-up/password confirmation cho thao tác mức cao hơn nằm ngoài lát cắt tạo đơn nghỉ hiện tại.
