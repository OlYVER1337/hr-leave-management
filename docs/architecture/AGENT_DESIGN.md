# Thiết kế tích hợp Agent — lát cắt 1: tạo đơn nghỉ

**Trạng thái:** thiết kế, chưa triển khai.
**Phạm vi:** ngoài brief bắt buộc. Chỉ triển khai khi các hạng mục bắt buộc đã hoàn thành và người hướng dẫn đồng ý.

---

## 1. Mục tiêu và phạm vi

Cho phép nhân viên yêu cầu bằng ngôn ngữ tự nhiên ("xin nghỉ 2 ngày từ 03/12") và hỏi số dư, với điều kiện:

- Agent **không** ghi dữ liệu trực tiếp. Mọi thao tác ghi cần người dùng bấm xác nhận.
- Agent chỉ làm được những gì người dùng làm được trên giao diện thường (qua cùng API, cùng kiểm tra quyền).

Trong lát cắt này: đọc số dư và tạo đơn nghỉ của chính mình. Ngoài phạm vi: duyệt đơn, quản trị chính sách, đổi role/mật khẩu, RAG, xác nhận bằng mật khẩu (step-up).

## 2. Nguyên lý

1. **Quyền do API quyết định.** Agent không có bảng quyền riêng. HR và Leave kiểm tra quyền, scope và nghiệp vụ như với mọi request.
2. **Token không đi qua LLM.** LLM chỉ nhận kết quả tool, không nhận token hay `sid`.
3. **Đề xuất tách khỏi thực thi.** Tool ghi chỉ tạo `PendingAction`. Không có tool ghi trực tiếp.
4. **Xác nhận nằm ngoài LLM.** Endpoint `confirm` không phải tool. Chỉ cú bấm của người dùng trên giao diện mới kích hoạt thực thi.
5. **Danh tính lấy từ token,** không từ tham số do LLM truyền.
6. **Lỗi tool có cấu trúc** (`isError`), không ném ra khỏi vòng lặp.
7. **Fail closed.** Dịch vụ không phản hồi hoặc dữ liệu không rõ thì báo lỗi, không đoán.

## 3. Thành phần

| Thành phần | Vai trò |
|---|---|
| Web (React) | Khung chat, thẻ xác nhận. Giữ agent token trong bộ nhớ (không localStorage, không cookie). Gửi `Authorization: Bearer <agent token>` mỗi lần gọi `/mcp`. |
| Vòng lặp agent | Trong host (web hoặc backend mỏng). Gửi messages tới LLM, thực thi tool qua MCP, dừng theo mục 6. |
| MCP server (.NET, `Stateless = true`) | Hai tool đọc/đề xuất. Không lưu token. Gọi HR/Leave qua HTTP bằng token của request hiện tại. |
| LLM | Chọn tool và tham số. Không thấy token. |
| HR Service | Phiên agent, `PendingAction`, endpoint xác nhận, kiểm tra `aud`. |
| Leave Service | Tạo đơn (idempotency), quy tắc nghiệp vụ, số dư. |

**Không dùng** khung in-process (MCP server gọi thẳng `HrService` trong tiến trình): sẽ bỏ qua tầng API và phân quyền.

## 4. Tool

| Tool | Loại | Hành vi | Ghi dữ liệu |
|---|---|---|---|
| `get_my_balances(year)` | đọc | `GET /leave-balances/mine` | Không |
| `propose_create_leave_request(leaveTypeId, startDate, endDate, reason)` | đề xuất | Kiểm tra trước (số ngày làm việc, `Available`, trùng lịch) bằng API đọc; tạo `PendingAction` (`LEAVE_CREATE`, `Pending`); trả `pendingActionId`, `summary`, `status=awaiting_confirmation` | Chỉ `PendingAction` |

Không có tool `confirm` và không có tool `create_leave_request`. Ví dụ tool ghi trực tiếp trong tài liệu SDK chỉ là minh họa.

## 5. Vòng lặp agent

```
messages = [system, user]
for vòng in 1..Agent:MaxIterations:            # mặc định 8
    assistant = LLM(messages, tools)
    messages.append(assistant)                  # giữ nguyên tool_calls
    if assistant không có tool_calls:
        return assistant.content                # trả lời cuối
    for mỗi tool_call:                          # mỗi tool_call đúng một kết quả
        args = parse_json(arguments)            # lỗi JSON -> trả lỗi cho model
        kq = gọi tool qua MCP
        messages.append(role=tool, tool_call_id, content=json(kq))
        if tool là propose_* và kq.status == "awaiting_confirmation":
            return "Đã chuẩn bị, chờ bạn xác nhận" + thẻ xác nhận
if vượt Agent:MaxIterations: dừng, báo người dùng thu hẹp yêu cầu
if finish_reason == "length": dừng, báo lỗi
```

Điểm khác so với vòng lặp chuẩn: **khi `propose_*` trả `awaiting_confirmation`, vòng lặp dừng ngay**. LLM không được tự tiếp tục.

Log mỗi vòng: số vòng, tool, tham số đã lọc, thời gian, số token. Không log token.

## 6. Cấp token agent (bật trợ lý)

1. Người dùng đã đăng nhập. Bấm "Dùng trợ lý".
2. Web gọi `POST /agent-sessions` (HR), kèm access token hiện tại.
3. HR xác minh phiên; tạo `AgentSessions` (`Sid`, `EmployeeId`, `ExpiresAtUtc` = +`Agent:TokenMinutes`); cấp agent token: `aud=agent`, `sid`, quyền = `perm` hiện tại; ghi `AuthzAuditLog`.
4. Web giữ token trong bộ nhớ và gửi theo từng request tới `/mcp`.

