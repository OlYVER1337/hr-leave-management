# Demo: Agent employee flow

Luồng đơn giản dùng để hiểu dữ liệu chạy qua hệ thống:

```text
Web chat
  -> AgentChatLoop
  -> list_managed_employees
  -> AgentDownstreamEmployee
  -> HR EmployeesController
  -> EmployeeService
  -> EmployeeRepository
  -> SQL Server
  -> Employee cards trong Web
```

## Chạy demo

Demo mặc định attach trực tiếp vào hai container đang chạy:

- `hr-leave-agent-service-1`
- `hr-leave-hr-service-1`

1. Chạy task `demo: start stack`.
2. Chạy cấu hình `Demo: Agent Employee Flow` trong VS Code.
   - Cấu hình compound sẽ attach vào Agent và HR container.
   - Không cần chạy process Agent/HR local riêng.
   - Không cần Hot Reload; cách này tránh lỗi `SetBreakStateNoLockAsync`.
3. Mở `http://localhost:3000/login`.
4. Đăng nhập bằng tài khoản HR hoặc Manager.
5. Mở Agent chat.
6. Gửi: `Liệt kê tối đa 10 nhân viên trong phạm vi của tôi`.

## Breakpoints

### 1. Web

File: `src/web/src/hooks/useAgentChat.ts`

Breakpoint tại `submitMessage`.

Quan sát: `content`, `conversation`, `agentToken`, `requestMessages`.

### 2. Agent chat

File: `src/agent-service/AgentService.Api/Services/Chat/AgentChatLoop.cs`

Breakpoint tại `RunAsync`, sau đó tại dòng log `Agent iteration ... requested tool`.

Quan sát: `request.Messages`, `availableTools`, `call.Name`, `normalizedArguments`, `toolCallCount`.

### 3. Agent downstream

File: `src/agent-service/AgentService.Api/Services/Tools/AgentDownstreamEmployee.cs`

Breakpoint tại `ListManagedEmployeesAsync`.

Quan sát: `employeeReadScope`, `directReportsOnly`, `limit`, `page`, `search`, `role`, `isActive`, `query`.

### 4. HR controller

File: `src/hr-service/HrService.Api/Controllers/Employee/EmployeesController.cs`

Breakpoint tại `var paged = await employeeService.GetVisiblePagedAsync`.

Quan sát: `actorId`, `authorization`, `directReportsOnly`, `page`, `pageSize`, `search`, `role`, `isActive`.

### 5. HR repository

File: `src/hr-service/HrService.Infrastructure/Persistence/Repositories/EmployeeRepository.cs`

Breakpoint tại `ListVisiblePageAsync`, riêng trước `CountAsync` và sau `ToListAsync`.

Quan sát: `directReportsOnly`, `totalCount`, `offset`, `items`.

## Kết quả mong đợi

- Scope `All`: HR nhận toàn bộ nhân viên và không gửi `directReportsOnly=true`.
- Scope `Team`: Manager chỉ nhận nhân viên trực tiếp qua `directReportsOnly=true`.
- Response có `X-Total-Count`.
- Agent trả `returnedCount`, `totalCount`, `mayHaveMore`.
- Web hiển thị danh sách nhân viên thành employee cards.
