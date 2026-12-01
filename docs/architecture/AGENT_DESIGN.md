# Thiết kế tích hợp Agent — lát cắt 1: tạo đơn nghỉ

**Trạng thái:** backend HR, Leave, Agent host và Web đã triển khai; Agent/HR unit tests và frontend build/widget tests đã chạy đạt. Kiểm thử end-to-end trên HR Bench vẫn cần đăng nhập và xác nhận đơn thực tế.
**Phạm vi:** tính năng ngoài brief bắt buộc; đã được chấp thuận để triển khai.

---

## 1. Mục tiêu và phạm vi

Cho phép nhân viên yêu cầu bằng ngôn ngữ tự nhiên ("xin nghỉ 2 ngày từ 03/12") và hỏi số dư, với điều kiện:

- Agent **không** ghi dữ liệu trực tiếp. Mọi thao tác ghi cần người dùng xác nhận qua thẻ hoặc tin nhắn.
- Agent chỉ làm được những gì người dùng làm được trên giao diện thường (qua cùng API, cùng kiểm tra quyền).

Trong lát cắt này: đọc số dư và tạo đơn nghỉ của chính mình. Ngoài phạm vi: duyệt đơn, quản trị chính sách, đổi role/mật khẩu, RAG, xác nhận bằng mật khẩu (step-up).

## 2. Nguyên lý

1. **Quyền do API quyết định.** Agent không có bảng quyền riêng. HR và Leave kiểm tra quyền, scope và nghiệp vụ như với mọi request.
2. **Token không đi qua LLM.** LLM chỉ nhận kết quả tool, không nhận token hay `sid`.
3. **C# điều phối tạo đề xuất.** Host trích xuất loại nghỉ, ngày và lý do từ hội thoại; LLM không quyết định có gọi thao tác ghi hay không.
4. **Đề xuất tách khỏi thực thi.** Workflow phía máy chủ chỉ tạo `PendingAction`. Không có tool ghi trực tiếp.
5. **Xác nhận nằm ngoài LLM.** Endpoint xác nhận không phải tool. Host xử lý xác nhận bằng tin nhắn; HR chỉ xác nhận khi đúng một đề xuất còn hạn thuộc nhân viên và phiên hiện tại. Nếu không có hoặc có nhiều đề xuất, không thực thi.
6. **Danh tính lấy từ token,** không từ tham số do LLM truyền.
7. **Lỗi tool có cấu trúc** (`isError`), không ném ra khỏi vòng lặp.
8. **Fail closed.** Dịch vụ không phản hồi hoặc dữ liệu không rõ thì báo lỗi, không đoán.

## 3. Thành phần

| Thành phần | Vai trò |
|---|---|
| Web (React) | Nút chat nổi ở góc màn hình; khung hội thoại, thẻ đề xuất, nút xác nhận/hủy. Giữ agent token trong component memory (không localStorage, không cookie); gọi Agent API qua `/agent-api`, không gọi MCP trực tiếp. |
| Agent host | Backend .NET nhận chat từ Web; bộ điều phối C# xử lý luồng tạo nghỉ trước LLM, còn các câu hỏi khác đi qua MCP. |
| MCP server (.NET, `Stateless = true`) | Tools đọc/tra cứu/tính toán. Không lưu token. Gọi HR/Leave qua HTTP bằng token của request hiện tại. |
| LLM | Hiểu và diễn đạt các tác vụ không ghi dữ liệu; không được cấp tool tạo đề xuất. Không thấy token. |
| HR Service | Phiên agent, `PendingAction`, endpoint xác nhận, kiểm tra `aud`. |
| Leave Service | Tạo đơn (idempotency), quy tắc nghiệp vụ, số dư. |

**Không dùng** khung in-process (MCP server gọi thẳng `HrService` trong tiến trình): sẽ bỏ qua tầng API và phân quyền.

## 4. Tool

| Tool | Loại | Hành vi | Ghi dữ liệu |
|---|---|---|---|
| `get_my_balances(year?)` | đọc | `GET /leave-balances/mine`; năm được bỏ trống thì dùng năm hiện tại. Không có dòng số dư trả `status=no_data`, khác với dòng có số dư bằng 0. | Không |
| `find_leave_type(name)` | tra cứu | Đọc danh mục loại nghỉ đang hoạt động từ HR bằng `authoritative=true`; khớp tên/mã không phân biệt dấu và bí danh tiếng Việt phổ biến, chỉ trả tên hiển thị và danh sách khi kết quả mơ hồ. | Không |
| `calculate_numbers(operation, left, right)` | tính toán | Tính cộng, trừ, nhân, chia hoặc so sánh hai số bằng `decimal`; không đánh giá biểu thức tùy ý. | Không |
| Bộ điều phối C# | tạo đề xuất | Trích xuất các trường từ hội thoại, chỉ hỏi trường còn thiếu; xác minh loại nghỉ với HR, chuẩn hóa ngày, kiểm tra lịch nghỉ cuối tuần/ngày lễ từ HR, số dư và trùng lịch; tạo `PendingAction` (`LEAVE_CREATE`, `Pending`) và trả thẻ xác nhận | Chỉ `PendingAction` |