Token bị từ chối (401) khi hết hạn, khi đăng xuất, khi đổi quyền, hoặc khi tài khoản bị tắt. Đổi quyền và tắt tài khoản thu hồi các `sid` liên quan.

## 7. Luồng tạo đơn

```mermaid
sequenceDiagram
    actor U as Người dùng
    participant W as Web
    participant LLM
    participant M as MCP server
    participant H as HR Service
    participant L as Leave Service

    U->>W: "Xin nghỉ 2 ngày từ 03/12"
    W->>M: tin nhắn (Bearer agent token)
    M->>LLM: mô tả tool
    LLM->>M: propose_create_leave_request(...)
    M->>L: GET leave-balances/mine, kiểm tra trùng lịch (chỉ đọc)
    M->>H: POST agent-actions (PendingAction: Pending, hạn Agent:PendingActionMinutes)
    H-->>M: pendingActionId, summary, status=awaiting_confirmation
    M-->>W: kết quả tool (vòng lặp dừng)
    W-->>U: thẻ xác nhận (summary)
    U->>W: bấm Xác nhận
    W->>H: POST agent-actions/{id}/confirm
    H->>H: UPDATE ... WHERE Status='Pending' AND ExpiresAt>now AND EmployeeId=@me
    alt không cập nhật được
        H-->>W: 409 (đã dùng / sai người) hoặc 410 (hết hạn)
    else Confirmed
        H-->>W: 200
        W->>M: thực thi pendingActionId
        M->>L: POST leave-requests, Idempotency-Key = pendingActionId, aud=agent
        alt 201 Created
            L-->>M: 201 + requestId
            M->>H: Succeeded, ResultCode=201
        else 409 / 422 / 503 / timeout
            L-->>M: lỗi hoặc không phản hồi
            M->>H: Failed, ResultCode=mã lỗi
        end
        M-->>W: kết quả cuối
        W-->>U: "Đã tạo đơn #…" hoặc lý do lỗi
    end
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
- `POST leave-requests` (có `Idempotency-Key`).
- `POST /agent-sessions`, `POST /agent-actions`, `POST /agent-actions/{id}/confirm`.

**Từ chối `aud=agent`** (403): mọi route ghi khác, duyệt đơn, quản trị HR, đổi chính sách, đổi role, đặt lại mật khẩu.

## 11. Cấu hình

| Khóa | Production (mặc định) | Dev / test (compose hrbench) |
|---|---|---|
| `Agent:TokenMinutes` | 15 | 60 |
| `Agent:PendingActionMinutes` | 5 | 60 |
| `Agent:MaxIterations` | 8 | 8 |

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
| MCP server | SDK `ModelContextProtocol` (.NET), `Stateless = true`, Streamable HTTP | Cần xác minh phiên bản trên NuGet |
| Client LLM | `Microsoft.Extensions.AI` | Giao diện chung cho chat và gọi tool |
| Vòng lặp agent | Viết tay trong host | Không dùng Semantic Kernel / Agent Framework |
| Nhà cung cấp LLM | Mô hình có tool-calling qua API | Cần chọn; khóa API qua biến môi trường |
| Frontend | React, TypeScript, Vite | Đã có; không thêm thư viện UI |
| Kiểm thử | xUnit, `TimeProvider` (clock giả), Vitest | LLM giả cho test vòng lặp |
| Triển khai | Docker Compose (stack `hrbench` để test) | Đã có |

Kiểm tra phiên bản trước khi cài: `dotnet package search ModelContextProtocol --take 3`, `dotnet package search Microsoft.Extensions.AI --take 3`.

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
| 9 | Vòng lặp dừng ngay sau `awaiting_confirmation` | Host |
| 10 | Vượt `MaxIterations` thì dừng và báo người dùng | Host |
| 11 | `Payload` và `Summary` không chứa mật khẩu hoặc token | HR |
| 12 | Token hết hạn: mọi request `/mcp` bị 401 (clock giả) | MCP |
| 13 | Thẻ xác nhận không hiện khi `Expired` | Web |
| 14 | Token không được lưu vào `localStorage` | Web |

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
3. **MCP server:** hai tool, `Stateless`, không lưu token; test 7–8, 12.
4. **Host (vòng lặp):** test 9–10.
5. **Web:** khung chat, thẻ xác nhận; test 13–14.
6. **Tích hợp:** kịch bản end-to-end (hỏi số dư → đề xuất → xác nhận → đơn xuất hiện); lưu log test theo SHA; cập nhật `HANDOFF.md`, `README.md`.

**Điều kiện bắt đầu:** người hướng dẫn đồng ý làm tính năng ngoài brief, và các hạng mục bắt buộc đã xong.

## 16. Quyết định đã chốt

- Idempotency key = `PendingAction.Id`.
- `Succeeded` chỉ khi Leave trả 201.
- Trạng thái agent lưu trong HR_DB; không Redis, không DB riêng.
- Xác nhận bằng một cú bấm ở lát cắt này; xác nhận bằng mật khẩu là giai đoạn sau.
- Thời hạn và số vòng đọc từ cấu hình (mục 11).

## 17. Việc chưa chốt

- Nhà cung cấp và mô hình LLM cụ thể.
- Phiên bản SDK MCP và `Microsoft.Extensions.AI` ổn định.
- Có cần xác nhận bằng mật khẩu cho thao tác mức 2 (đặt lại mật khẩu, gán role) trong giai đoạn sau không.
- Chính sách lưu `Payload` cho đề xuất đã Expired (giữ để kiểm toán hay xóa sau N ngày).
