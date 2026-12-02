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

1. **LLM điều khiển hội thoại và lựa chọn tool.** Model hiểu ý định, giữ ngữ cảnh các lượt chat, xác định trường còn thiếu và quyết định gọi tool phù hợp. Không dùng Regex/orchestrator C# làm đường chính để phân loại ý định hoặc tự ráp hội thoại.
2. **Ứng dụng thực thi tool.** LLM chỉ phát sinh tool call và tham số; Agent host kiểm tra schema, quyền, thực thi qua MCP, nhận kết quả và gửi lại đúng message role=tool với tool_call_id tương ứng.
3. **C# kiểm tra xác định, không đoán ý định.** get_today và add_working_days cung cấp dữ liệu ngày/lịch bằng code. VietnameseDateParser và lớp validator chỉ kiểm tra ngày/giá trị do model đề xuất (định dạng, ngày không ở quá khứ, thứ tự ngày, số ngày làm việc khớp lịch HR); không tự chọn loại nghỉ hoặc trích xuất hội thoại thay LLM.
4. **Quyền do API quyết định.** Agent không có bảng quyền riêng. HR và Leave kiểm tra quyền, scope và nghiệp vụ như với mọi request.
5. **Token không đi qua LLM.** LLM chỉ nhận schema và kết quả tool tối thiểu; không nhận token, sid, employee ID hoặc thông tin xác thực.
6. **Đề xuất tách khỏi thực thi.** propose_create_leave_request chỉ tạo PendingAction ở HR và trả awaiting_confirmation. Không tool nào được gọi POST /leave-requests để tạo đơn thật.
7. **Xác nhận chỉ qua nút trên thẻ.** Tin nhắn chat như “xác nhận”, “đồng ý” hoặc “tạo đi” không thực thi PendingAction. Frontend gửi yêu cầu confirm bằng ID của thẻ; HR xác minh action thuộc đúng employee/session, còn hạn và chưa được xác nhận.
8. **MCP stateless và lỗi có phân loại.** Mỗi request mang Bearer agent token đã xác thực. Lỗi nghiệp vụ của tool được trả về LLM để diễn giải; lỗi giao thức, lỗi kết nối và lỗi LLM được xử lý riêng, không giả dạng lỗi thiếu thông tin.
9. **Fail closed.** Không đủ dữ liệu, loại nghỉ không tồn tại, kết quả lịch không rõ, không đủ số dư hoặc dịch vụ lỗi thì không tạo PendingAction. Không suy ra “nghỉ ốm” chỉ từ lý do “bị ốm”.
10. **Không RAG trong phạm vi này.** Tra cứu số dư, lịch và tạo đơn dùng API/service nghiệp vụ hiện có; không dùng embedding/vector search thay dữ liệu giao dịch.


## 3. Thành phần

| Thành phần | Vai trò |
|---|---|
| Web (React) | Nút chat nổi, khung hội thoại, thẻ đề xuất và nút xác nhận/hủy. Giữ agent token trong component memory; xác nhận chỉ phát sinh từ thao tác bấm nút, không từ nội dung chat. Gọi Agent API qua /agent-api, không gọi MCP trực tiếp. |
| Agent host | Host quản lý LLM, lịch sử hội thoại, Agent Loop, giới hạn iteration, ánh xạ tool owner và bảo vệ kết quả trả người dùng. Không chạy orchestrator C# trước LLM để quyết định luồng tạo nghỉ. |
| MCP server (.NET, Stateless = true) | Công bố tool đọc/tính toán và tool đề xuất. Tool dùng DI/request context để lấy danh tính từ token; gọi HR/Leave qua HTTP, không truy cập DB trực tiếp. |
| MCP client | Kết nối từ Agent host tới MCP endpoint, lấy tools/list, gọi tools/call; chuyển tiếp Authorization của request hiện tại qua header HTTP. |
| LLM | Hiểu ngôn ngữ tự nhiên, duy trì ngữ cảnh, chọn tool và điền tham số. Không nhận token/employee ID, không có tool tạo LeaveRequest hay xác nhận PendingAction. |
| HR Service | Cấp/kiểm tra agent session, danh mục loại nghỉ/lịch ngày lễ, tạo và quản lý PendingAction, xác nhận action theo ID từ nút trên thẻ. |
| Leave Service | Kiểm tra lại nghiệp vụ, số dư, ngày làm việc và tạo LeaveRequest sau khi action đã được xác nhận; dùng idempotency để chống tạo trùng. |
| C# date validator | Kiểm tra lại ngày và số ngày làm việc do tool cung cấp/LLM truyền vào; không làm bộ phân tích ý định hoặc bộ điều phối hội thoại. |

