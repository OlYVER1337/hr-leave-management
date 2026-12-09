using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using AgentService.Application;

namespace AgentService.Api.Services;

public sealed class AgentDownstreamClient(
    IHttpContextAccessor httpContextAccessor,
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<AgentDownstreamClient> logger)
{
    public string GetToday()
    {
        var today = VietnameseDateContext.Today(timeProvider);
        var weekday = VietnameseDateContext.GetWeekday(today, capitalize: true);

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            date = today,
            weekday
        }, AgentHttpRequest.JsonOptions);
    }

    public Task<string> CheckMyLeaveWindowAsync(
        string startDateText,
        int? workingDays,
        string? endDateText,
        CancellationToken cancellationToken) =>
        CheckDateWindowAsync(
            startDateText,
            workingDays,
            endDateText,
            allowPastDates: false,
            cancellationToken);

    public Task<string> CheckWorkingDayCalendarAsync(
        string startDateText,
        string endDateText,
        CancellationToken cancellationToken) =>
        CheckDateWindowAsync(
            startDateText,
            workingDays: null,
            endDateText,
            allowPastDates: true,
            cancellationToken);

    private async Task<string> CheckDateWindowAsync(
        string startDateText,
        int? workingDays,
        string? endDateText,
        bool allowPastDates,
        CancellationToken cancellationToken)
    {
        var hasEndDate = !string.IsNullOrWhiteSpace(endDateText);
        if (!TryParseIsoDate(startDateText, out var startDate))
            return Error("invalid_start_date", "Ngày bắt đầu phải có định dạng yyyy-MM-dd.");

        if (workingDays.HasValue == hasEndDate)
            return Error("invalid_date_range", "Cần cung cấp đúng một trong hai thông tin: số ngày làm việc hoặc ngày kết thúc.");

        if (workingDays is < 1 or > 366)
            return Error("invalid_working_day_count", "Số ngày làm việc phải nằm trong khoảng từ 1 đến 366.");

        DateOnly? endDate = null;
        if (hasEndDate)
        {
            if (!TryParseIsoDate(endDateText, out var parsedEndDate))
                return Error("invalid_end_date", "Ngày kết thúc phải có định dạng yyyy-MM-dd.");
            endDate = parsedEndDate;
        }

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Post,
            "/api/v1/leave-requests/check-window",
            authorization,
            new LeaveWindowCheckRequest(startDate, workingDays, endDate, allowPastDates));
        var (window, error) = await SendJsonAsync<AgentLeaveWindowCheckResponse>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return error;
        if (window is null || window.WorkingDays < 0 || window.EndDate < window.StartDate)
            return Error("invalid_response", "Leave Service không trả về kết quả kiểm tra lịch hợp lệ.");

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            window.StartDate,
            window.EndDate,
            window.WorkingDays,
            window.WorkingDaysByYear,
            window.NonWorkingDays,
            window.ReturnDate,
            window.Overlapping
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetLeaveRequestSummaryAsync(
        string? fromDateText,
        string? toDateText,
        string? statusText,
        CancellationToken cancellationToken)
    {
        DateOnly? fromDate = null;
        DateOnly? toDate = null;
        var hasFromDate = !string.IsNullOrWhiteSpace(fromDateText);
        var hasToDate = !string.IsNullOrWhiteSpace(toDateText);
        if (hasFromDate != hasToDate)
            return Error("invalid_date_range", "Cần cung cấp cả ngày bắt đầu và ngày kết thúc để thống kê theo khoảng ngày.");

        if (hasFromDate)
        {
            if (!TryParseIsoDate(fromDateText, out var parsedFrom) ||
                !TryParseIsoDate(toDateText, out var parsedTo) ||
                parsedTo < parsedFrom ||
                parsedTo.DayNumber - parsedFrom.DayNumber + 1 > 366)
                return Error("invalid_date_range", "Khoảng ngày thống kê phải hợp lệ và không vượt quá 366 ngày.");

            fromDate = parsedFrom;
            toDate = parsedTo;
        }

        var normalizedStatus = NormalizeLeaveRequestStatus(statusText);
        if (!string.IsNullOrWhiteSpace(statusText) && normalizedStatus is null)
            return Error("invalid_status", "Trạng thái phải là Pending, Approved, Rejected hoặc Cancelled.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var query = new List<string>();
        if (fromDate.HasValue)
        {
            query.Add($"from={fromDate.Value:yyyy-MM-dd}");
            query.Add($"to={toDate!.Value:yyyy-MM-dd}");
        }
        if (normalizedStatus is not null)
            query.Add($"status={Uri.EscapeDataString(normalizedStatus)}");

        var path = "/api/v1/leave-requests/summary";
        if (query.Count > 0)
            path += $"?{string.Join("&", query)}";

        using var request = AgentHttpRequest.Create(HttpMethod.Get, path, authorization);
        var (summary, error) = await SendJsonAsync<AgentLeaveRequestSummary>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return error;
        if (summary is null)
            return Error("invalid_response", "Leave Service không trả về thống kê đơn nghỉ hợp lệ.");

        var requestStatusCounts = new[]
        {
            new { status = "Pending", label = "đang chờ duyệt", count = (int?)summary.Pending },
            new { status = "Approved", label = "đã duyệt", count = summary.Approved },
            new { status = "Rejected", label = "đã từ chối", count = summary.Rejected },
            new { status = "Cancelled", label = "đã hủy", count = summary.Cancelled }
        };
        var employeeStatusCounts = new[]
        {
            new { status = "Pending", label = "đơn đang chờ duyệt", count = summary.PendingEmployeeCount },
            new { status = "Approved", label = "đơn đã duyệt", count = summary.ApprovedEmployeeCount },
            new { status = "Rejected", label = "đơn bị từ chối", count = summary.RejectedEmployeeCount },
            new { status = "Cancelled", label = "đơn đã hủy", count = summary.CancelledEmployeeCount }
        };

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            readScope = GetPermissionScope("leaves.read"),
            decisionScope = GetPermissionScope("leaves.decide"),
            fromDate,
            toDate,
            statusFilter = normalizedStatus,
            dateBasis = fromDate.HasValue ? "leave_period_overlap" : null,
            total = summary.Total,
            requestStatusCounts,
            pending = summary.Pending,
            approved = summary.Approved,
            pendingEmployeeCount = summary.PendingEmployeeCount,
            approvedEmployeeCount = summary.ApprovedEmployeeCount,
            rejectedEmployeeCount = summary.RejectedEmployeeCount,
            cancelledEmployeeCount = summary.CancelledEmployeeCount,
            totalEmployeeCount = summary.TotalEmployeeCount,
            employeeStatusCounts,
            rejected = summary.Rejected,
            cancelled = summary.Cancelled
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetEmployeeSummaryAsync(
        string? departmentName,
        string? role,
        bool? isActive,
        bool groupByDepartment,
        CancellationToken cancellationToken)
    {
        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var employeeReadScope = GetPermissionScope("employees.read");
        if (employeeReadScope is not ("Team" or "All"))
        {
            logger.LogInformation(
                "Employee summary access denied before HR request: employees.read scope={EmployeeReadScope}.",
                employeeReadScope);
            return Error(
                "employee_summary_scope_required",
                "Thống kê nhân sự yêu cầu quyền employees.read phạm vi Team hoặc All. Tài khoản hiện tại chỉ có thể xem hồ sơ cá nhân.");
        }

        var normalizedRole = string.IsNullOrWhiteSpace(role) ? null : role.Trim();
        if (normalizedRole is not null &&
            !new[] { "HR", "Manager", "Employee" }.Contains(normalizedRole, StringComparer.OrdinalIgnoreCase))
            return Error("invalid_role", "Vai trò cần lọc phải là HR, Manager hoặc Employee.");

        var normalizedDepartmentName = string.IsNullOrWhiteSpace(departmentName)
            ? null
            : departmentName.Trim();

        if (groupByDepartment || normalizedDepartmentName is not null)
        {
            var query = new List<string>();
            if (normalizedRole is not null)
                query.Add($"role={Uri.EscapeDataString(normalizedRole)}");
            if (isActive.HasValue)
                query.Add($"isActive={isActive.Value.ToString().ToLowerInvariant()}");

            var path = "/api/v1/employees/department-summary";
            if (query.Count > 0)
                path += $"?{string.Join("&", query)}";

            using var departmentSummaryRequest = AgentHttpRequest.Create(
                HttpMethod.Get, path, authorization);
            var (summary, summaryError) = await SendJsonAsync<AgentEmployeeDepartmentSummaryResponse>(
                AgentHttpClients.Hr, departmentSummaryRequest, cancellationToken);
            if (summaryError is not null)
                return summaryError;
            if (summary is null ||
                summary.Scope is not ("Team" or "All") ||
                !string.Equals(summary.Scope, employeeReadScope, StringComparison.OrdinalIgnoreCase) ||
                summary.Departments is null ||
                summary.Departments.Any(item =>
                    string.IsNullOrWhiteSpace(item.DepartmentName) || item.EmployeeCount < 0))
                return Error("invalid_response", "HR Service không trả về thống kê nhân sự theo phòng ban hợp lệ.");

            if (normalizedDepartmentName is not null)
            {
                var normalizedLookup = NormalizeDepartmentName(normalizedDepartmentName);
                var matches = summary.Departments
                    .Where(item => string.Equals(
                        NormalizeDepartmentName(item.DepartmentName),
                        normalizedLookup,
                        StringComparison.OrdinalIgnoreCase))
                    .ToArray();
                if (matches.Length == 0)
                    return Error("department_not_found", $"Không tìm thấy phòng ban '{normalizedDepartmentName}'.");
                if (matches.Length > 1)
                {
                    return JsonSerializer.Serialize(new
                    {
                        status = "error",
                        code = "ambiguous_department",
                        message = "Có nhiều phòng ban trùng tên; hãy yêu cầu người dùng chọn tên phòng ban chính xác.",
                        departments = matches.Select(item => item.DepartmentName).ToArray()
                    }, AgentHttpRequest.JsonOptions);
                }

                return JsonSerializer.Serialize(new
                {
                    status = "ok",
                    scope = employeeReadScope,
                    filtered = true,
                    count = matches[0].EmployeeCount,
                    departmentName = matches[0].DepartmentName,
                    role = normalizedRole,
                    isActive
                }, AgentHttpRequest.JsonOptions);
            }

            return JsonSerializer.Serialize(new
            {
                status = "ok",
                scope = employeeReadScope,
                groupedByDepartment = true,
                role = normalizedRole,
                isActive,
                departments = summary.Departments.Select(item => new
                {
                    departmentName = item.DepartmentName,
                    count = item.EmployeeCount
                })
            }, AgentHttpRequest.JsonOptions);
        }

        if (normalizedRole is not null || isActive.HasValue)
        {
            var query = new List<string> { "page=1", "pageSize=1" };
            if (normalizedRole is not null)
                query.Add($"role={Uri.EscapeDataString(normalizedRole)}");
            if (isActive.HasValue)
                query.Add($"isActive={isActive.Value.ToString().ToLowerInvariant()}");

            int? totalCount = null;
            using var filteredRequest = AgentHttpRequest.Create(
                HttpMethod.Get,
                $"/api/v1/employees?{string.Join("&", query)}",
                authorization);
            var (employees, employeeError) = await SendJsonAsync<JsonElement[]>(
                AgentHttpClients.Hr,
                filteredRequest,
                cancellationToken,
                response =>
                {
                    if (response.Headers.TryGetValues("X-Total-Count", out var values) &&
                        int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var parsedCount) &&
                        parsedCount >= 0)
                    {
                        totalCount = parsedCount;
                    }
                });
            if (employeeError is not null)
                return employeeError;
            if (employees is null || !totalCount.HasValue)
                return Error("invalid_response", "HR Service không trả về tổng số nhân viên đã lọc hợp lệ.");

            return JsonSerializer.Serialize(new
            {
                status = "ok",
                scope = employeeReadScope,
                filtered = true,
                count = totalCount.Value,
                departmentName = (string?)null,
                role = normalizedRole,
                isActive
            }, AgentHttpRequest.JsonOptions);
        }

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            "/api/v1/employees/overview?page=1&pageSize=1",
            authorization);
        var (overview, error) = await SendJsonAsync<AgentEmployeeOverviewResponse>(
            AgentHttpClients.Hr, request, cancellationToken);
        if (error is not null)
        {
            logger.LogWarning(
                "Employee summary request was rejected by HR or failed downstream: error={Error}.",
                AgentToolResultParser.DescribePayloadShape(error));
            return error;
        }
        if (overview?.Summary is null ||
            overview.Summary.Total < 0 ||
            overview.Summary.Active < 0 ||
            overview.Summary.Active > overview.Summary.Total ||
            overview.Summary.Managers < 0 ||
            overview.Summary.Managers > overview.Summary.Active)
            return Error("invalid_response", "HR Service không trả về thống kê nhân sự hợp lệ.");

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            scope = employeeReadScope,
            total = overview.Summary.Total,
            active = overview.Summary.Active,
            inactive = overview.Summary.Total - overview.Summary.Active,
            activeManagers = overview.Summary.Managers
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> SearchEmployeeInformationAsync(
        string employeeQuery,
        CancellationToken cancellationToken)
    {
        var query = employeeQuery?.Trim();
        if (string.IsNullOrWhiteSpace(query) || query.Length < 2 || query.Length > 100)
            return Error("invalid_employee_query", "Hãy nhập ít nhất 2 ký tự tên hoặc mã nhân viên.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var employeeReadScope = GetPermissionScope("employees.read");
        if (employeeReadScope is not ("Team" or "All"))
            return Error("forbidden", "Chỉ tài khoản có phạm vi employees.read Team hoặc All mới được tra cứu thông tin nhân viên.");

        AgentEmployeeInformation[] matches = [];
        foreach (var searchTerm in new[] { query, RemoveSearchDiacritics(query) }.Distinct(StringComparer.Ordinal))
        {
            using var employeeRequest = AgentHttpRequest.Create(
                HttpMethod.Get,
                $"/api/v1/employees?page=1&pageSize=100&search={Uri.EscapeDataString(searchTerm)}&sortBy=fullName&sortDirection=asc",
                authorization);
            var (employeeMatches, employeeError) = await SendJsonAsync<AgentEmployeeInformation[]>(
                AgentHttpClients.Hr, employeeRequest, cancellationToken);
            if (employeeError is not null)
                return ReadErrorMessage(employeeError, "Không thể tra cứu nhân viên trong phạm vi quyền hiện tại.");

            matches = employeeMatches ?? [];
            if (matches.Length > 0)
                break;
        }

        if (matches.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "not_found",
                message = $"Không tìm thấy nhân viên phù hợp với '{query}' trong phạm vi được phép."
            }, AgentHttpRequest.JsonOptions);
        }

        var normalizedQuery = RemoveSearchDiacritics(query);
        var exactMatches = matches.Where(item =>
            string.Equals(RemoveSearchDiacritics(item.FullName), normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Code, query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var employee = exactMatches.Length == 1
            ? exactMatches[0]
            : exactMatches.Length == 0 && matches.Length == 1 ? matches[0] : null;

        if (employee is null)
        {
            return JsonSerializer.Serialize(new
            {
                status = "ambiguous",
                message = "Có nhiều nhân viên phù hợp. Hãy yêu cầu người dùng chọn đúng nhân viên bằng mã nhân viên.",
                candidates = matches.Take(10).Select(item => new { item.FullName, item.Code })
            }, AgentHttpRequest.JsonOptions);
        }

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            employee = new
            {
                employee.Code,
                employee.FullName,
                employee.Email,
                employee.Role,
                employee.HireDate,
                employee.IsActive,
                employee.DepartmentName,
                employee.ManagerName
            }
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> SearchEmployeeLeaveRequestsAsync(
        string employeeQuery,
        string? status,
        string? leaveTypeCode,
        string? fromDateText,
        string? toDateText,
        int limit,
        CancellationToken cancellationToken,
        bool recent = false)
    {
        var query = employeeQuery?.Trim();
        if (string.IsNullOrWhiteSpace(query) || query.Length < 2 || query.Length > 100)
            return Error("invalid_employee_query", "Hãy nhập ít nhất 2 ký tự tên hoặc mã nhân viên.");
        if (limit is < 1 or > 20)
            return Error("invalid_limit", "Số lượng đơn cần lấy phải nằm trong khoảng 1–20.");

        var statusFilter = NormalizeLeaveRequestStatus(status);
        if (!string.IsNullOrWhiteSpace(status) && statusFilter is null)
            return Error("invalid_status", "Trạng thái phải là Pending, Approved, Rejected hoặc Cancelled.");

        DateOnly? fromDate = null;
        DateOnly? toDate = null;
        if (!string.IsNullOrWhiteSpace(fromDateText))
        {
            if (!TryParseIsoDate(fromDateText, out var parsedFrom))
                return Error("invalid_date_range", "Ngày bắt đầu lọc phải có định dạng yyyy-MM-dd.");
            fromDate = parsedFrom;
        }
        if (!string.IsNullOrWhiteSpace(toDateText))
        {
            if (!TryParseIsoDate(toDateText, out var parsedTo))
                return Error("invalid_date_range", "Ngày kết thúc lọc phải có định dạng yyyy-MM-dd.");
            toDate = parsedTo;
        }
        if (fromDate.HasValue && toDate.HasValue &&
            (toDate.Value < fromDate.Value || toDate.Value.DayNumber - fromDate.Value.DayNumber + 1 > 366))
            return Error("invalid_date_range", "Khoảng ngày lọc phải hợp lệ và không vượt quá 366 ngày.");

        var normalizedLeaveTypeCode = string.IsNullOrWhiteSpace(leaveTypeCode)
            ? null
            : leaveTypeCode.Trim().ToUpperInvariant();
        if (normalizedLeaveTypeCode is not null && normalizedLeaveTypeCode.Length > 30)
            return Error("invalid_leave_type", "Mã loại nghỉ không hợp lệ.");

        if (fromDate.HasValue != toDate.HasValue)
        {
            return JsonSerializer.Serialize(new
            {
                status = "needs_filter",
                message = "Để lọc theo thời gian, vui lòng cung cấp cả ngày bắt đầu và ngày kết thúc."
            }, AgentHttpRequest.JsonOptions);
        }

        if (statusFilter is null && normalizedLeaveTypeCode is null && !fromDate.HasValue && !recent)
        {
            return JsonSerializer.Serialize(new
            {
                status = "needs_filter",
                message = "Vui lòng chọn trạng thái, loại nghỉ hoặc khoảng ngày. Ngoại lệ: có thể lấy tối đa 10 đơn mới nhất khi người dùng yêu cầu rõ đơn gần đây/mới nhất."
            }, AgentHttpRequest.JsonOptions);
        }

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        AgentEmployeeSearchResult[] matches = [];
        foreach (var searchTerm in new[] { query, RemoveSearchDiacritics(query) }.Distinct(StringComparer.Ordinal))
        {
            using var employeeRequest = AgentHttpRequest.Create(
                HttpMethod.Get,
                $"/api/v1/employees?page=1&pageSize=100&search={Uri.EscapeDataString(searchTerm)}&sortBy=fullName&sortDirection=asc",
                authorization);
            var (employeeMatches, employeeError) = await SendJsonAsync<AgentEmployeeSearchResult[]>(
                AgentHttpClients.Hr, employeeRequest, cancellationToken);
            if (employeeError is not null)
                return ReadErrorMessage(employeeError, "Không thể tìm nhân viên trong phạm vi quyền hiện tại.");

            matches = employeeMatches ?? [];
            if (matches.Length > 0)
                break;
        }

        if (matches.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "not_found",
                message = $"Không tìm thấy nhân viên phù hợp với '{query}'."
            }, AgentHttpRequest.JsonOptions);
        }

        var normalizedQuery = RemoveSearchDiacritics(query);
        var exactMatches = matches.Where(item =>
            string.Equals(RemoveSearchDiacritics(item.FullName), normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Code, query, StringComparison.OrdinalIgnoreCase)).ToArray();
        var employee = exactMatches.Length == 1
            ? exactMatches[0]
            : exactMatches.Length == 0 && matches.Length == 1 ? matches[0] : null;

        if (employee is null)
        {
            return JsonSerializer.Serialize(new
            {
                status = "ambiguous",
                message = "Có nhiều nhân viên phù hợp. Hãy hỏi người dùng chọn đúng nhân viên bằng tên đầy đủ hoặc mã nhân viên.",
                candidates = matches.Take(10).Select(item => new { item.FullName, item.Code })
            }, AgentHttpRequest.JsonOptions);
        }

        AgentLeaveType[]? leaveTypes = null;
        int? leaveTypeId = null;
        if (normalizedLeaveTypeCode is not null)
        {
            var (resolvedTypes, typesError) = await GetActiveLeaveTypesAsync(authorization, cancellationToken);
            if (typesError is not null)
                return ReadErrorMessage(typesError, "Không thể tra cứu danh mục loại nghỉ.");
            leaveTypes = resolvedTypes ?? [];
            var matchesByCode = FindLeaveTypesByCode(leaveTypes, normalizedLeaveTypeCode);
            if (matchesByCode.Length != 1)
                return Error("leave_type_not_found", "Không tìm thấy loại nghỉ đang hoạt động với mã đã chọn.");
            leaveTypeId = matchesByCode[0].Id;
        }

        var leavePath = $"/api/v1/leave-requests?page=1&pageSize={limit}&employeeId={employee.Id:D}";
        if (statusFilter is not null)
            leavePath += $"&status={Uri.EscapeDataString(statusFilter)}";
        if (leaveTypeId.HasValue)
            leavePath += $"&leaveTypeId={leaveTypeId.Value}";
        if (fromDate.HasValue)
            leavePath += $"&from={fromDate.Value:yyyy-MM-dd}";
        if (toDate.HasValue)
            leavePath += $"&to={toDate.Value:yyyy-MM-dd}";

        int? totalCount = null;
        using var leaveRequest = AgentHttpRequest.Create(HttpMethod.Get, leavePath, authorization);
        var (leaveRequests, leaveError) = await SendJsonAsync<AgentLeaveRequest[]>(
            AgentHttpClients.Leave,
            leaveRequest,
            cancellationToken,
            response =>
            {
                if (response.Headers.TryGetValues("X-Total-Count", out var values) &&
                    int.TryParse(values.FirstOrDefault(), NumberStyles.None, CultureInfo.InvariantCulture, out var count))
                    totalCount = count;
            });
        if (leaveError is not null)
            return ReadErrorMessage(leaveError, "Không thể tra cứu đơn nghỉ của nhân viên trong phạm vi quyền được cấp.");

        var requests = leaveRequests ?? [];
        var mayHaveMore = totalCount.HasValue
            ? totalCount.Value > requests.Length
            : requests.Length == limit;
        var filters = new
        {
            status = statusFilter,
            leaveType = normalizedLeaveTypeCode,
            from = fromDate,
            to = toDate,
            recent
        };
        var employeeProfile = new
        {
            employee.FullName,
            employee.Code,
            employee.Email,
            employee.Role,
            employee.HireDate,
            employee.IsActive,
            employee.DepartmentName,
            employee.ManagerName
        };

        if (requests.Length == 0)
        {
            var emptyResult = new Dictionary<string, object?>
            {
                ["status"] = "ok",
                ["filters"] = filters,
                ["returnedCount"] = 0,
                ["totalCount"] = totalCount ?? 0,
                ["limit"] = limit,
                ["mayHaveMore"] = false,
                ["requests"] = Array.Empty<object>(),
                ["message"] = "Không tìm thấy đơn nghỉ phù hợp với bộ lọc đã chọn."
            };
            if (recent)
                emptyResult["employee"] = employeeProfile;

            return JsonSerializer.Serialize(emptyResult, AgentHttpRequest.JsonOptions);
        }

        var (resolvedLeaveTypeNames, typeNamesError) = await GetLeaveTypeNamesAsync(
            requests.Select(item => item.LeaveTypeId),
            authorization,
            cancellationToken,
            leaveTypes,
            "Không thể xác định loại nghỉ của một đơn.");
        if (typeNamesError is not null)
            return ReadErrorMessage(typeNamesError, "Không thể xác định loại nghỉ của các đơn.");

        var leaveTypeNames = resolvedLeaveTypeNames;

        var formattedRequests = new List<object>(requests.Length);
        foreach (var item in requests)
        {
            var requestStatus = ParseLeaveRequestStatus(item.Status);
            if (requestStatus is null || !leaveTypeNames.TryGetValue(item.LeaveTypeId, out var leaveTypeName))
                return Error("invalid_response", "Leave Service trả về thông tin đơn nghỉ không hợp lệ.");
            formattedRequests.Add(new
            {
                id = item.Id,
                leaveType = leaveTypeName,
                item.StartDate,
                item.EndDate,
                workingDays = item.TotalDays,
                reason = item.Reason.Length > 160
                    ? string.Concat(item.Reason.AsSpan(0, 157), "...")
                    : item.Reason,
                item.CreatedAtUtc,
                status = requestStatus
            });
        }

        var result = new Dictionary<string, object?>
        {
            ["status"] = "ok",
            ["filters"] = filters,
            ["returnedCount"] = formattedRequests.Count,
            ["totalCount"] = totalCount ?? formattedRequests.Count,
            ["limit"] = limit,
            ["mayHaveMore"] = mayHaveMore,
            ["requests"] = formattedRequests
        };
        if (recent)
            result["employee"] = employeeProfile;

        return JsonSerializer.Serialize(result, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetMyLeaveRequestsAsync(
        string? status,
        int limit,
        CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 20)
            return Error("invalid_limit", "Số lượng đơn cần tra cứu phải nằm trong khoảng 1–20.");

        var statusFilter = NormalizeLeaveRequestStatus(status);
        if (!string.IsNullOrWhiteSpace(status) && statusFilter is null)
            return Error("invalid_status", "Trạng thái phải là Pending, Approved, Rejected hoặc Cancelled.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var path = $"/api/v1/leave-requests/mine?page=1&pageSize={limit}" +
                   (statusFilter is null ? string.Empty : $"&status={Uri.EscapeDataString(statusFilter)}");
        using var request = AgentHttpRequest.Create(HttpMethod.Get, path, authorization);
        var (leaveRequests, error) = await SendJsonAsync<AgentLeaveRequest[]>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return ReadErrorMessage(error, "Không thể tra cứu đơn nghỉ của bạn lúc này. Vui lòng thử lại.");

        var requests = leaveRequests ?? [];
        if (requests.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                returnedCount = 0,
                limit,
                message = statusFilter is null
                    ? "Bạn chưa có đơn nghỉ phép nào."
                    : $"Bạn chưa có đơn nghỉ phép ở trạng thái {statusFilter}."
            }, AgentHttpRequest.JsonOptions);
        }

        var (leaveTypeNames, leaveTypesError) = await GetLeaveTypeNamesAsync(
            requests.Select(item => item.LeaveTypeId),
            authorization,
            cancellationToken,
            missingTypeMessage: "Không thể xác định loại nghỉ của một đơn.");
        if (leaveTypesError is not null)
            return ReadErrorMessage(leaveTypesError, "Không thể xác định loại nghỉ của các đơn.");

        var formattedRequests = new List<object>(requests.Length);
        foreach (var item in requests)
        {
            var requestStatus = ParseLeaveRequestStatus(item.Status);
            if (requestStatus is null ||
                !leaveTypeNames.TryGetValue(item.LeaveTypeId, out var leaveTypeName))
                return Error("invalid_response", "Leave Service trả về thông tin đơn nghỉ không hợp lệ.");

            formattedRequests.Add(new
            {
                id = item.Id,
                leaveType = leaveTypeName,
                item.StartDate,
                item.EndDate,
                workingDays = item.TotalDays,
                item.Reason,
                item.CreatedAtUtc,
                status = requestStatus
            });
        }

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            returnedCount = formattedRequests.Count,
            limit,
            requests = formattedRequests
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetHrHolidaysAsync(
        string fromDateText,
        string toDateText,
        CancellationToken cancellationToken)
    {
        if (!TryParseIsoDate(fromDateText, out var fromDate) ||
            !TryParseIsoDate(toDateText, out var toDate) ||
            toDate < fromDate ||
            toDate.DayNumber - fromDate.DayNumber + 1 > 366)
            return Error("invalid_date_range", "Khoảng tra cứu ngày lễ phải hợp lệ và không vượt quá 366 ngày.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/holidays?from={fromDate:yyyy-MM-dd}&to={toDate:yyyy-MM-dd}&authoritative=true",
            authorization);
        var (holidays, error) = await SendJsonAsync<AgentHoliday[]>(
            AgentHttpClients.Hr, request, cancellationToken);
        if (error is not null)
            return error;

        var items = (holidays ?? [])
            .OrderBy(item => item.HolidayDate)
            .Select(item => new { date = item.HolidayDate, item.Name })
            .ToArray();
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            from = fromDate,
            to = toDate,
            returnedCount = items.Length,
            holidays = items,
            message = items.Length == 0 ? "Không có ngày lễ HR nào trong khoảng thời gian này." : null
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetLeavePoliciesAsync(
        int? year,
        CancellationToken cancellationToken)
    {
        var requestedYear = year ?? VietnameseDateContext.Today(timeProvider).Year;
        if (requestedYear is < 2000 or > 2100)
            return Error("invalid_year", "Năm cần tra cứu phải nằm trong khoảng 2000–2100.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-policies?year={requestedYear}&authoritative=true",
            authorization);
        var (policies, error) = await SendJsonAsync<AgentLeavePolicy[]>(
            AgentHttpClients.Hr, request, cancellationToken);
        if (error is not null)
            return error;

        var items = (policies ?? [])
            .Where(item => item.Year == requestedYear)
            .OrderBy(item => item.LeaveTypeCode, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.EffectiveFrom)
            .Select(item => new
            {
                leaveType = item.LeaveTypeName,
                item.Year,
                item.DaysPerYear,
                item.EffectiveFrom,
                item.Reason
            })
            .ToArray();
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            year = requestedYear,
            returnedCount = items.Length,
            policies = items,
            message = items.Length == 0 ? $"Năm {requestedYear} chưa có phiên bản chính sách nghỉ." : null
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetMyLeaveCalendarAsync(
        string fromDateText,
        string toDateText,
        CancellationToken cancellationToken)
    {
        if (!TryParseIsoDate(fromDateText, out var fromDate) ||
            !TryParseIsoDate(toDateText, out var toDate) ||
            toDate < fromDate ||
            toDate.DayNumber - fromDate.DayNumber + 1 > 62)
            return Error("invalid_date_range", "Khoảng ngày phải hợp lệ và không vượt quá 62 ngày.");

        var employeeIdText = httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContextAccessor.HttpContext?.User.FindFirstValue("sub");
        if (!Guid.TryParse(employeeIdText, out var employeeId) || employeeId == Guid.Empty)
            return Error("unauthorized", "Không xác định được người dùng hiện tại.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-requests/calendar?from={fromDate:yyyy-MM-dd}&to={toDate:yyyy-MM-dd}",
            authorization);
        var (calendar, error) = await SendJsonAsync<AgentLeaveCalendarItem[]>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return error;

        var ownRequests = (calendar ?? [])
            .Where(item => item.EmployeeId == employeeId)
            .OrderBy(item => item.StartDate)
            .ThenBy(item => item.EndDate)
            .ToArray();
        if (ownRequests.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                from = fromDate,
                to = toDate,
                returnedCount = 0,
                message = "Bạn không có đơn nghỉ nào trong khoảng thời gian này."
            }, AgentHttpRequest.JsonOptions);
        }

        var (leaveTypeNames, leaveTypesError) = await GetLeaveTypeNamesAsync(
            ownRequests.Select(item => item.LeaveTypeId),
            authorization,
            cancellationToken,
            missingTypeMessage: "Không thể xác định loại nghỉ trong lịch của bạn.");
        if (leaveTypesError is not null)
            return leaveTypesError;

        var requests = ownRequests.Select(item =>
        {
            var status = ParseLeaveRequestStatus(item.Status);
            if (status is null || !leaveTypeNames.TryGetValue(item.LeaveTypeId, out var leaveType))
                return null;
            return new
            {
                leaveType,
                item.StartDate,
                item.EndDate,
                workingDays = item.TotalDays,
                item.Reason,
                status
            };
        }).ToArray();
        if (requests.Any(item => item is null))
            return Error("invalid_response", "Leave Service trả về lịch nghỉ không hợp lệ.");

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            from = fromDate,
            to = toDate,
            returnedCount = requests.Length,
            requests
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetPendingLeaveApprovalsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        if (limit is < 1 or > 20)
            return Error("invalid_limit", "Số lượng đơn cần tra cứu phải nằm trong khoảng 1–20.");
        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-requests/pending-approval?page=1&pageSize={limit}",
            authorization);
        var (pendingRequests, error) = await SendJsonAsync<AgentPendingLeaveRequest[]>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return error;

        var items = pendingRequests ?? [];
        if (items.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                returnedCount = 0,
                message = "Hiện không có đơn nghỉ nào đang chờ bạn duyệt trong phạm vi quyền."
            }, AgentHttpRequest.JsonOptions);
        }

        var (leaveTypeNames, leaveTypesError) = await GetLeaveTypeNamesAsync(
            items.Select(item => item.LeaveTypeId),
            authorization,
            cancellationToken,
            missingTypeMessage: "Không thể xác định loại nghỉ trong danh sách đơn chờ duyệt.");
        if (leaveTypesError is not null)
            return leaveTypesError;

        var employeeNames = await GetEmployeeNamesAsync(
            items.Select(item => item.EmployeeId), authorization, cancellationToken);

        var requests = new List<object>(items.Length);
        foreach (var item in items)
        {
            var status = ParseLeaveRequestStatus(item.Status);
            if (status is null || !leaveTypeNames.TryGetValue(item.LeaveTypeId, out var leaveTypeName))
                return Error("invalid_response", "Leave Service trả về danh sách đơn chờ duyệt không hợp lệ.");

            requests.Add(new
            {
                id = item.Id,
                employeeName = employeeNames.GetValueOrDefault(item.EmployeeId),
                leaveType = leaveTypeName,
                item.StartDate,
                item.EndDate,
                workingDays = item.TotalDays,
                item.Reason,
                item.CreatedAtUtc,
                status
            });
        }

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            returnedCount = requests.Count,
            limit,
            requests
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> ProposeApproveLatestLeaveRequestAsync(
        CancellationToken cancellationToken)
    {
        var pendingJson = await GetPendingLeaveApprovalsAsync(20, cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(pendingJson);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var statusElement) ||
                statusElement.ValueKind != JsonValueKind.String)
                return Error("invalid_response", "Không thể đọc danh sách đơn chờ duyệt.");

            if (!string.Equals(statusElement.GetString(), "ok", StringComparison.Ordinal))
                return pendingJson;

            if (!root.TryGetProperty("requests", out var requests) ||
                requests.ValueKind != JsonValueKind.Array ||
                requests.GetArrayLength() == 0)
                return Error("no_pending_leave_requests", "Hiện không có đơn nghỉ nào đang chờ bạn duyệt trong phạm vi quyền.");

            var latestId = Guid.Empty;
            var latestCreatedAtUtc = DateTimeOffset.MinValue;
            foreach (var item in requests.EnumerateArray())
            {
                if (!item.TryGetProperty("id", out var idElement) ||
                    idElement.ValueKind != JsonValueKind.String ||
                    !Guid.TryParse(idElement.GetString(), out var candidateId) ||
                    candidateId == Guid.Empty ||
                    !item.TryGetProperty("createdAtUtc", out var createdAtElement) ||
                    !createdAtElement.TryGetDateTimeOffset(out var candidateCreatedAtUtc))
                    continue;

                if (candidateCreatedAtUtc > latestCreatedAtUtc)
                {
                    latestId = candidateId;
                    latestCreatedAtUtc = candidateCreatedAtUtc;
                }
            }

            if (latestId == Guid.Empty)
                return Error("invalid_response", "Danh sách đơn chờ duyệt không có mã hoặc thời điểm tạo hợp lệ.");

            return await ProposeLeaveDecisionAsync(
                latestId.ToString("D"),
                "approve",
                null,
                cancellationToken);
        }
        catch (JsonException)
        {
            return Error("invalid_response", "Không thể đọc danh sách đơn chờ duyệt.");
        }
    }

    public async Task<string> ProposeLeaveDecisionAsync(
        string leaveRequestIdText,
        string decisionText,
        string? note,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(leaveRequestIdText, out var leaveRequestId) ||
            leaveRequestId == Guid.Empty)
            return Error("invalid_leave_request_id", "Không xác định được đơn nghỉ cần xử lý.");

        var decision = decisionText?.Trim().ToLowerInvariant();
        if (decision is not ("approve" or "reject"))
            return Error("invalid_decision", "Quyết định phải là approve hoặc reject.");
        if (note?.Trim().Length > 1000)
            return Error("invalid_note", "Ghi chú không được vượt quá 1000 ký tự.");

        var employeeIdText = httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? httpContextAccessor.HttpContext?.User.FindFirstValue("sub");
        if (!Guid.TryParse(employeeIdText, out var actorId) || actorId == Guid.Empty)
            return Error("unauthorized", "Không xác định được người dùng hiện tại.");
        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var detailsRequest = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-requests/{leaveRequestId:D}",
            authorization);
        var (leaveRequest, detailsError) = await SendJsonAsync<AgentLeaveRequestDetails>(
            AgentHttpClients.Leave, detailsRequest, cancellationToken);
        if (detailsError is not null)
            return detailsError;
        if (leaveRequest is null || leaveRequest.Id != leaveRequestId ||
            leaveRequest.EmployeeId == Guid.Empty ||
            ParseLeaveRequestStatus(leaveRequest.Status) is not { } status)
            return Error("invalid_response", "Không thể xác minh đơn nghỉ cần xử lý.");
        if (leaveRequest.EmployeeId == actorId)
            return Error("self_decision_not_allowed", "Bạn không thể tự duyệt hoặc từ chối đơn nghỉ của mình.");
        if (!string.Equals(status, "Pending", StringComparison.Ordinal))
            return Error("leave_request_not_pending", "Đơn nghỉ không còn ở trạng thái chờ duyệt.");

        var (leaveType, leaveTypeError) = await GetLeaveTypeByIdAsync(
            leaveRequest.LeaveTypeId, authorization, cancellationToken);
        if (leaveTypeError is not null)
            return leaveTypeError;
        if (leaveType is null || leaveType.Id != leaveRequest.LeaveTypeId ||
            string.IsNullOrWhiteSpace(leaveType.Name))
            return Error("invalid_response", "Không thể xác định loại nghỉ của đơn.");

        var employeeNames = await GetEmployeeNamesAsync(
            [leaveRequest.EmployeeId], authorization, cancellationToken);
        var employeeName = employeeNames.GetValueOrDefault(leaveRequest.EmployeeId);
        var actionText = decision == "approve" ? "Duyệt" : "Từ chối";
        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "{0} đơn {1}{2} từ {3:dd/MM/yyyy} đến {4:dd/MM/yyyy} ({5:0.##} ngày làm việc). Lý do: {6}",
            actionText,
            leaveType.Name,
            string.IsNullOrWhiteSpace(employeeName) ? string.Empty : $" của {employeeName}",
            leaveRequest.StartDate,
            leaveRequest.EndDate,
            leaveRequest.TotalDays,
            leaveRequest.Reason);

        using var actionRequest = AgentHttpRequest.Create(
            HttpMethod.Post,
            "/api/v1/agent-actions/decision-leave",
            authorization,
            new CreatePendingLeaveDecisionActionRequest(
                leaveRequestId,
                decision,
                summary,
                string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
        var (action, actionError) = await SendJsonAsync<PendingAgentActionResponse>(
            AgentHttpClients.Hr, actionRequest, cancellationToken);
        if (actionError is not null)
            return actionError;
        if (action is null || action.Id == Guid.Empty ||
            !string.Equals(action.ActionType, "LEAVE_DECISION", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(action.Summary))
            return Error("invalid_response", "HR không trả về đề xuất xử lý đơn hợp lệ.");

        return JsonSerializer.Serialize(new
        {
            status = "awaiting_confirmation",
            actionType = action.ActionType,
            id = action.Id,
            summary = action.Summary,
            expiresAtUtc = action.ExpiresAtUtc,
            actionStatus = action.Status,
            decision
        }, AgentHttpRequest.JsonOptions);
    }

    private async Task<Dictionary<Guid, string>> GetEmployeeNamesAsync(
        IEnumerable<Guid> employeeIds,
        string authorization,
        CancellationToken cancellationToken)
    {
        var ids = employeeIds.Where(id => id != Guid.Empty).Distinct().Take(100).ToArray();
        if (ids.Length == 0)
            return [];

        using var request = AgentHttpRequest.Create(
            HttpMethod.Post,
            "/api/v1/lookup/employees/batch",
            authorization,
            ids);
        var (employees, _) = await SendJsonAsync<AgentEmployeeLookup[]>(
            AgentHttpClients.Hr, request, cancellationToken);
        return (employees ?? [])
            .Where(employee => employee.Id != Guid.Empty && !string.IsNullOrWhiteSpace(employee.FullName))
            .GroupBy(employee => employee.Id)
            .ToDictionary(group => group.Key, group => group.First().FullName);
    }

    public async Task<string> GetLeaveRequestDetailsAsync(
        string leaveRequestIdText,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(leaveRequestIdText, out var leaveRequestId) ||
            leaveRequestId == Guid.Empty)
            return Error("invalid_leave_request_id", "Không xác định được đơn nghỉ cần tra cứu.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-requests/{leaveRequestId:D}",
            authorization);
        var (leaveRequest, error) = await SendJsonAsync<AgentLeaveRequestDetails>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return error;
        if (leaveRequest is null || leaveRequest.Id != leaveRequestId ||
            ParseLeaveRequestStatus(leaveRequest.Status) is not { } status)
            return Error("invalid_response", "Leave Service trả về thông tin đơn nghỉ không hợp lệ.");

        var (leaveType, leaveTypeError) = await GetLeaveTypeByIdAsync(
            leaveRequest.LeaveTypeId, authorization, cancellationToken);
        if (leaveTypeError is not null)
            return leaveTypeError;
        if (leaveType is null || leaveType.Id != leaveRequest.LeaveTypeId ||
            string.IsNullOrWhiteSpace(leaveType.Name))
            return Error("invalid_response", "Không thể xác định loại nghỉ của đơn.");

        static DateTimeOffset ToVietnameseTime(DateTime value) =>
            new DateTimeOffset(DateTime.SpecifyKind(value, DateTimeKind.Utc))
                .ToOffset(TimeSpan.FromHours(7));

        var history = (leaveRequest.History ?? [])
            .OrderBy(item => item.CreatedAtUtc)
            .ThenBy(item => item.Id)
            .Select(item => new
            {
                item.Action,
                item.FromStatus,
                item.ToStatus,
                item.Note,
                occurredAt = ToVietnameseTime(item.CreatedAtUtc)
            })
            .ToArray();

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            request = new
            {
                leaveType = leaveType.Name,
                leaveRequest.StartDate,
                leaveRequest.EndDate,
                workingDays = leaveRequest.TotalDays,
                leaveRequest.Reason,
                status,
                createdAt = ToVietnameseTime(leaveRequest.CreatedAtUtc),
                history
            }
        }, AgentHttpRequest.JsonOptions);
    }

    private static string? NormalizeLeaveRequestStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return null;

        var normalized = RemoveSearchDiacritics(status).Trim().ToLowerInvariant();
        return normalized switch
        {
            "pending" or "dang cho duyet" or "cho duyet" => "Pending",
            "approved" or "da duyet" => "Approved",
            "rejected" or "da tu choi" or "tu choi" => "Rejected",
            "cancelled" or "canceled" or "da huy" or "huy" => "Cancelled",
            _ => LeaveRequestStatusNames.FirstOrDefault(item =>
                string.Equals(item, status.Trim(), StringComparison.OrdinalIgnoreCase))
        };
    }

    private static string? ParseLeaveRequestStatus(JsonElement status)
    {
        if (status.ValueKind == JsonValueKind.String)
            return NormalizeLeaveRequestStatus(status.GetString());

        if (status.ValueKind == JsonValueKind.Number &&
            status.TryGetInt32(out var value) &&
            value >= 0 && value < LeaveRequestStatusNames.Length)
            return LeaveRequestStatusNames[value];

        return null;
    }

    private static readonly string[] LeaveRequestStatusNames =
        ["Pending", "Approved", "Rejected", "Cancelled"];

    public async Task<string> ProposeCancelLeaveRequestAsync(
        string leaveRequestIdText,
        string? note,
        CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(leaveRequestIdText, out var leaveRequestId) ||
            leaveRequestId == Guid.Empty)
            return Error("invalid_leave_request_id", "Không xác định được đơn nghỉ cần hủy.");

        if (note?.Trim().Length > 1000)
            return Error("invalid_note", "Lý do hủy không được vượt quá 1000 ký tự.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        using var detailsRequest = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-requests/{leaveRequestId:D}",
            authorization);
        var (leaveRequest, detailsError) = await SendJsonAsync<AgentLeaveRequest>(
            AgentHttpClients.Leave, detailsRequest, cancellationToken);
        if (detailsError is not null)
            return detailsError;
        if (leaveRequest is null || leaveRequest.Id != leaveRequestId ||
            ParseLeaveRequestStatus(leaveRequest.Status) is not { } status)
            return Error("invalid_response", "Leave Service trả về thông tin đơn nghỉ không hợp lệ.");
        if (!string.Equals(status, "Pending", StringComparison.Ordinal))
            return Error(
                "leave_request_not_pending",
                "Chỉ có thể hủy đơn nghỉ đang chờ duyệt. Trạng thái đơn hiện tại đã thay đổi.");

        var (leaveType, leaveTypeError) = await GetLeaveTypeByIdAsync(
            leaveRequest.LeaveTypeId, authorization, cancellationToken);
        if (leaveTypeError is not null)
            return leaveTypeError;
        if (leaveType is null || leaveType.Id != leaveRequest.LeaveTypeId ||
            string.IsNullOrWhiteSpace(leaveType.Name))
            return Error("invalid_response", "Không thể xác định loại nghỉ của đơn.");

        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "Hủy đơn {0} từ {1:dd/MM/yyyy} đến {2:dd/MM/yyyy} ({3:0.##} ngày làm việc). Lý do: {4}",
            leaveType.Name,
            leaveRequest.StartDate,
            leaveRequest.EndDate,
            leaveRequest.TotalDays,
            leaveRequest.Reason);
        using var actionRequest = AgentHttpRequest.Create(
            HttpMethod.Post,
            "/api/v1/agent-actions/cancel-leave",
            authorization,
            new CreatePendingLeaveCancellationActionRequest(
                leaveRequestId,
                summary,
                string.IsNullOrWhiteSpace(note) ? null : note.Trim()));
        var (action, actionError) = await SendJsonAsync<PendingAgentActionResponse>(
            AgentHttpClients.Hr, actionRequest, cancellationToken);
        if (actionError is not null)
            return actionError;
        if (action is null || action.Id == Guid.Empty ||
            !string.Equals(action.ActionType, "LEAVE_CANCEL", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(action.Summary))
            return Error("invalid_response", "HR không trả về đề xuất hủy đơn hợp lệ.");

        return JsonSerializer.Serialize(new
        {
            status = "awaiting_confirmation",
            actionType = action.ActionType,
            id = action.Id,
            summary = action.Summary,
            expiresAtUtc = action.ExpiresAtUtc,
            actionStatus = action.Status
        }, AgentHttpRequest.JsonOptions);
    }

    public async Task<string> GetMyBalancesSummaryAsync(int? year, CancellationToken cancellationToken)
    {
        var requestedYear = year ?? VietnameseDateContext.Today(timeProvider).Year;
        if (requestedYear is < 2000 or > 2100)
            return "Năm cần tra cứu phải nằm trong khoảng 2000–2100.";

        if (!TryGetAuthorization(out var authorization))
            return "Không tìm thấy agent token hợp lệ.";

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-balances/mine?year={requestedYear}",
            authorization);
        var (balances, error) = await SendJsonAsync<AgentLeaveBalance[]>(
            AgentHttpClients.Leave, request, cancellationToken);
        if (error is not null)
            return ReadErrorMessage(error, "Không thể tra cứu số dư phép lúc này. Vui lòng thử lại.");

        var result = (balances ?? [])
            .Where(item => item.Year == requestedYear)
            .OrderBy(item => item.LeaveTypeId)
            .ToArray();
        if (result.Length == 0)
            return $"Năm {requestedYear} chưa có dữ liệu số dư phép của bạn.";

        var (leaveTypeNames, leaveTypesError) = await GetLeaveTypeNamesAsync(
            result.Select(item => item.LeaveTypeId),
            authorization,
            cancellationToken,
            missingTypeMessage: "Không thể xác định tên loại nghỉ cho số dư.");
        if (leaveTypesError is not null)
            return ReadErrorMessage(leaveTypesError, "Không thể tra cứu danh mục loại nghỉ lúc này. Vui lòng thử lại.");

        var lines = result.Select(item =>
            $"{leaveTypeNames[item.LeaveTypeId]}: còn {FormatBalance(item.Available)} ngày " +
            $"(được cấp {FormatBalance(item.Entitled)}, đã dùng {FormatBalance(item.Used)}, " +
            $"đang chờ {FormatBalance(item.Pending)})");

        return $"Năm {requestedYear}, số dư phép của bạn: {string.Join("; ", lines)}.";
    }

    public async Task<string> ProposeCreateLeaveActionAsync(
        string leaveTypeCode,
        string startDateText,
        int? workingDays,
        string? endDateText,
        string reason,
        CancellationToken cancellationToken)
    {
        var hasEndDate = !string.IsNullOrWhiteSpace(endDateText);
        if (string.IsNullOrWhiteSpace(leaveTypeCode) ||
            !TryParseIsoDate(startDateText, out var startDate) ||
            workingDays.HasValue == hasEndDate ||
            workingDays is < 1 or > 366 ||
            (hasEndDate && !TryParseIsoDate(endDateText, out _)) ||
            string.IsNullOrWhiteSpace(reason) ||
            reason.Trim().Length > 1000)
        {
            return Error(
                "invalid_request",
                "Cần loại nghỉ, ngày bắt đầu, đúng một trong số ngày làm việc hoặc ngày kết thúc và lý do hợp lệ.");
        }

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var (activeTypes, typesError) = await GetActiveLeaveTypesAsync(authorization, cancellationToken);
        if (typesError is not null)
            return typesError;

        var matchingTypes = FindLeaveTypesByCode(activeTypes ?? [], leaveTypeCode);
        if (matchingTypes.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "error",
                code = "leave_type_not_found",
                message = "Không tìm thấy loại nghỉ phù hợp. Hãy hỏi người dùng chọn trong danh sách.",
                availableTypes = (activeTypes ?? []).Select(item => item.Name)
            }, AgentHttpRequest.JsonOptions);
        }

        if (matchingTypes.Length > 1)
        {
            return JsonSerializer.Serialize(new
            {
                status = "error",
                code = "ambiguous_leave_type",
                message = "Có nhiều loại nghỉ phù hợp; hãy hỏi người dùng chọn đúng loại.",
                matches = matchingTypes.Select(item => item.Name)
            }, AgentHttpRequest.JsonOptions);
        }

        var windowResult = await CheckDateWindowAsync(
            startDateText, workingDays, endDateText, false, cancellationToken);
        if (AgentToolResultParser.TryReadToolError(windowResult, out _, out _))
            return windowResult;

        var window = TryReadLeaveWindow(windowResult);
        if (window is null || window.Overlapping is null || window.EndDate < startDate)
            return Error("invalid_response", "Leave Service không trả về kết quả kiểm tra lịch hợp lệ.");
        if (window.Overlapping.Count > 0)
            return windowResult;
        if (window.WorkingDays <= 0)
            return Error(
                "no_working_days_in_range",
                "Khoảng ngày đã chọn không có ngày làm việc theo lịch HR. Vui lòng chọn lại ngày nghỉ.");

        var endDate = window.EndDate;

        var leaveType = matchingTypes[0];
        using var validationRequest = AgentHttpRequest.Create(
            HttpMethod.Post,
            "/api/v1/leave-requests/validate",
            authorization,
            new CreateLeaveRequest(leaveType.Id, startDate, endDate, reason.Trim()));
        var (validation, validationError) = await SendJsonAsync<AgentLeaveValidationResponse>(
            AgentHttpClients.Leave, validationRequest, cancellationToken);
        if (validationError is not null)
        {
            if (AgentToolResultParser.TryReadToolError(validationError, out var errorCode, out _) &&
                errorCode == "leave_request_overlap")
            {
                var overlapWindowResult = await CheckDateWindowAsync(
                    startDateText, null, endDateText, false, cancellationToken);
                if (!AgentToolResultParser.TryReadToolError(overlapWindowResult, out _, out _))
                {
                    var overlapWindow = TryReadLeaveWindow(overlapWindowResult);
                    if (overlapWindow is not null && overlapWindow.Overlapping is { Count: > 0 })
                        return overlapWindowResult;
                }
            }

            return validationError;
        }
        if (validation is null || validation.WorkingDays <= 0)
            return Error("invalid_response", "Leave Service không trả về số ngày làm việc hợp lệ.");

        var pendingRequest = new CreatePendingLeaveActionRequest(
            leaveType.Id, leaveType.Name, startDate, endDate, validation.WorkingDays, reason.Trim());
        using var pendingActionRequest = AgentHttpRequest.Create(
            HttpMethod.Post, "/api/v1/agent-actions", authorization, pendingRequest);
        var (action, actionError) = await SendJsonAsync<PendingAgentActionResponse>(
            AgentHttpClients.Hr, pendingActionRequest, cancellationToken);
        if (actionError is not null)
            return actionError;
        if (action is null)
            return Error("invalid_response", "HR không trả về thông tin đề xuất hợp lệ.");

        return JsonSerializer.Serialize(new
        {
            status = "awaiting_confirmation",
            actionType = action.ActionType,
            id = action.Id,
            summary = string.Format(
                CultureInfo.InvariantCulture,
                "{0} từ {1:yyyy-MM-dd} đến {2:yyyy-MM-dd} ({3:0.##} ngày làm việc). Lý do: {4}",
                leaveType.Name, startDate, endDate, validation.WorkingDays, reason.Trim()),
            expiresAtUtc = action.ExpiresAtUtc,
            actionStatus = action.Status
        }, AgentHttpRequest.JsonOptions);
    }

    private static AgentLeaveWindowCheckResponse? TryReadLeaveWindow(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            if (!AgentToolResultParser.TryGetPropertyIgnoreCase(document.RootElement, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            return JsonSerializer.Deserialize<AgentLeaveWindowCheckResponse>(
                result,
                AgentHttpRequest.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ReadErrorMessage(string error, string fallback)
    {
        try
        {
            using var document = JsonDocument.Parse(error);
            return document.RootElement.TryGetProperty("message", out var message) &&
                   message.ValueKind == JsonValueKind.String &&
                   !string.IsNullOrWhiteSpace(message.GetString())
                ? message.GetString()!
                : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static string FormatBalance(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    private async Task<(T? Value, string? Error)> SendJsonAsync<T>(
        string clientName,
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        Action<HttpResponseMessage>? onSuccess = null)
        where T : class
    {
        try
        {
            using var response = await httpClientFactory
                .CreateClient(clientName)
                .SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var requestUri = request.RequestUri;
                var requestPath = requestUri is null
                    ? "(unknown)"
                    : requestUri.IsAbsoluteUri
                        ? requestUri.AbsolutePath
                        : requestUri.OriginalString.Split('?', 2)[0];

                logger.LogWarning(
                    "Agent downstream request failed: client={ClientName}, method={Method}, path={Path}, status={StatusCode}.",
                    clientName,
                    request.Method.Method,
                    requestPath,
                    (int)response.StatusCode);

                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                var problemCode = ReadProblemCode(body);
                var errorCode = AgentErrorMapper.MapDownstreamErrorCode(response.StatusCode, problemCode);
                return (null, Error(errorCode, AgentErrorMapper.GetToolErrorMessage(errorCode)));
            }

            onSuccess?.Invoke(response);
            var value = await response.Content.ReadFromJsonAsync<T>(AgentHttpRequest.JsonOptions, cancellationToken);
            return value is null
                ? (null, Error("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ."))
                : (value, null);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(
                "Downstream service {ClientName} is unavailable; exceptionType={ExceptionType}.",
                clientName,
                exception.GetType().Name);
            return (null, Error("downstream_unavailable", "Dịch vụ cần thiết hiện không khả dụng."));
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Downstream service {ClientName} timed out; exceptionType={ExceptionType}.",
                clientName,
                exception.GetType().Name);
            return (null, Error("downstream_timeout", "Dịch vụ cần thiết phản hồi quá thời gian."));
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Downstream service {ClientName} returned invalid JSON.", clientName);
            return (null, Error("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ."));
        }
    }

    private static string NormalizeDepartmentName(string value)
    {
        var normalized = RemoveSearchDiacritics(value).Trim();
        if (normalized.StartsWith("phong ban ", StringComparison.OrdinalIgnoreCase))
            return normalized["phong ban ".Length..].Trim();
        if (normalized.StartsWith("phong ", StringComparison.OrdinalIgnoreCase))
            return normalized["phong ".Length..].Trim();
        return normalized;
    }

    private static string RemoveSearchDiacritics(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var characters = decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray();
        return new string(characters)
            .Replace('đ', 'd')
            .Replace('Đ', 'D')
            .Normalize(NormalizationForm.FormC);
    }

    private static bool TryParseIsoDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    private async Task<(AgentLeaveType[]? Value, string? Error)> GetActiveLeaveTypesAsync(
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            "/api/v1/leave-types?authoritative=true",
            authorization);
        var (leaveTypes, error) = await SendJsonAsync<AgentLeaveType[]>(
            AgentHttpClients.Hr,
            request,
            cancellationToken);
        if (error is not null)
        {
            return (null, error);
        }

        return ((leaveTypes ?? [])
            .Where(item => item.IsActive)
            .OrderBy(item => item.Id)
            .ToArray(), null);
    }

    private async Task<(AgentLeaveType? Value, string? Error)> GetLeaveTypeByIdAsync(
        int leaveTypeId,
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-types/{leaveTypeId}?authoritative=true",
            authorization);
        return await SendJsonAsync<AgentLeaveType>(
            AgentHttpClients.Hr,
            request,
            cancellationToken);
    }

    private async Task<(Dictionary<int, string> Names, string? Error)> GetLeaveTypeNamesAsync(
        IEnumerable<int> leaveTypeIds,
        string authorization,
        CancellationToken cancellationToken,
        IReadOnlyCollection<AgentLeaveType>? knownTypes = null,
        string missingTypeMessage = "Không thể xác định loại nghỉ.")
    {
        var ids = leaveTypeIds.Distinct().ToArray();
        if (ids.Length == 0)
            return (new Dictionary<int, string>(), null);

        if (knownTypes is null)
        {
            var (activeTypes, error) = await GetActiveLeaveTypesAsync(authorization, cancellationToken);
            if (error is not null)
                return (new Dictionary<int, string>(), error);
            knownTypes = activeTypes ?? [];
        }

        var names = knownTypes.ToDictionary(item => item.Id, item => item.Name);
        foreach (var id in ids)
        {
            if (names.ContainsKey(id))
                continue;

            var (leaveType, error) = await GetLeaveTypeByIdAsync(id, authorization, cancellationToken);
            if (error is not null)
                return (new Dictionary<int, string>(), error);
            if (leaveType is null || leaveType.Id != id || string.IsNullOrWhiteSpace(leaveType.Name))
                return (new Dictionary<int, string>(), Error("invalid_response", missingTypeMessage));

            names[id] = leaveType.Name;
        }

        return (names, null);
    }


    private static AgentLeaveType[] FindLeaveTypesByCode(
        IEnumerable<AgentLeaveType> activeTypes,
        string code) =>
        activeTypes
            .Where(item => string.Equals(
                item.Code, code.Trim(), StringComparison.OrdinalIgnoreCase))
            .ToArray();

    private string GetPermissionScope(string permissionCode)
    {
        var permissionJson = httpContextAccessor.HttpContext?.User.FindFirst("perm")?.Value;
        if (string.IsNullOrWhiteSpace(permissionJson))
            return "Unknown";

        try
        {
            using var document = JsonDocument.Parse(permissionJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return "Unknown";

            var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var grant in document.RootElement.EnumerateArray())
            {
                if (grant.ValueKind != JsonValueKind.Object ||
                    !grant.TryGetProperty("p", out var code) ||
                    code.ValueKind != JsonValueKind.String ||
                    !string.Equals(code.GetString(), permissionCode, StringComparison.OrdinalIgnoreCase) ||
                    !grant.TryGetProperty("s", out var scopeValues) ||
                    scopeValues.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var scope in scopeValues.EnumerateArray())
                {
                    if (scope.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(scope.GetString()))
                        scopes.Add(scope.GetString()!);
                }
            }

            if (scopes.Contains("All")) return "All";
            if (scopes.Contains("Team")) return "Team";
            if (scopes.Contains("Self")) return "Self";
            return "None";
        }
        catch (JsonException)
        {
            return "Unknown";
        }
    }

    private bool TryGetAuthorization(out string authorization)
    {
        authorization = httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString() ?? string.Empty;
        return AuthenticationHeaderValue.TryParse(authorization, out var header) &&
               string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase);
    }

    private static string? ReadProblemCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            foreach (var propertyName in new[] { "code", "title" })
            {
                if (AgentToolResultParser.TryGetPropertyIgnoreCase(document.RootElement, propertyName, out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(value.GetString()))
                    return value.GetString();
            }
        }
        catch (JsonException)
        {
            // The HTTP status remains sufficient when upstream does not return ProblemDetails.
        }

        return null;
    }

    private static string Error(string code, string message) =>
        JsonSerializer.Serialize(new { status = "error", code, message }, AgentHttpRequest.JsonOptions);

    private sealed record AgentHoliday(int Id, DateOnly HolidayDate, string Name);

    private sealed record AgentLeavePolicy(
        int Id,
        int LeaveTypeId,
        string LeaveTypeCode,
        string LeaveTypeName,
        int Year,
        decimal DaysPerYear,
        DateOnly EffectiveFrom,
        DateTime CreatedAtUtc,
        string Reason);

    private sealed record AgentLeaveCalendarItem(
        Guid Id,
        Guid EmployeeId,
        Guid? ApproverId,
        int DepartmentId,
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        decimal TotalDays,
        string Reason,
        JsonElement Status,
        DateTime CreatedAtUtc);

    private sealed record AgentPendingLeaveRequest(
        Guid Id,
        Guid EmployeeId,
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        decimal TotalDays,
        string Reason,
        JsonElement Status,
        DateTime CreatedAtUtc);

    private sealed record AgentEmployeeSearchResult(
        Guid Id,
        string Code,
        string FullName,
        string? Email = null,
        string? Role = null,
        DateOnly? HireDate = null,
        bool? IsActive = null,
        string? DepartmentName = null,
        string? ManagerName = null);
    private sealed record AgentEmployeeInformation(Guid Id, string Code, string FullName, string Email, string Role, DateOnly HireDate, bool IsActive, int DepartmentId, string DepartmentName, Guid? ManagerId, string? ManagerName);
    private sealed record AgentEmployeeOverviewResponse(AgentEmployeeSummary? Summary);
    private sealed record AgentEmployeeSummary(int Total, int Active, int Managers);
    private sealed record AgentEmployeeDepartmentSummaryResponse(
        string Scope,
        IReadOnlyList<AgentEmployeeDepartmentCount> Departments);
    private sealed record AgentEmployeeDepartmentCount(string DepartmentName, int EmployeeCount);
    private sealed record AgentEmployeeLookup(Guid Id, string FullName);

    private sealed record CreatePendingLeaveDecisionActionRequest(
        Guid LeaveRequestId,
        string Decision,
        string Summary,
        string? Note);

    private sealed record AgentLeaveRequestDetails(
        Guid Id,
        Guid EmployeeId,
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        decimal TotalDays,
        string Reason,
        JsonElement Status,
        DateTime CreatedAtUtc,
        IReadOnlyList<AgentLeaveRequestHistory>? History);

    private sealed record AgentLeaveRequestHistory(
        Guid Id,
        Guid ActorId,
        string Action,
        string? FromStatus,
        string ToStatus,
        string? Note,
        DateTime CreatedAtUtc);

    private sealed record AgentLeaveRequest(
        Guid Id,
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        decimal TotalDays,
        string Reason,
        JsonElement Status,
        DateTime? CreatedAtUtc);

    private sealed record CreatePendingLeaveCancellationActionRequest(
        Guid LeaveRequestId,
        string Summary,
        string? Note);

    private sealed record AgentLeaveRequestSummary(
        int Pending,
        int? Approved,
        int? Total,
        int? PendingEmployeeCount,
        int? ApprovedEmployeeCount,
        int? RejectedEmployeeCount,
        int? CancelledEmployeeCount,
        int? TotalEmployeeCount,
        int? Rejected = null,
        int? Cancelled = null);

    private sealed record AgentLeaveBalance(
        int LeaveTypeId,
        int Year,
        decimal Entitled,
        decimal Used,
        decimal Pending,
        decimal Available);

    private sealed record AgentLeaveType(
        int Id,
        string Code,
        string Name,
        bool IsActive);

    private sealed record AgentLeaveValidationResponse(decimal WorkingDays);

    private sealed record CreateLeaveRequest(
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        string Reason);

    private sealed record LeaveWindowCheckRequest(
        DateOnly StartDate,
        int? WorkingDays,
        DateOnly? EndDate,
        bool AllowPastDates);

    private sealed record AgentLeaveWindowCheckResponse(
        DateOnly StartDate,
        DateOnly EndDate,
        decimal WorkingDays,
        IReadOnlyDictionary<int, decimal> WorkingDaysByYear,
        DateOnly ReturnDate,
        IReadOnlyList<LeaveWindowNonWorkingDay> NonWorkingDays,
        IReadOnlyList<LeaveWindowOverlap> Overlapping);

    private sealed record LeaveWindowNonWorkingDay(DateOnly Date, string Reason);

    private sealed record LeaveWindowOverlap(DateOnly StartDate, DateOnly EndDate, string Status);

    private sealed record CreatePendingLeaveActionRequest(
        int LeaveTypeId,
        string LeaveTypeName,
        DateOnly StartDate,
        DateOnly EndDate,
        decimal WorkingDays,
        string Reason);

    private sealed record PendingAgentActionResponse(
        Guid Id,
        string ActionType,
        string Summary,
        string Status,
        DateTime ExpiresAtUtc);
}