LLM không được cấp tool tạo đề xuất; không có tool `confirm` hay `create_leave_request`. Bộ điều phối gọi dịch vụ nghiệp vụ trực tiếp trong Agent host.
Người dùng có thể xác nhận bằng nút trên thẻ hoặc tin nhắn. Xác nhận bằng tin nhắn được host chuyển tới HR để HR atomically chọn và xác nhận duy nhất đề xuất đang chờ của đúng nhân viên/phiên; host chỉ thực thi sau khi HR xác nhận, và chỉ báo thành công khi Leave trả kết quả thành công. Nếu có nhiều đề xuất, người dùng phải chọn từng thẻ. Ngày bắt đầu/kết thúc chấp nhận ngày tuyệt đối dạng `yyyy-M-d`/`yyyy-MM-dd`, ngày tương đối và thứ trong tuần như `thứ 6 tuần này`; Agent host chuẩn hóa theo ngày nghiệp vụ UTC+07 trước khi kiểm tra và tạo đề xuất. Thẻ hiển thị tên loại nghỉ, ngày, số ngày làm việc và lý do. ID nội bộ, UUID, JSON kỹ thuật và tên tool không đưa vào câu trả lời cho người dùng.

## 5. Vòng lặp agent

```
if hội thoại có ý định tạo đơn:
    fields = C# trích xuất từ tin nhắn người dùng kể từ yêu cầu tạo đơn gần nhất
    if thiếu trường:
        hỏi gộp đúng các trường còn thiếu
        return
    kq = C# xác minh loại nghỉ, ngày, lịch nghỉ, số dư và trùng lịch qua HR/Leave
    if kq là lỗi nghiệp vụ:
        trả thông báo lỗi cụ thể
    if kq.status == "awaiting_confirmation":
        return thẻ đề xuất

messages = [system, conversation]
for vòng in 1..Agent:MaxIterations:            # mặc định 4
    assistant = LLM(messages, read_only_tools)
    messages.append(assistant)                  # giữ nguyên tool_calls
    if assistant không có tool_calls:
        return assistant.content                # trả lời cuối
    for mỗi tool_call:                          # mỗi tool_call đúng một kết quả
        args = parse_json(arguments)            # lỗi JSON -> trả lỗi cho model
        kq = gọi tool qua MCP
        messages.append(role=tool, tool_call_id, content=json(kq))
if vượt Agent:MaxIterations: dừng, báo người dùng thu hẹp yêu cầu
if finish_reason == "length": dừng, báo lỗi
```

Luồng tạo nghỉ chạy trước vòng lặp nên **không phụ thuộc vào quyết định gọi tool của LLM**. Nếu tạo proposal thất bại, host trả lỗi nghiệp vụ cụ thể; không chuyển lỗi qua LLM để diễn giải hoặc đoán.

Log mỗi vòng: số vòng, tool, tham số đã lọc, thời gian tool và thời gian suy luận LLM. Không log token.

## 6. Cấp token agent (bật trợ lý)

1. Người dùng đã đăng nhập. Bấm "Dùng trợ lý".
2. Web gọi `POST /agent-sessions` (HR), kèm access token hiện tại.
3. HR xác minh phiên; tạo `AgentSessions` (`Sid`, `EmployeeId`, `ExpiresAtUtc` = +`Agent:TokenMinutes`); cấp agent token: `aud=agent`, `sid`, quyền = `perm` hiện tại; ghi `AuthzAuditLog`.
4. Web giữ token trong bộ nhớ và gửi Bearer token tới Agent API (`/api/v1/agent/chat`, `/api/v1/agent-actions/{id}/execute`) và HR action endpoints. Agent host mới là thành phần kết nối MCP.

Token bị từ chối (401) khi hết hạn, khi đăng xuất, khi đổi quyền, hoặc khi tài khoản bị tắt. Đổi quyền và tắt tài khoản thu hồi các `sid` liên quan.

## 7. Luồng tạo đơn