**Ranh giới bắt buộc:** MCP không thay thế HR/Leave service. Tool có thể là wrapper gọi API hiện có; không tạo bản sao nghiệp vụ hoặc database mới. Không dùng in-process HrService để bỏ qua API và authorization.


## 4. Tool

ReadOnly/Destructive là metadata để mô tả tác động của tool cho host/reviewer; metadata không thay thế authorization hoặc validation ở backend.

| Tool | Tình trạng | Metadata | Hành vi | Ghi dữ liệu |
|---|---|---|---|---|
| get_today() | Bổ sung | ReadOnly = true, Destructive = false | Bọc TimeProvider hiện có, trả ngày hiện tại theo UTC+07 và thứ trong tuần. Không tạo nguồn thời gian hoặc dịch vụ lịch mới. Dùng khi LLM cần phân giải ngày tương đối; cùng nguồn thời gian với system prompt. | Không |
| add_working_days(startDate, days?, endDate?) | Bổ sung | ReadOnly = true, Destructive = false | Dùng lịch ngày lễ authoritative từ HR và logic tính ngày làm việc hiện có. Chỉ chấp nhận một trong hai chế độ: days để tính ngày kết thúc từ startDate, hoặc endDate để đếm số ngày làm việc trong khoảng startDate–endDate. Trả endDate, workingDays và returnToWorkDate. Không để LLM tự đếm ngày. | Không |
| get_my_balances(year?) | Giữ lại | ReadOnly = true, Destructive = false | Đọc số dư của nhân viên đang đăng nhập. Bỏ trống năm để dùng năm hiện tại. Không có dòng số dư trả status=no_data, khác với số dư thực tế bằng 0. | Không |
| find_leave_type(name) | Giữ lại | ReadOnly = true, Destructive = false | Tra cứu tên loại nghỉ theo danh mục authoritative từ HR, hỗ trợ bí danh tiếng Việt. Trả tên chuẩn hoặc danh sách lựa chọn khi mơ hồ; không yêu cầu LLM truyền ID. Nếu không tìm thấy hoặc mơ hồ, hỏi người dùng chọn; không tự suy ra từ lý do. | Không |
| propose_create_leave_request(leaveTypeName, startDate, endDate, reason) | Chuyển từ logic host hiện tại thành MCP tool | ReadOnly = false, Destructive = false | Chỉ gọi khi đã rõ bốn trường. Backend nhận tên loại nghỉ, tự đối chiếu danh mục HR để lấy ID thật; xác minh ngày, lịch, số dư, trùng lịch và quyền rồi chỉ tạo PendingAction (LEAVE_CREATE, Pending). Trả status=awaiting_confirmation để host dựng thẻ và dừng loop. | Có ghi PendingAction; **không tạo LeaveRequest** |

**Không đưa các tool demo sau vào hệ thống:** `calculate_numbers` (không phục vụ trực tiếp nghiệp vụ HR Leave; phép tính ngày/số dư phải do service nghiệp vụ thực hiện), `create_leave_request` ghi trực tiếp (vi phạm xác nhận hai bước), `search_hr_policy`/RAG (ngoài phạm vi), và các tool CRUD tổng quát không gắn với chức năng đã có.

**Nguyên tắc chọn tool:** ưu tiên bọc lại TimeProvider, HR calendar API và service hiện có; không nhân bản business logic, không thêm database/vector store và không cấp tool chỉ để minh họa khả năng MCP.

**Quy tắc ngày và loại nghỉ**

