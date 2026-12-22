using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using AgentService.Application;

namespace AgentService.Api.Services;

public sealed partial class AgentDownstreamClient
{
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
        int? totalCount = null;
        var (leaveRequests, error) = await SendJsonAsync<AgentLeaveRequest[]>(
            AgentHttpClients.Leave,
            request,
            cancellationToken,
            response =>
            {
                if (response.Headers.TryGetValues("X-Total-Count", out var values) &&
                    int.TryParse(values.FirstOrDefault(), out var parsedCount))
                    totalCount = parsedCount;
            });
        if (error is not null)
            return ReadErrorMessage(error, "Không thể tra cứu đơn nghỉ của bạn lúc này. Vui lòng thử lại.");

        var requests = leaveRequests ?? [];
        if (requests.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "ok",
                source = "mine",
                returnedCount = 0,
                totalCount = 0,
                limit,
                mayHaveMore = false,
                requests = Array.Empty<object>(),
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
            source = "mine",
            returnedCount = formattedRequests.Count,
            totalCount = totalCount ?? formattedRequests.Count,
            limit,
            mayHaveMore = totalCount.HasValue &&
                         (long)formattedRequests.Count < totalCount.Value,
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
            .ThenBy(item => item.Id)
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
}