```mermaid
sequenceDiagram
    actor U as Người dùng
    participant W as Web
    participant A as Agent host
    participant H as HR Service
    participant L as Leave Service

    U->>W: "Nghỉ phép năm từ mai đến 12/12, lý do bị ốm"
    W->>A: POST /api/v1/agent/chat (Bearer agent token, messages)
    A->>A: Trích xuất loại nghỉ, ngày và lý do bằng C#
    A->>H: GET leave-types và holidays
    A->>L: GET leave-balances/mine và leave-requests/mine
    A->>H: POST agent-actions (chỉ PendingAction)
    H-->>A: action, summary, expiresAtUtc
    A-->>W: thẻ đề xuất + tóm tắt
    W-->>U: thẻ xác nhận (summary)
    U->>W: bấm Xác nhận hoặc gửi "xác nhận, tạo đi"
    alt Xác nhận trên thẻ
        W->>H: POST agent-actions/{id}/confirm
        H-->>W: 204
        W->>A: POST /api/v1/agent-actions/{id}/execute
    else Xác nhận bằng chat
        W->>A: POST /api/v1/agent/chat
        A->>H: POST agent-actions/confirm-pending
        H->>H: Transaction Serializable: chỉ xác nhận khi có đúng một Pending của EmployeeId + sid
        H-->>A: actionId nội bộ
        A->>A: Thực thi action vừa được HR xác nhận
    end
    A->>H: GET agent-actions/{id}/confirmed
    A->>L: POST leave-requests, Idempotency-Key = pendingActionId
    alt 201 Created
        L-->>A: 201 + requestId
        A->>H: POST agent-actions/{id}/result (Succeeded, 201)
    else 409 / 422 / 503 / timeout
        L-->>A: lỗi hoặc không phản hồi
        A->>H: POST agent-actions/{id}/result (Failed, mã lỗi)
    end
    A-->>W: Kết quả thực thi
    W-->>U: Kết quả thân thiện, không có GUID/mã nội bộ
```

Quy tắc: `Succeeded` chỉ khi Leave trả **201**. Timeout ghi `Failed`, không đoán. Thử lại an toàn nhờ `Idempotency-Key`.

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

### Trạng thái triển khai hiện tại

- HR lưu AgentSession/PendingAgentAction; xác nhận/cancel là cập nhật SQL có điều kiện. Agent token được kiểm tra audience, session và quyền hiện hành.
- Xác nhận bằng chat được HR giới hạn theo employee + sid; chỉ xác nhận nguyên tử khi có duy nhất một đề xuất còn hạn.
- Leave giới hạn agent token vào các route tự phục vụ; tạo đơn kiểm tra action đã xác nhận và dùng `Idempotency-Key` để chống tạo trùng.
- Agent host xác minh token và session với HR, chuyển tiếp token chỉ trong header HTTP tới MCP/HR/Leave; token không được đưa vào messages hoặc kết quả gửi cho LLM.
- MCP chỉ cấp tool đọc số dư, tra cứu loại nghỉ và tính toán cho LLM. Bộ điều phối C# trích xuất yêu cầu nghỉ, xác minh loại nghỉ, ngày làm việc/ngày lễ, số dư và trùng lịch trước khi tạo PendingAction; Leave vẫn kiểm tra lại khi thực thi.
- Luồng tạo nghỉ chạy trước vòng LLM; khi thiếu dữ liệu, host chỉ hỏi các trường còn thiếu. Khi đủ dữ liệu, host trả thẻ hoặc lỗi nghiệp vụ trực tiếp, không dựa vào tool-call hay lời xác nhận do model tự sinh.
- Endpoint execute chỉ đọc action đã xác nhận, gửi đơn tới Leave với idempotency key và chỉ đánh dấu `Succeeded` khi Leave trả HTTP 201.
- Web đã có nút chat nổi và khung chat responsive; hỗ trợ gửi câu hỏi, hiển thị thẻ PendingAction, xác nhận/hủy qua nút hoặc tin nhắn và cập nhật trạng thái thẻ. Agent token chỉ giữ trong memory, được xóa khi session frontend hết hạn/unmount; backend revoke session khi logout. Agent tests, HR tests và widget tests/build đã chạy đạt; E2E thực tế vẫn cần đăng nhập.
- Trong Compose, Ollama dùng volume riêng; đảm bảo model `qwen2.5:7b-instruct` đã có trước khi gửi chat. SQL/Redis/Docker availability vẫn cần kiểm tra trên máy triển khai.

## 13. Kiểm thử bắt buộc