- Nếu người dùng nêu số ngày nghỉ: LLM gọi get_today khi cần, sau đó add_working_days(startDate, days) để có ngày kết thúc; không tự cộng ngày hoặc tự bỏ ngày lễ.
- Nếu người dùng nêu sẵn cả ngày bắt đầu và ngày kết thúc: LLM gọi add_working_days(startDate, endDate) để đếm ngày làm việc trong khoảng; không để LLM tự đếm. Hai chế độ trả cùng cấu trúc kết quả chuẩn.
- add_working_days tái sử dụng lịch holidays authoritative và thuật toán tính ngày làm việc đang có trong AgentDownstreamClient/HR flow; chỉ tách ra thành method dùng chung để MCP tool gọi, không viết một thuật toán thứ hai.
- get_today dùng TimeProvider UTC+07 đã đăng ký trong Agent host; không thêm nguồn giờ độc lập. System prompt và tool phải thống nhất cùng TimeProvider.
- VietnameseDateParser chỉ parse/validate chuỗi ngày do LLM chuyển sang định dạng chuẩn. Validator kiểm tra ngày không trước hôm nay, endDate >= startDate, loại nghỉ tồn tại/đang hoạt động và số ngày làm việc khớp kết quả lịch HR.
- find_leave_type trả tên chuẩn, không buộc LLM giữ ID nội bộ. propose_create_leave_request nhận leaveTypeName và backend tự đối chiếu danh mục HR authoritative để xác định ID thật.
- Không truyền employeeId vào bất kỳ tool nào. Danh tính luôn lấy từ agent token đang đăng nhập.
- Tool đề xuất có thể thay đổi trạng thái PendingAction, nhưng không có tool confirm hoặc create_leave_request cho LLM.


## 5. Vòng lặp agent

    messages = [system, conversation]
    for iteration in 1..Agent:MaxIterations:
        assistant = LLM(messages, available_tools)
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

**Quy tắc message history**

1. Message assistant chứa tool calls phải được append trước các message role=tool.
2. Mỗi tool call phải có đúng một kết quả role=tool với tool_call_id khớp; nếu model phát nhiều tool calls thì xử lý đủ từng call hoặc trả lỗi tương ứng, không bỏ sót.
3. Parse arguments theo JSON/schema; JSON sai hoặc tham số thiếu/sai kiểu phải trả tool error an toàn.
4. Nội dung role=tool luôn là chuỗi JSON hoặc text đã chuẩn hóa; không đưa object tùy ý vào history.
5. Tool error nghiệp vụ có thể được gửi lại cho LLM để giải thích tự nhiên; lỗi MCP protocol/transport không được giả thành lỗi nghiệp vụ.
6. Khi propose_create_leave_request trả awaiting_confirmation, host trả thẻ ngay và không yêu cầu LLM tiếp tục. Không được phát sinh tool call tạo đơn thật.
7. Agent:MaxIterations là cấu hình duy nhất điều khiển số vòng; dùng giá trị cấu hình hiện có (mặc định 4), không lấy max_iter=10 từ notebook làm mặc định đồ án.

Loop phải gửi lại đầy đủ history sau mỗi lần gọi model vì LLM không lưu trạng thái giữa các request. Log iteration, tool name, parameter keys đã lọc và thời gian thực thi; không log token, nội dung nhạy cảm hoặc toàn bộ payload.

## 6. Cấp token agent (bật trợ lý)

1. Người dùng đã đăng nhập. Bấm "Dùng trợ lý".
2. Web gọi `POST /agent-sessions` (HR), kèm access token hiện tại.
3. HR xác minh phiên; tạo `AgentSessions` (`Sid`, `EmployeeId`, `ExpiresAtUtc` = +`Agent:TokenMinutes`); cấp agent token: `aud=agent`, `sid`, quyền = `perm` hiện tại; ghi `AuthzAuditLog`.
4. Web giữ token trong bộ nhớ và gửi Bearer token tới Agent API (`/api/v1/agent/chat`, `/api/v1/agent-actions/{id}/execute`) và HR action endpoints. Agent host mới là thành phần kết nối MCP.

Token bị từ chối (401) khi hết hạn, khi đăng xuất, khi đổi quyền, hoặc khi tài khoản bị tắt. Đổi quyền và tắt tài khoản thu hồi các `sid` liên quan.


## 7. Luồng tạo đơn

**Luồng mục tiêu theo Cách A**

