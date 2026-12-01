using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentService.Application;

namespace AgentService.Api.Services;

public sealed class AgentDownstreamClient(
    IHttpContextAccessor httpContextAccessor,
    IHttpClientFactory httpClientFactory,
    TimeProvider timeProvider,
    ILogger<AgentDownstreamClient> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);

    public async Task<string> GetMyBalancesAsync(int? year, CancellationToken cancellationToken)
    {
        var requestedYear = year ??
            timeProvider.GetUtcNow().ToOffset(BusinessOffset).Year;
        if (requestedYear is < 2000 or > 2100)
        {
            return Error("invalid_year", "Năm cần tra cứu phải nằm trong khoảng 2000–2100.");
        }

        if (!TryGetAuthorization(out var authorization))
        {
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");
        }

        using var request = CreateRequest(
            HttpMethod.Get,
            $"/api/v1/leave-balances/mine?year={requestedYear}",
            authorization);
        var (balances, error) = await SendJsonAsync<AgentLeaveBalance[]>(
            AgentHttpClients.Leave,
            request,
            cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var result = (balances ?? [])
            .Where(item => item.Year == requestedYear)
            .OrderBy(item => item.LeaveTypeId)
            .Select(item => new
            {
                item.LeaveTypeId,
                item.Year,
                item.Entitled,
                item.Used,
                item.Pending,
                item.Available
            });
        return JsonSerializer.Serialize(
            new { status = "ok", year = requestedYear, balances = result },
            JsonOptions);
    }

    public Task<string> ProposeCreateLeaveActionAsync(
        int leaveTypeId,
        string startDateText,
        string endDateText,
        string reason,
        CancellationToken cancellationToken) =>
        ProposeCreateLeaveActionCoreAsync(
            leaveTypeId,
            resolvedLeaveType: null,
            startDateText,
            endDateText,
            reason,
            cancellationToken);

    public async Task<string> ProposeCreateLeaveActionByCodeAsync(
        string leaveTypeCode,
        DateOnly startDate,
        DateOnly endDate,
        string reason,
        CancellationToken cancellationToken)
    {
        if (!TryGetAuthorization(out var authorization))
        {
            return Error("unauthorized", "Không tìm thấy phiên trợ lý hợp lệ.");
        }

        using var request = CreateRequest(
            HttpMethod.Get,
            "/api/v1/leave-types?authoritative=true&includeInactive=false",
            authorization);
        var (leaveTypes, error) = await SendJsonAsync<AgentLeaveType[]>(
            AgentHttpClients.Hr,
            request,
            cancellationToken);
        if (error is not null)
        {
            return error;
        }

        var leaveType = (leaveTypes ?? []).SingleOrDefault(item =>
            string.Equals(item.Code, leaveTypeCode, StringComparison.OrdinalIgnoreCase) && item.IsActive);
        if (leaveType is null)
        {
            return Error("leave_type_not_found", "Không tìm thấy loại nghỉ đang hoạt động tương ứng.");
        }

        return await ProposeCreateLeaveActionCoreAsync(
            leaveType.Id,
            leaveType,
            startDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            endDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            reason,
            cancellationToken);
    }

    private async Task<string> ProposeCreateLeaveActionCoreAsync(
        int leaveTypeId,
        AgentLeaveType? resolvedLeaveType,
        string startDateText,
        string endDateText,
        string reason,
        CancellationToken cancellationToken)
    {
        if (leaveTypeId <= 0 ||
            !DateOnly.TryParseExact(startDateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var startDate) ||
            !DateOnly.TryParseExact(endDateText, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var endDate) ||
            endDate < startDate ||
            endDate.DayNumber - startDate.DayNumber + 1 > 366 ||
            startDate < DateOnly.FromDateTime(
                timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime) ||
            string.IsNullOrWhiteSpace(reason) ||
            reason.Trim().Length > 1000)
        {
            return Error(
                "invalid_request",
                "Thông tin đơn nghỉ không hợp lệ; ngày phải theo yyyy-MM-dd, không quá 366 ngày và lý do tối đa 1000 ký tự.");
        }

        if (!TryGetAuthorization(out var authorization))
        {
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");
        }

        var leaveType = resolvedLeaveType;
        if (leaveType is null)
        {
            using var leaveTypeRequest = CreateRequest(
                HttpMethod.Get,
                $"/api/v1/leave-types/{leaveTypeId}?authoritative=true",
                authorization);
            var (loadedLeaveType, leaveTypeError) = await SendJsonAsync<AgentLeaveType>(
                AgentHttpClients.Hr,
                leaveTypeRequest,
                cancellationToken);
            if (leaveTypeError is not null)
            {
                return leaveTypeError;
            }

            leaveType = loadedLeaveType;
        }

        if (leaveType is not { IsActive: true })
        {
            return Error("inactive_leave_type", "Loại nghỉ không tồn tại hoặc đã bị vô hiệu hóa.");
        }

        using var holidaysRequest = CreateRequest(
            HttpMethod.Get,
            $"/api/v1/holidays?from={startDate:yyyy-MM-dd}&to={endDate:yyyy-MM-dd}&authoritative=true",
            authorization);
        var (holidays, holidaysError) = await SendJsonAsync<AgentHoliday[]>(
            AgentHttpClients.Hr,
            holidaysRequest,
            cancellationToken);
        if (holidaysError is not null)
        {
            return holidaysError;
        }

        var daysByYear = CalculateWorkingDaysByYear(startDate, endDate, holidays ?? []);
        if (daysByYear.Count == 0)
        {
            return Error("no_working_days", "Khoảng thời gian không có ngày làm việc.");
        }

        if (leaveType.DeductsBalance)
        {
            foreach (var (year, requestedDays) in daysByYear)
            {
                using var balancesRequest = CreateRequest(
                    HttpMethod.Get,
                    $"/api/v1/leave-balances/mine?year={year}",
                    authorization);
                var (balances, balancesError) = await SendJsonAsync<AgentLeaveBalance[]>(
                    AgentHttpClients.Leave,
                    balancesRequest,
                    cancellationToken);
                if (balancesError is not null)
                {
                    return balancesError;
                }

                var balance = (balances ?? []).SingleOrDefault(item =>
                    item.LeaveTypeId == leaveTypeId && item.Year == year);
                if (balance is null)
                {
                    return Error("balance_unavailable", $"Không thể xác minh số dư phép năm {year}.");
                }

                if (balance.Available < requestedDays)
                {
                    return Error(
                        "insufficient_balance",
                        $"Số dư hiện tại không đủ cho {requestedDays} ngày làm việc trong năm {year}.");
                }
            }
        }

        var (requests, requestsError) = await GetMyRequestsAsync(authorization, cancellationToken);
        if (requestsError is not null)
        {
            return requestsError;
        }

        if ((requests ?? []).Any(item =>
                item.Status is 0 or 1 &&
                item.StartDate <= endDate &&
                item.EndDate >= startDate))
        {
            return Error("overlapping_request", "Khoảng thời gian trùng với một đơn đang chờ hoặc đã được duyệt.");
        }

        var pendingRequest = new CreatePendingLeaveActionRequest(
            leaveTypeId,
            startDate,
            endDate,
            reason.Trim());
        using var pendingActionRequest = CreateRequest(
            HttpMethod.Post,
            "/api/v1/agent-actions",
            authorization,
            pendingRequest);
        var (action, actionError) = await SendJsonAsync<PendingAgentActionResponse>(
            AgentHttpClients.Hr,
            pendingActionRequest,
            cancellationToken);
        if (actionError is not null)
        {
            return actionError;
        }

        if (action is null)
        {
            return Error("invalid_response", "HR không trả về thông tin đề xuất hợp lệ.");
        }

        return JsonSerializer.Serialize(new
        {
            status = "awaiting_confirmation",
            id = action.Id,
            summary = $"{leaveType.Name}: {startDate:dd/MM/yyyy} đến {endDate:dd/MM/yyyy}; {daysByYear.Values.Sum():0.##} ngày làm việc; lý do: {reason.Trim()}",
            expiresAtUtc = action.ExpiresAtUtc,
            actionStatus = action.Status
        }, JsonOptions);
    }

    private async Task<(AgentLeaveRequest[]? Value, string? Error)> GetMyRequestsAsync(
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Get,
            "/api/v1/leave-requests/mine?page=1&pageSize=100",
            authorization);
        var client = httpClientFactory.CreateClient(AgentHttpClients.Leave);

        try
        {
            using var response = await client.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, ErrorForStatus(response.StatusCode));
            }

            if (!response.Headers.TryGetValues("X-Total-Count", out var countValues) ||
                !int.TryParse(countValues.SingleOrDefault(), CultureInfo.InvariantCulture, out var totalCount))
            {
                return (null, Error("invalid_response", "Không thể xác minh đầy đủ các đơn nghỉ hiện có."));
            }

            if (totalCount > 100)
            {
                return (null, Error("preflight_inconclusive", "Có quá nhiều đơn để kiểm tra trùng lịch an toàn."));
            }

            var requests = await response.Content.ReadFromJsonAsync<AgentLeaveRequest[]>(JsonOptions, cancellationToken);
            return requests is null
                ? (null, Error("invalid_response", "Leave Service trả về danh sách đơn không hợp lệ."))
                : (requests, null);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Leave Service request preflight is unavailable.");
            return (null, Error("downstream_unavailable", "Leave Service hiện không khả dụng."));
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Leave Service request preflight timed out.");
            return (null, Error("downstream_timeout", "Leave Service phản hồi quá thời gian."));
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Leave Service returned an invalid request list.");
            return (null, Error("invalid_response", "Leave Service trả về dữ liệu không hợp lệ."));
        }
    }

    private async Task<(T? Value, string? Error)> SendJsonAsync<T>(
        string clientName,
        HttpRequestMessage request,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var response = await httpClientFactory
                .CreateClient(clientName)
                .SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, ErrorForStatus(response.StatusCode));
            }

            var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
            return value is null
                ? (null, Error("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ."))
                : (value, null);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Downstream service {ClientName} is unavailable.", clientName);
            return (null, Error("downstream_unavailable", "Dịch vụ cần thiết hiện không khả dụng."));
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Downstream service {ClientName} timed out.", clientName);
            return (null, Error("downstream_timeout", "Dịch vụ cần thiết phản hồi quá thời gian."));
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Downstream service {ClientName} returned invalid JSON.", clientName);
            return (null, Error("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ."));
        }
    }

    private static Dictionary<int, decimal> CalculateWorkingDaysByYear(
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<AgentHoliday> holidays)
    {
        var holidaysByDate = holidays.Select(item => item.HolidayDate).ToHashSet();
        var result = new Dictionary<int, decimal>();
        var date = startDate;
        while (true)
        {
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) &&
                !holidaysByDate.Contains(date))
            {
                result[date.Year] = result.GetValueOrDefault(date.Year) + 1m;
            }

            if (date == endDate)
            {
                break;
            }

            date = date.AddDays(1);
        }

        return result;
    }

    private bool TryGetAuthorization(out string authorization)
    {
        authorization = httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString() ?? string.Empty;
        return AuthenticationHeaderValue.TryParse(authorization, out var header) &&
               string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase);
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string authorization,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static string ErrorForStatus(HttpStatusCode statusCode) =>
        (int)statusCode switch
        {
            401 or 403 => Error("forbidden", "Yêu cầu không được cấp quyền."),
            404 => Error("not_found", "Không tìm thấy dữ liệu được yêu cầu."),
            409 => Error("conflict", "Dữ liệu đã thay đổi hoặc xung đột với yêu cầu."),
            422 => Error("business_rule", "Yêu cầu không đáp ứng quy tắc nghiệp vụ."),
            503 => Error("downstream_unavailable", "Dịch vụ cần thiết hiện không khả dụng."),
            _ => Error("downstream_error", "Dịch vụ cần thiết không thể xử lý yêu cầu.")
        };

    private static string Error(string code, string message) =>
        JsonSerializer.Serialize(new { status = "error", code, message }, JsonOptions);

    private sealed record AgentLeaveBalance(
        int LeaveTypeId,
        int Year,
        decimal Entitled,
        decimal Used,
        decimal Pending,
        decimal Available);

    private sealed record AgentLeaveType(int Id, string Code, string Name, bool DeductsBalance, bool IsActive);

    private sealed record AgentHoliday(DateOnly HolidayDate);

    private sealed record AgentLeaveRequest(
        DateOnly StartDate,
        DateOnly EndDate,
        int Status);

    private sealed record CreatePendingLeaveActionRequest(
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        string Reason);

    private sealed record PendingAgentActionResponse(
        Guid Id,
        string ActionType,
        string Summary,
        string Status,
        DateTime ExpiresAtUtc);
}
