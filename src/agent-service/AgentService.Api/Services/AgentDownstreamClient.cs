using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text;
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

    public string GetToday()
    {
        var today = DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime);
        var weekday = today.DayOfWeek switch
        {
            DayOfWeek.Monday => "Thứ hai",
            DayOfWeek.Tuesday => "Thứ ba",
            DayOfWeek.Wednesday => "Thứ tư",
            DayOfWeek.Thursday => "Thứ năm",
            DayOfWeek.Friday => "Thứ sáu",
            DayOfWeek.Saturday => "Thứ bảy",
            _ => "Chủ nhật"
        };

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            date = today,
            weekday
        }, JsonOptions);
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

        using var request = CreateRequest(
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
        }, JsonOptions);
    }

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
            })
            .ToArray();
        if (result.Length == 0)
        {
            return JsonSerializer.Serialize(
                new
                {
                    status = "no_data",
                    year = requestedYear,
                    message = $"Chưa có dữ liệu số dư phép năm {requestedYear}; không thể kết luận số dư bằng 0."
                },
                JsonOptions);
        }

        var (leaveTypes, leaveTypesError) = await GetActiveLeaveTypesAsync(
            authorization,
            cancellationToken);
        if (leaveTypesError is not null)
        {
            return leaveTypesError;
        }

        var leaveTypeNames = (leaveTypes ?? []).ToDictionary(item => item.Id, item => item.Name);
        if (result.Any(item => !leaveTypeNames.ContainsKey(item.LeaveTypeId)))
        {
            return Error("invalid_response", "Không thể xác định tên loại nghỉ cho số dư.");
        }

        return JsonSerializer.Serialize(
            new
            {
                status = "ok",
                year = requestedYear,
                balances = result.Select(item => new
                {
                    leaveType = leaveTypeNames[item.LeaveTypeId],
                    item.Year,
                    item.Entitled,
                    item.Used,
                    item.Pending,
                    item.Available
                })
            },
            JsonOptions);
    }

    public async Task<string> GetMyBalancesSummaryAsync(
        int? year,
        CancellationToken cancellationToken)
    {
        var result = await GetMyBalancesAsync(year, cancellationToken);
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var statusElement) ||
                statusElement.ValueKind != JsonValueKind.String)
            {
                return "Không thể xác minh dữ liệu số dư phép. Vui lòng thử lại.";
            }

            var status = statusElement.GetString();
            if (status == "no_data")
            {
                var noDataYear = root.TryGetProperty("year", out var yearElement) &&
                                 yearElement.TryGetInt32(out var parsedYear)
                    ? parsedYear
                    : timeProvider.GetUtcNow().ToOffset(BusinessOffset).Year;
                return $"Năm {noDataYear} chưa có dữ liệu số dư phép của bạn.";
            }

            if (status == "error")
            {
                return root.TryGetProperty("message", out var errorMessage) &&
                       errorMessage.ValueKind == JsonValueKind.String &&
                       !string.IsNullOrWhiteSpace(errorMessage.GetString())
                    ? errorMessage.GetString()!
                    : "Không thể tra cứu số dư phép lúc này. Vui lòng thử lại.";
            }

            if (status != "ok" ||
                !root.TryGetProperty("year", out var balanceYearElement) ||
                !balanceYearElement.TryGetInt32(out var balanceYear) ||
                !root.TryGetProperty("balances", out var balances) ||
                balances.ValueKind != JsonValueKind.Array)
            {
                return "Không thể xác minh dữ liệu số dư phép. Vui lòng thử lại.";
            }

            var lines = new List<string>();
            foreach (var balance in balances.EnumerateArray())
            {
                if (!balance.TryGetProperty("leaveType", out var leaveType) ||
                    leaveType.ValueKind != JsonValueKind.String ||
                    !balance.TryGetProperty("available", out var available) ||
                    !available.TryGetDecimal(out var availableDays) ||
                    !balance.TryGetProperty("entitled", out var entitled) ||
                    !entitled.TryGetDecimal(out var entitledDays) ||
                    !balance.TryGetProperty("used", out var used) ||
                    !used.TryGetDecimal(out var usedDays) ||
                    !balance.TryGetProperty("pending", out var pending) ||
                    !pending.TryGetDecimal(out var pendingDays))
                {
                    return "Không thể xác minh dữ liệu số dư phép. Vui lòng thử lại.";
                }

                lines.Add(
                    $"{leaveType.GetString()}: còn {availableDays.ToString("0.##", CultureInfo.InvariantCulture)} ngày " +
                    $"(được cấp {entitledDays.ToString("0.##", CultureInfo.InvariantCulture)}, " +
                    $"đã dùng {usedDays.ToString("0.##", CultureInfo.InvariantCulture)}, " +
                    $"đang chờ {pendingDays.ToString("0.##", CultureInfo.InvariantCulture)})");
            }

            return lines.Count == 0
                ? $"Năm {balanceYear} chưa có dữ liệu số dư phép của bạn."
                : $"Năm {balanceYear}, số dư phép của bạn: {string.Join("; ", lines)}.";
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Could not format the internal leave-balance response.");
            return "Không thể xác minh dữ liệu số dư phép. Vui lòng thử lại.";
        }
    }

    public async Task<string> ProposeCreateLeaveActionAsync(
        string leaveTypeName,
        string startDateText,
        string endDateText,
        string reason,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(leaveTypeName) ||
            !TryParseIsoDate(startDateText, out var startDate) ||
            !TryParseIsoDate(endDateText, out var endDate) ||
            string.IsNullOrWhiteSpace(reason) ||
            reason.Trim().Length > 1000)
        {
            return Error(
                "invalid_request",
                "Cần loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do hợp lệ để chuẩn bị đề xuất.");
        }

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var (activeTypes, typesError) = await GetActiveLeaveTypesAsync(authorization, cancellationToken);
        if (typesError is not null)
            return typesError;

        var matchingTypes = FindMatchingLeaveTypes(activeTypes ?? [], leaveTypeName);
        if (matchingTypes.Length == 0)
        {
            return JsonSerializer.Serialize(new
            {
                status = "error",
                code = "leave_type_not_found",
                message = "Không tìm thấy loại nghỉ phù hợp. Hãy hỏi người dùng chọn trong danh sách.",
                availableTypes = (activeTypes ?? []).Select(item => item.Name)
            }, JsonOptions);
        }

        if (matchingTypes.Length > 1)
        {
            return JsonSerializer.Serialize(new
            {
                status = "error",
                code = "ambiguous_leave_type",
                message = "Có nhiều loại nghỉ phù hợp; hãy hỏi người dùng chọn đúng loại.",
                matches = matchingTypes.Select(item => item.Name)
            }, JsonOptions);
        }

        var leaveType = matchingTypes[0];
        using var validationRequest = CreateRequest(
            HttpMethod.Post,
            "/api/v1/leave-requests/validate",
            authorization,
            new CreateLeaveRequest(leaveType.Id, startDate, endDate, reason.Trim()));
        var (validation, validationError) = await SendJsonAsync<AgentLeaveValidationResponse>(
            AgentHttpClients.Leave, validationRequest, cancellationToken);
        if (validationError is not null)
            return validationError;
        if (validation is null || validation.WorkingDays <= 0)
            return Error("invalid_response", "Leave Service không trả về số ngày làm việc hợp lệ.");

        var pendingRequest = new CreatePendingLeaveActionRequest(
            leaveType.Id, leaveType.Name, startDate, endDate, validation.WorkingDays, reason.Trim());
        using var pendingActionRequest = CreateRequest(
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
            id = action.Id,
            summary = string.Format(
                CultureInfo.InvariantCulture,
                "{0} từ {1:yyyy-MM-dd} đến {2:yyyy-MM-dd} ({3:0.##} ngày làm việc). Lý do: {4}",
                leaveType.Name, startDate, endDate, validation.WorkingDays, reason.Trim()),
            expiresAtUtc = action.ExpiresAtUtc,
            actionStatus = action.Status
        }, JsonOptions);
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

    private static bool TryParseIsoDate(string? value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    private static string NormalizeLeaveTypeName(string value)
    {
        var decomposed = value.Trim().Replace('đ', 'd').Replace('Đ', 'D')
            .Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(character);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC).ToLowerInvariant();
    }

    private async Task<(AgentLeaveType[]? Value, string? Error)> GetActiveLeaveTypesAsync(
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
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

    private static AgentLeaveType[] FindMatchingLeaveTypes(
        IEnumerable<AgentLeaveType> activeTypes,
        string query)
    {
        var normalizedQuery = NormalizeLeaveTypeName(query);
        if (normalizedQuery.Length == 0)
        {
            return [];
        }

        return activeTypes
            .Where(item =>
                NormalizeLeaveTypeName(item.Name).Contains(normalizedQuery, StringComparison.Ordinal) ||
                NormalizeLeaveTypeName(item.Code).Contains(normalizedQuery, StringComparison.Ordinal) ||
                GetLeaveTypeAliases(item)
                    .Any(alias => NormalizeLeaveTypeName(alias).Contains(normalizedQuery, StringComparison.Ordinal)))
            .ToArray();
    }

    private static IEnumerable<string> GetLeaveTypeAliases(AgentLeaveType leaveType) =>
        leaveType.Code.ToUpperInvariant() switch
        {
            "ANNUAL" => ["phép thường niên", "annual leave"],
            "SICK" => ["nghỉ bệnh", "ốm đau", "sick leave"],
            "UNPAID" => ["nghỉ không hưởng lương", "không hưởng lương", "unpaid leave"],
            _ => []
        };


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
            408 => Error("downstream_timeout", "Dịch vụ cần thiết phản hồi quá thời gian."),
            409 => Error("conflict", "Dữ liệu đã thay đổi hoặc xung đột với yêu cầu."),
            422 => Error("business_rule", "Yêu cầu không đáp ứng quy tắc nghiệp vụ."),
            429 => Error("downstream_rate_limited", "Dịch vụ đang nhận quá nhiều yêu cầu. Vui lòng thử lại sau."),
            >= 500 and <= 599 => Error("downstream_upstream_error", "Dịch vụ cần thiết hiện không khả dụng."),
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