1. Người dùng gửi yêu cầu và frontend chuyển toàn bộ conversation history tới Agent host cùng Bearer agent token.
2. Host gửi system prompt và lịch sử hội thoại cho LLM kèm tool list được lấy từ MCP.
3. LLM hỏi thêm nếu thiếu loại nghỉ, ngày bắt đầu, ngày kết thúc/số ngày hoặc lý do. Khi ngày tương đối/thiếu năm, LLM gọi get_today.
4. LLM gọi find_leave_type để xác minh loại nghỉ khi cần. ID loại nghỉ lấy từ danh mục HR, không do người dùng tự nhập.
5. LLM gọi add_working_days để tính ngày kết thúc hoặc đếm ngày làm việc qua lịch HR; không tự tính nhẩm.
6. C# validator kiểm tra lại ngày, loại nghỉ và số ngày làm việc. Nếu không hợp lệ, trả lỗi tool có cấu trúc; không tạo đề xuất.
7. Khi đủ dữ liệu, LLM gọi propose_create_leave_request. MCP tool gọi HR để tạo PendingAction, không gọi Leave để tạo đơn thật.
8. Nếu kết quả đã xác minh là awaiting_confirmation, Agent host dừng loop ngay và trả thẻ PendingAction cho Web.
9. Người dùng bấm nút Xác nhận trên thẻ. Web gọi HR confirm theo action ID; HR kiểm tra employee, sid, expiry và trạng thái.
10. Chỉ sau khi HR xác nhận thành công, Web/Agent host gọi execute. Agent host kiểm tra trạng thái Confirmed rồi gọi Leave với Idempotency-Key = PendingAction.Id.
11. Chỉ khi Leave trả HTTP 201 mới đánh dấu Succeeded và thông báo tạo đơn thành công. Lỗi/timeout được đánh dấu Failed; không đoán trạng thái.

**Quy tắc an toàn**

- Ví dụ phải nêu rõ loại nghỉ. Nếu người dùng chỉ nói “bị ốm” như lý do mà chưa chọn loại nghỉ, Agent phải hỏi loại nghỉ; không suy ra SICK.
- Nếu thiếu một trong bốn trường (loại nghỉ, ngày bắt đầu, ngày kết thúc/số ngày, lý do), LLM hỏi tự nhiên đúng phần thiếu; không gọi tool đề xuất.
- Nếu ngày tương đối, LLM gọi get_today trước khi chuẩn hóa. Nếu có số ngày nghỉ, gọi add_working_days để tính ngày kết thúc; nếu người dùng cho ngày kết thúc, dùng chế độ đếm ngày làm việc của tool lịch. C# kiểm tra lại dữ liệu chuẩn hóa.
- Nếu kết quả propose_create_leave_request không phải awaiting_confirmation, không dựng thẻ. Trả lỗi nghiệp vụ qua Agent Loop để model giải thích, không khẳng định đã tạo đề xuất.
- Người dùng chỉ xác nhận bằng nút trên thẻ. Câu chat “xác nhận”, “đồng ý”, “tạo đi” không gọi confirm hoặc execute.
- Frontend chỉ gọi execute sau khi endpoint HR xác nhận action ID từ nút và trả trạng thái thành công.
- Succeeded chỉ khi Leave trả HTTP 201. Timeout ghi Failed, không đoán. Thử lại an toàn nhờ Idempotency-Key.

## 8. Trạng thái PendingAction

```mermaid
stateDiagram-v2
    [*] --> Pending: propose
    Pending --> Confirmed: confirm (UPDATE có điều kiện, một lần)
    Pending --> Cancelled: hủy hoặc đăng xuất
    Pending --> Expired: quá Agent:PendingActionMinutes
    Confirmed --> Succeeded: Leave 201
    Confirmed --> Failed: Leave 409/422/503/timeout
    Succeeded --> [*]
    Failed --> [*]
    Cancelled --> [*]
    Expired --> [*]
```

Chỉ có một đường vào `Confirmed`, nên xác nhận đồng thời chỉ một lần thành công.

## 9. Dữ liệu

**HR_DB**

| Bảng | Cột chính |
|---|---|
| `AgentSessions` | `Sid` PK, `EmployeeId` FK, `CreatedAtUtc`, `ExpiresAtUtc`, `RevokedAtUtc` |
| `PendingAgentActions` | `Id` PK (uniqueidentifier), `EmployeeId` FK, `SessionSid` FK, `ActionType`, `Payload` (json), `Summary`, `Status`, `ExpiresAtUtc`, `ConfirmedAtUtc`, `ResultCode` |