| # | Kiểm thử | Vị trí |
|---|---|---|
| 1 | Đề xuất không tạo đơn (chỉ `PendingAction`) | HR |
| 2 | Xác nhận đồng thời hai lần: chỉ một thành công | HR |
| 3 | Xác nhận sau hạn bị 410 (clock giả) | HR |
| 4 | Xác nhận của người khác bị từ chối | HR |
| 5 | Agent token ngoài allowlist bị 403 | Leave |
| 6 | Gửi lại cùng `Idempotency-Key` không tạo đơn thứ hai | Leave |
| 7 | Timeout tới Leave ghi `Failed`, không `Succeeded` | MCP |
| 8 | LLM không có tool ghi nào | MCP |
| 9 | Đủ thông tin tạo nghỉ thì C# trả thẻ xác nhận mà không gọi LLM | Host |
| 10 | Vượt `MaxIterations` thì dừng và báo người dùng | Host |
| 11 | `Payload` và `Summary` không chứa mật khẩu hoặc token | HR |
| 12 | Token hết hạn: mọi request `/mcp` bị 401 (clock giả) | MCP |
| 13 | Thẻ xác nhận không hiện khi `Expired` | Web |
| 14 | Token không được lưu vào `localStorage` | Web |
| 15 | Xác nhận bằng chat chỉ xác nhận một proposal còn hạn của đúng employee/session; nhiều proposal thì fail closed | HR/Host |
| 16 | Ngày mai đến thứ Sáu tuần này với clock 2026-12-01 tạo summary 2026-12-02 đến 2026-12-04 | Agent |
| 17 | Summary thẻ gồm loại nghỉ, ngày, số ngày làm việc và lý do | Agent/HR/Web |
| 18 | LLM không nhận tên tool trong system prompt; JSON kỹ thuật bị chặn khỏi câu trả lời | Host |
| 19 | Chọn nghỉ phép năm với lý do bị ốm vẫn giữ loại annual; ngày 02/12–12/12 tính ngày làm việc theo cuối tuần và lịch HR | Agent |

## 14. Checklist production

| Yêu cầu | Lát cắt 1 |
|---|---|
| Giới hạn số vòng | Có (`Agent:MaxIterations`) |
| Log từng vòng | Có (không log token) |
| Tool không ném exception ra vòng lặp | Có (`isError`) |
| Ghi dữ liệu cần xác nhận | Có (`PendingAction`) |
| Quyền theo người đăng nhập | Có (từ token) |
| Xác thực `/mcp` | Agent token (Bearer); OAuth để sau |
| Kết quả tool ngắn, có cấu trúc | Có |
| RAG, đa tenant | Ngoài phạm vi |

## 15. Thứ tự triển khai

1. **HR:** migration, `POST agent-sessions`, `POST agent-actions`, `POST agent-actions/{id}/confirm`; test 1–4, 11.
2. **Leave:** kiểm tra `aud`, allowlist, `ClientRequestId`; test 5–6.
3. **MCP server:** tools đọc/tra cứu/tính toán, `Stateless`, không lưu token; không cấp tool tạo đề xuất cho LLM.
4. **Host:** bộ điều phối C# tạo proposal sau khi đủ trường và xác minh dữ liệu; vòng LLM xử lý các tác vụ không ghi với tool kết quả theo `call_id` và giới hạn iteration.
5. **Web:** widget chat nổi, thẻ đề xuất, xác nhận/hủy; bổ sung Vitest cho mở/đóng, gửi tin nhắn, xác nhận và hủy. Cần chạy test/build để nghiệm thu.
6. **Tích hợp:** kịch bản end-to-end (hỏi số dư → đề xuất → xác nhận → đơn xuất hiện); lưu log test theo SHA; cập nhật `HANDOFF.md`, `README.md`.

**Điều kiện bắt đầu:** người hướng dẫn đồng ý làm tính năng ngoài brief, và các hạng mục bắt buộc đã xong.

## 16. Quyết định đã chốt

- Idempotency key = `PendingAction.Id`.
- `Succeeded` chỉ khi Leave trả 201.
- Trạng thái agent lưu trong HR_DB; không Redis, không DB riêng.
- Xác nhận qua nút hoặc tin nhắn; HR chọn đúng một proposal còn hạn theo employee/session. Xác nhận bằng mật khẩu là giai đoạn sau.
- Thời hạn và số vòng đọc từ cấu hình (mục 11).

## 17. Việc chưa chốt

- Nhà cung cấp và mô hình LLM cụ thể.
- Phiên bản SDK MCP và `Microsoft.Extensions.AI` ổn định.
- Có cần xác nhận bằng mật khẩu cho thao tác mức 2 (đặt lại mật khẩu, gán role) trong giai đoạn sau không.
- Chính sách lưu `Payload` cho đề xuất đã Expired (giữ để kiểm toán hay xóa sau N ngày).