**Leave_DB**

| Bảng | Thay đổi |
|---|---|
| `LeaveRequests` | Thêm `ClientRequestId` (unique theo `EmployeeId`), nhận `PendingAction.Id` làm khóa idempotency |

Ràng buộc: `Payload` và `Summary` không chứa mật khẩu hoặc token (test bắt buộc).

**Lý do đặt trong HR_DB, không tạo DB riêng:** phiên, quyền và thu hồi thuộc HR; một transaction kiểm tra được đổi quyền và tắt tài khoản. DB thứ ba làm tăng migration, cấu hình và bàn giao mà không có lợi ích kiểm chứng. Không dùng Redis cho trạng thái này vì đây là trạng thái quyết định (đã xác nhận hay chưa, đã dùng hay chưa).

## 10. Ranh giới bảo mật

**Allowlist agent token** (khai báo tường minh trong HR và Leave, mặc định từ chối):

- Đọc số dư của chính mình.
- Đọc đơn của chính mình.
- Đọc loại nghỉ được chọn và lịch ngày lễ (chỉ dữ liệu danh mục, dùng cho kiểm tra trước).
- `POST leave-requests` (có `Idempotency-Key`).
- `POST /agent-sessions`, `POST /agent-actions`, `POST /agent-actions/{id}/confirm`.

**Từ chối `aud=agent`** (403): mọi route ghi khác, duyệt đơn, quản trị HR, đổi chính sách, đổi role, đặt lại mật khẩu.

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

## 12. Công nghệ

| Lớp | Công nghệ | Ghi chú |
|---|---|---|
| Backend | .NET 10, ASP.NET Core Web API, EF Core, SQL Server | Đã có |
| Xác thực | JWT (agent token có `aud`, `sid`) | Mở rộng cơ chế có sẵn |
| Cache | Redis | Chỉ cache đọc, không dùng cho agent |
| MCP server | `ModelContextProtocol.AspNetCore` 2.4.0, `Stateless = true`, Streamable HTTP | Đã triển khai trong Agent host |
| Client LLM | `Microsoft.Extensions.AI` 10.11.0 | Đồng bộ với phiên bản abstraction MCP SDK tham chiếu |
| Vòng lặp agent | Viết tay trong host | Không dùng Semantic Kernel / Agent Framework |
| Nhà cung cấp LLM | OllamaSharp 5.5.2, Ollama container, `qwen2.5:7b-instruct` | Model được giữ nạp; chat có timeout riêng dài hơn API thông thường để hỗ trợ cold start |
| Frontend | React, TypeScript, Vite | Đã có; không thêm thư viện UI |
| Kiểm thử | xUnit, `TimeProvider` (clock giả), Vitest | LLM giả cho test vòng lặp |
| Triển khai | Docker Compose (stack `hrbench` để test) | Đã có |

Agent host dùng chung `Jwt__SigningKey` và `Jwt__Issuer` với HR/Leave; phải đặt signing key qua môi trường, không lưu khóa trong appsettings. Trong Docker Compose, Agent API mở tại `http://localhost:8083`, Ollama chạy trong service `ollama`, và model chọn bằng `AGENT_MODEL`; `OLLAMA_KEEP_ALIVE=-1` giữ model trong bộ nhớ để tránh cold start lặp lại. Agent chờ tối đa 4 phút cho Ollama và web chờ tối đa 3 phút cho chat; yêu cầu đầu tiên sau khi container khởi động vẫn có thể chậm do nạp model. Khi chạy local, `Agent:McpEndpoint` mặc định theo launch profile tại `http://localhost:5049/mcp`.

### Hiện trạng code trước khi chuyển đổi sang Cách A

- HR lưu AgentSession/PendingAgentAction; xác nhận/cancel là cập nhật SQL có điều kiện. Agent token được kiểm tra audience, session và quyền hiện hành.
- Xác nhận bằng chat được HR giới hạn theo employee + sid; chỉ xác nhận nguyên tử khi có duy nhất một đề xuất còn hạn.
- Đây là hiện trạng của code trước khi triển khai thiết kế mục tiêu: cần bỏ đường chat confirm/confirm-pending và chuyển quyết định tạo proposal từ orchestrator C# trước LLM sang tool call do LLM lựa chọn.
- Leave giới hạn agent token vào các route tự phục vụ; tạo đơn kiểm tra action đã xác nhận và dùng `Idempotency-Key` để chống tạo trùng.
- Agent host xác minh token và session với HR, chuyển tiếp token chỉ trong header HTTP tới MCP/HR/Leave; token không được đưa vào messages hoặc kết quả gửi cho LLM.
- MCP chỉ cấp tool đọc số dư, tra cứu loại nghỉ và tính toán cho LLM. Bộ điều phối C# trích xuất yêu cầu nghỉ, xác minh loại nghỉ, ngày làm việc/ngày lễ, số dư và trùng lịch trước khi tạo PendingAction; Leave vẫn kiểm tra lại khi thực thi.
- Luồng tạo nghỉ chạy trước vòng LLM; khi thiếu dữ liệu, host chỉ hỏi các trường còn thiếu. Khi đủ dữ liệu, host trả thẻ hoặc lỗi nghiệp vụ trực tiếp, không dựa vào tool-call hay lời xác nhận do model tự sinh.
- Endpoint execute chỉ đọc action đã xác nhận, gửi đơn tới Leave với idempotency key và chỉ đánh dấu `Succeeded` khi Leave trả HTTP 201.
- Web đã có nút chat nổi và khung chat responsive; hỗ trợ gửi câu hỏi, hiển thị thẻ PendingAction, xác nhận/hủy qua nút hoặc tin nhắn và cập nhật trạng thái thẻ. Agent token chỉ giữ trong memory, được xóa khi session frontend hết hạn/unmount; backend revoke session khi logout. Agent tests, HR tests và widget tests/build đã chạy đạt; E2E thực tế vẫn cần đăng nhập.
- Trong Compose, Ollama dùng volume riêng; đảm bảo model `qwen2.5:7b-instruct` đã có trước khi gửi chat. SQL/Redis/Docker availability vẫn cần kiểm tra trên máy triển khai.


## 13. Kiểm thử bắt buộc

Các test dưới đây là điều kiện nghiệm thu cho Cách A. Chúng chưa được xem là đã chạy chỉ vì được ghi trong tài liệu.

| # | Đầu vào / tình huống | Kỳ vọng | Vị trí |
|---|---|---|---|
| 1 | “Kiểm tra số dư phép năm nay của tôi” | LLM gọi get_my_balances không truyền năm; không hỏi loại nghỉ. | Host/MCP |
| 2 | “Kiểm tra số ngày nghỉ dư của tôi” | Trả toàn bộ loại nghỉ năm hiện tại; không tự chọn một loại. | Host/MCP |
| 3 | “hello” | Trả lời lời chào; không gọi MCP tool. | Host |
| 4 | “Xin nghỉ phép năm ngày mai 1 ngày vì ốm” | Gọi get_today, add_working_days, rồi propose_create_leave_request; ngày tính theo lịch HR. Giữ loại phép năm dù lý do là ốm. | Host/MCP/Agent |
| 5 | “Tôi chọn nghỉ ốm từ 13/12 đến 15/12, lý do sức khỏe” | Hiểu đủ bốn trường, không hỏi lại lý do; kiểm tra lịch và trả thẻ nếu nghiệp vụ hợp lệ. | Host/MCP/Agent |
| 6 | “Tạo đơn nghỉ phép” | Hỏi các thông tin còn thiếu; không tự đoán loại nghỉ/ngày/lý do và không gọi proposal. | Host |
| 7 | Có thẻ đang chờ, người dùng gõ “xác nhận” trong chat | Không thực thi; hướng dẫn bấm nút trên thẻ. | Host/Web |
| 8 | Người dùng bấm xác nhận hai lần hoặc gửi execute lặp | Chỉ một LeaveRequest được tạo; request còn lại trả trạng thái phù hợp/idempotent. | HR/Leave/Web |
| 9 | Đề xuất vượt số dư hoặc trùng lịch | Tool trả lỗi nghiệp vụ; không tạo PendingAction/thẻ xác nhận. | MCP/Leave |
| 10 | Ollama không chạy hoặc timeout | Trả lỗi hệ thống có mã (llm_unavailable/llm_timeout); không biến thành câu hỏi nhập liệu. | Host/API |
| 11 | Model tiếp tục gọi tool quá Agent:MaxIterations | Loop dừng đúng cấu hình và thông báo người dùng; không chạy vô hạn. | Host |
| 12 | Câu hỏi không liên quan nghỉ phép | Không gọi tool đề xuất hay tool ghi dữ liệu. | Host |
| 13 | add_working_days gặp cuối tuần/ngày lễ HR | Kết quả bỏ thứ Bảy, Chủ nhật và ngày lễ; test bằng TimeProvider cố định. | MCP/Agent |
| 14 | Ngày do model truyền sai định dạng, quá khứ, end trước start hoặc số ngày không khớp tool lịch | Validator từ chối; không tạo PendingAction. | Host |
| 15 | Model yêu cầu tên loại nghỉ không tồn tại/đã inactive | Backend đối chiếu catalog HR authoritative và từ chối; không tin tên tự do từ model nếu không khớp. | MCP/HR |
| 16 | Có nhiều tool calls trong một assistant message | History có assistant message trước; mỗi call có đúng một role=tool kết quả với tool_call_id tương ứng. | Host |
| 17 | Arguments JSON lỗi hoặc tool ném exception | Chuyển thành tool error có cấu trúc; loop không mất đồng bộ hoặc lộ exception nội bộ. | Host/MCP |
| 18 | finish_reason=length | Dừng và trả lỗi phản hồi bị cắt; không coi nội dung một phần là câu trả lời hoàn tất. | Host |
| 19 | Tắt agent session/đổi quyền rồi gọi MCP | Agent token bị từ chối theo aud, sid và quyền hiện hành. | HR/Agent |
| 20 | Hỏi “nghỉ ốm còn dư bao nhiêu ngày?” | Chỉ trả số dư loại nghỉ ốm; hỏi tổng số dư thì mới trả tất cả loại. | Host/MCP |

**Lưu ý về test #4:** câu “nghỉ ngày mai 1 ngày vì ốm” không nói rõ loại nghỉ. Theo nguyên tắc không suy ra loại nghỉ từ lý do, test phải nêu rõ “nghỉ phép năm” như câu đã chỉnh ở bảng.


## 14. Checklist production

| Yêu cầu | Tiêu chí sau khi hoàn thành Cách A |
|---|---|
| Giới hạn số vòng | Có; dùng duy nhất Agent:MaxIterations từ cấu hình (hiện mặc định 4). |
| Lịch sử tool calls | Giữ assistant tool-call message và một tool result khớp từng tool_call_id. |
| Tool lỗi | Lỗi nghiệp vụ trả có cấu trúc để LLM diễn giải; lỗi giao thức/transport được tách riêng; không để exception thoát loop. |
| Ngày và ngày làm việc | Dùng get_today/add_working_days và lịch HR authoritative; C# chỉ kiểm tra lại, không để LLM tự tính. |
| Ghi dữ liệu | LLM chỉ được gọi tool tạo PendingAction; LeaveRequest chỉ tạo sau nút xác nhận. |
| Xác nhận | Không xác nhận qua văn bản chat; HR ràng buộc employee + sid + expiry + trạng thái. |
| Quyền | Lấy danh tính từ agent token/JWT thật; không nhận employee ID từ LLM. |
| MCP | Stateless = true, Bearer authentication, output ngắn và có cấu trúc. |
| RAG | Không triển khai trong phạm vi đồ án này. |


## 15. Thứ tự triển khai

1. **Cập nhật thiết kế và contract tool:** chỉ giữ 5 tool nghiệp vụ ở mục 4. get_today bọc TimeProvider hiện có; add_working_days tách dùng chung logic lịch/ngày làm việc hiện có; find_leave_type và propose nhận tên loại nghỉ, backend tự resolve ID. Không thêm calculate_numbers, create trực tiếp hoặc RAG.
2. **MCP tools đọc lịch:** triển khai get_today và add_working_days qua API HR/Leave hiện có; ReadOnly = true; test ngày thường, cuối tuần, ngày lễ, ngày tương đối và date range.
3. **Tool chuẩn bị đề xuất:** thay luồng C# orchestrator trước LLM bằng propose_create_leave_request; chỉ tạo PendingAction sau khi validator xác minh loại nghỉ, ngày, số ngày, số dư và trùng lịch. Tool không tạo LeaveRequest.
4. **Agent Loop:** cung cấp đủ tool cho LLM; bảo đảm message history/call_id, tool errors, finish_reason, Agent:MaxIterations; dừng ngay khi proposal trả awaiting_confirmation.
5. **Xác nhận qua UI:** bỏ xác nhận bằng nội dung chat và IsConfirmationIntent; chỉ nút trên thẻ gọi HR confirm rồi mới execute. Giữ kiểm tra employee/session/expiry và idempotency.
6. **Tài liệu và kiểm thử:** cập nhật AGENT_DESIGN.md, test #1–20, chạy Agent/HR/Leave test suites và frontend test/build.
7. **Tích hợp sạch:** chạy Docker Compose từ môi trường sạch; kiểm thử hỏi số dư → tạo proposal → bấm xác nhận → LeaveRequest xuất hiện; ghi SHA và kết quả test trong HANDOFF.md/README.md.

Không triển khai RAG trong các bước trên. Không sao chép demo Bearer E001, claims giả lập, in-memory HR service hoặc tool ghi trực tiếp.


## 16. Quyết định đã chốt

- Chọn **Cách A**: LLM quản lý hội thoại và quyết định gọi tool; C# parser/validator chỉ kiểm tra lại dữ liệu có cấu trúc.
- Bổ sung tool chỉ đọc get_today và add_working_days; ngày tương đối phải dựa trên ngày/giờ nghiệp vụ từ tool, ngày làm việc phải dựa trên lịch authoritative của HR.
- Đưa propose_create_leave_request vào MCP tool list. Tool chỉ tạo PendingAction và trả awaiting_confirmation, không tạo LeaveRequest.
- Dừng Agent Loop ngay khi nhận được proposal hợp lệ; không để model tiếp tục gọi tool sau khi thẻ đã sẵn sàng.
- Chỉ xác nhận qua nút trên thẻ; bỏ xác nhận bằng tin nhắn chat. HR vẫn xác minh đúng employee/session/action còn hạn và chưa được xác nhận.
- Dùng agent token/JWT thật với aud, sid và quyền hiện hành; danh tính không phải tham số do model truyền.
- Không áp dụng RAG; không dùng search_hr_policy hoặc vector database trong đồ án.
- Dùng Agent:MaxIterations từ cấu hình (giá trị mặc định hiện tại là 4), không lấy giá trị 10 của notebook làm mặc định.
- Idempotency key = PendingAction.Id; Succeeded chỉ khi Leave trả HTTP 201; trạng thái agent lưu trong HR_DB, không Redis hoặc DB riêng.


## 17. Chi tiết cần khóa trước khi triển khai

- **Hợp đồng add_working_days cho khoảng ngày có sẵn:** startDate, days đủ cho yêu cầu “nghỉ N ngày”, nhưng chưa đủ khi người dùng nêu cả ngày bắt đầu và ngày kết thúc. Đề xuất giữ một tool và hỗ trợ đúng một trong hai mode: (startDate, days) để tính ngày kết thúc, hoặc (startDate, endDate) để đếm ngày làm việc và ngày đi làm lại. Không để LLM tự đếm. Cần chốt schema cuối trước khi code.
- **Luồng find_leave_type → propose_create_leave_request:** tool tra cứu phải cung cấp ID loại nghỉ lấy từ HR authoritative để proposal tham chiếu; ID chỉ là dữ liệu nội bộ cho tool chain, không xuất hiện trong câu trả lời/thẻ. Backend phải xác minh lại ID.
- Nhà cung cấp và mô hình LLM cụ thể có thể thay đổi qua cấu hình; không gắn logic nghiệp vụ với riêng Ollama.
- Chính sách lưu Payload của PendingAction đã Expired (giữ để kiểm toán hay xóa sau N ngày).
- Step-up/password confirmation cho thao tác mức cao hơn nằm ngoài lát cắt tạo đơn nghỉ hiện tại.

