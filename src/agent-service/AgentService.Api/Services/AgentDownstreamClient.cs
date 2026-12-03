using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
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
    private static readonly Regex VietnameseSlashDatePattern = new(
        @"^\d{1,2}/\d{1,2}(?:/\d{4})?$",
        RegexOptions.Compiled);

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
        var today = DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime);
        var hasEndDate = !string.IsNullOrWhiteSpace(endDateText);
        if (!TryParseBusinessDate(startDateText, today, out var startDate) ||
            startDate.Year is < 2000 or > 2100 ||
            (!allowPastDates && startDate < today))
        {
            return Error(
                "invalid_start_date",
                allowPastDates
                    ? "Ngày bắt đầu không hợp lệ hoặc nằm ngoài phạm vi năm được hỗ trợ."
                    : "Ngày bắt đầu phải từ hôm nay trở đi và nằm trong phạm vi năm được hỗ trợ.");
        }

        if (workingDays.HasValue == hasEndDate)
        {
            return Error(
                "invalid_date_range",
                "Cần cung cấp đúng một trong hai thông tin: số ngày làm việc hoặc ngày kết thúc.");
        }

        if (workingDays.HasValue && workingDays.Value is < 1 or > 366)
        {
            return Error("invalid_working_day_count", "Số ngày làm việc phải nằm trong khoảng từ 1 đến 366.");
        }

        DateOnly endDate;
        if (hasEndDate)
        {
            if (!TryParseBusinessDate(endDateText!, today, out endDate) ||
                endDate.Year is < 2000 or > 2100)
            {
                return Error("invalid_end_date", "Ngày kết thúc không hợp lệ hoặc nằm ngoài phạm vi năm được hỗ trợ.");
            }

            if (endDate < startDate)
            {
                return Error("invalid_date_range", "Ngày kết thúc không được trước ngày bắt đầu.");
            }

            if (endDate.DayNumber - startDate.DayNumber + 1 > 366)
            {
                return Error("invalid_date_range", "Khoảng thời gian kiểm tra không được vượt quá 366 ngày.");
            }
        }
        else
        {
            endDate = default;
        }

        if (!TryGetAuthorization(out var authorization))
        {
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");
        }

        // Khi người dùng cung cấp số ngày, tải ngày lễ trong cửa sổ tối đa 366 ngày
        // để backend tự tính ngày kết thúc theo ngày làm việc, không để LLM tính lịch.
        var holidaysTo = workingDays.HasValue
            ? startDate.AddDays(379)
            : endDate.AddDays(14);
        using var holidaysRequest = CreateRequest(
            HttpMethod.Get,
            $"/api/v1/holidays?from={startDate:yyyy-MM-dd}&to={holidaysTo:yyyy-MM-dd}&authoritative=true",
            authorization);
        var (holidays, holidaysError) = await SendJsonAsync<AgentHoliday[]>(
            AgentHttpClients.Hr,
            holidaysRequest,
            cancellationToken);
        if (holidaysError is not null)
        {
            return holidaysError;
        }

        var holidayList = holidays ?? [];
        if (workingDays.HasValue &&
            !TryGetEndDateByWorkingDays(startDate, workingDays.Value, holidayList, out endDate))
        {
            return Error(
                "invalid_working_day_count",
                "Không thể tìm ngày kết thúc trong giới hạn 366 ngày lịch.");
        }

        if (endDate < startDate ||
            endDate.Year is < 2000 or > 2100 ||
            endDate.DayNumber - startDate.DayNumber + 1 > 366)
        {
            return Error("invalid_date_range", "Khoảng nghỉ tối đa là 366 ngày lịch và phải nằm trong năm hỗ trợ.");
        }

        var (window, error) = await CheckMyLeaveWindowCoreAsync(
            startDate,
            endDate,
            authorization,
            cancellationToken,
            holidayList,
            allowNoWorkingDays: allowPastDates);
        if (error is not null)
        {
            return error;
        }

        var checkedWindow = window!;
        var holidayDates = holidayList.Select(item => item.HolidayDate).ToHashSet();
        var nonWorkingDays = Enumerable.Range(0, endDate.DayNumber - startDate.DayNumber + 1)
            .Select(offset => startDate.AddDays(offset))
            .Where(date =>
                date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(date))
            .Select(date => new
            {
                date,
                reason = holidayDates.Contains(date) ? "HRHoliday" : "Weekend"
            })
            .ToArray();
        return JsonSerializer.Serialize(new
        {
            status = "ok",
            startDate,
            endDate,
            workingDays = checkedWindow.WorkingDaysByYear.Values.Sum(),
            workingDaysByYear = checkedWindow.WorkingDaysByYear,
            nonWorkingDays,
            returnDate = checkedWindow.ReturnDate,
            overlapping = checkedWindow.Overlapping.Select(item => new
            {
                item.StartDate,
                item.EndDate,
                status = item.Status == 0 ? "Pending" : "Approved"
            })
        }, JsonOptions);
    }

    private static bool TryGetEndDateByWorkingDays(
        DateOnly startDate,
        int requestedWorkingDays,
        IReadOnlyList<AgentHoliday> holidays,
        out DateOnly endDate)
    {
        var holidayDates = holidays.Select(item => item.HolidayDate).ToHashSet();
        var countedWorkingDays = 0;
        for (var offset = 0; offset < 366; offset++)
        {
            var date = startDate.AddDays(offset);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(date))
            {
                continue;
            }

            countedWorkingDays++;
            if (countedWorkingDays == requestedWorkingDays)
            {
                endDate = date;
                return true;
            }
        }

        endDate = default;
        return false;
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
        var businessToday = DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime);
        if (string.IsNullOrWhiteSpace(leaveTypeName) ||
            !TryParseBusinessDate(startDateText, businessToday, out var startDate) ||
            !TryParseBusinessDate(endDateText, businessToday, out var endDate) ||
            endDate < startDate ||
            endDate.DayNumber - startDate.DayNumber + 1 > 366 ||
            startDate < businessToday ||
            string.IsNullOrWhiteSpace(reason) ||
            reason.Trim().Length > 1000)
        {
            return Error(
                "invalid_request",
                "Thông tin đơn nghỉ không hợp lệ; ngày có thể theo yyyy-MM-dd, dd/MM/yyyy, dd/MM, ngày tương đối hoặc thứ trong tuần; khoảng nghỉ tối đa 366 ngày và lý do tối đa 1000 ký tự.");
        }

        if (!TryGetAuthorization(out var authorization))
        {
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");
        }

        var (activeTypes, typesError) = await GetActiveLeaveTypesAsync(authorization, cancellationToken);
        if (typesError is not null)
        {
            return typesError;
        }

        var matchingTypes = FindMatchingLeaveTypes(activeTypes ?? [], leaveTypeName);
        if (matchingTypes.Length == 0)
        {
            return JsonSerializer.Serialize(
                new
                {
                    status = "error",
                    code = "leave_type_not_found",
                    message = "Không tìm thấy loại nghỉ phù hợp. Hãy hỏi người dùng chọn trong danh sách.",
                    availableTypes = (activeTypes ?? []).Select(item => item.Name)
                },
                JsonOptions);
        }

        if (matchingTypes.Length > 1)
        {
            return JsonSerializer.Serialize(
                new
                {
                    status = "error",
                    code = "ambiguous_leave_type",
                    message = "Có nhiều loại nghỉ phù hợp; hãy hỏi người dùng chọn đúng loại.",
                    matches = matchingTypes.Select(item => item.Name)
                },
                JsonOptions);
        }

        var leaveType = matchingTypes[0];
        var leaveTypeId = leaveType.Id;
        var (window, windowError) = await CheckMyLeaveWindowCoreAsync(
            startDate,
            endDate,
            authorization,
            cancellationToken);
        if (windowError is not null)
        {
            return windowError;
        }

        var daysByYear = window!.WorkingDaysByYear;
        if (window.Overlapping.Length > 0)
        {
            return Error(
                "overlapping_request",
                "Khoảng thời gian trùng với một đơn đang chờ hoặc đã được duyệt.");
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

        var pendingRequest = new CreatePendingLeaveActionRequest(
            leaveTypeId,
            leaveType.Name,
            startDate,
            endDate,
            daysByYear.Values.Sum(),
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
            summary = string.Format(
                CultureInfo.InvariantCulture,
                "{0} từ {1:yyyy-MM-dd} đến {2:yyyy-MM-dd} ({3:0.##} ngày làm việc). Lý do: {4}",
                leaveType.Name,
                startDate,
                endDate,
                daysByYear.Values.Sum(),
                reason.Trim()),
            expiresAtUtc = action.ExpiresAtUtc,
            actionStatus = action.Status
        }, JsonOptions);
    }

    private async Task<(LeaveWindowCheck? Value, string? Error)> CheckMyLeaveWindowCoreAsync(
        DateOnly startDate,
        DateOnly endDate,
        string authorization,
        CancellationToken cancellationToken,
        IReadOnlyList<AgentHoliday>? knownHolidays = null,
        bool allowNoWorkingDays = false)
    {
        IReadOnlyList<AgentHoliday> holidayList;
        if (knownHolidays is not null)
        {
            holidayList = knownHolidays;
        }
        else
        {
            // Lấy ngày lễ dư thêm 14 ngày để có thể xác định ngày làm việc quay lại sau kỳ nghỉ.
            using var holidaysRequest = CreateRequest(
                HttpMethod.Get,
                $"/api/v1/holidays?from={startDate:yyyy-MM-dd}&to={endDate.AddDays(14):yyyy-MM-dd}&authoritative=true",
                authorization);
            var (holidays, holidaysError) = await SendJsonAsync<AgentHoliday[]>(
                AgentHttpClients.Hr,
                holidaysRequest,
                cancellationToken);
            if (holidaysError is not null)
            {
                return (null, holidaysError);
            }

            holidayList = holidays ?? [];
        }
        var daysByYear = CalculateWorkingDaysByYear(startDate, endDate, holidayList);
        // Tra cứu lịch vẫn hợp lệ khi toàn bộ khoảng ngày là cuối tuần/ngày lễ.
        // Chỉ luồng chuẩn bị đơn nghỉ mới cần từ chối khoảng có 0 ngày làm việc.
        if (daysByYear.Count == 0 && !allowNoWorkingDays)
        {
            return (null, Error("no_working_days", "Khoảng thời gian không có ngày làm việc."));
        }

        // API lịch giới hạn 62 ngày mỗi lần gọi; chia nhỏ để kiểm tra đủ cả khoảng tối đa 366 ngày.
        var requests = new List<AgentLeaveRequest>();
        var chunkStart = startDate;
        while (chunkStart <= endDate)
        {
            var chunkEnd = chunkStart.AddDays(Math.Min(61, endDate.DayNumber - chunkStart.DayNumber));
            using var calendarRequest = CreateRequest(
                HttpMethod.Get,
                $"/api/v1/leave-requests/calendar?from={chunkStart:yyyy-MM-dd}&to={chunkEnd:yyyy-MM-dd}",
                authorization);
            var (calendarItems, calendarError) = await SendJsonAsync<AgentLeaveRequest[]>(
                AgentHttpClients.Leave,
                calendarRequest,
                cancellationToken);
            if (calendarError is not null)
            {
                return (null, calendarError);
            }

            requests.AddRange(calendarItems ?? []);
            chunkStart = chunkEnd.AddDays(1);
        }

        var overlapping = requests
            .Where(item =>
                item.Status is 0 or 1 &&
                item.StartDate <= endDate &&
                item.EndDate >= startDate)
            .DistinctBy(item => item.Id)
            .OrderBy(item => item.StartDate)
            .ToArray();
        var holidayDates = holidayList.Select(item => item.HolidayDate).ToHashSet();
        var returnDate = endDate.AddDays(1);
        var searchLimit = endDate.AddDays(14);
        while (returnDate <= searchLimit &&
               (returnDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(returnDate)))
        {
            returnDate = returnDate.AddDays(1);
        }

        if (returnDate > searchLimit)
        {
            return (null, Error("return_date_unavailable", "Không thể xác định ngày làm việc quay lại."));
        }

        return (new LeaveWindowCheck(daysByYear, returnDate, overlapping), null);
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

    private static bool TryParseBusinessDate(
        string value,
        DateOnly businessToday,
        out DateOnly date)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            date = default;
            return false;
        }

        var normalized = value.Trim();
        if (DateOnly.TryParseExact(
                normalized,
                ["yyyy-MM-dd", "yyyy-M-d"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date))
        {
            return true;
        }

        if (VietnameseSlashDatePattern.IsMatch(normalized))
        {
            var slashDate = normalized.Contains('/') &&
                            normalized.Count(character => character == '/') == 1
                ? $"{normalized}/{businessToday.Year.ToString(CultureInfo.InvariantCulture)}"
                : normalized;
            return DateOnly.TryParseExact(
                slashDate,
                ["d/M/yyyy", "dd/MM/yyyy"],
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out date);
        }

        switch (normalized.ToLowerInvariant())
        {
            case "hôm nay":
            case "ngày hôm nay":
            case "today":
                date = businessToday;
                return true;
            case "mai":
            case "ngày mai":
            case "tomorrow":
                date = businessToday.AddDays(1);
                return true;
            case "mốt":
            case "ngày mốt":
            case "ngày kia":
            case "day after tomorrow":
                date = businessToday.AddDays(2);
                return true;
        }

        if (TryParseWeekdayDate(normalized, businessToday, out date))
        {
            return true;
        }

        // Hỗ trợ các cách diễn đạt có thêm từ ngữ như "ngày 3/12" hoặc
        // "bắt đầu từ ngày 03/12/2026", nhưng chỉ chấp nhận đúng một ngày.
        var extractedDates = VietnameseDateParser.ExtractDates(normalized, businessToday);
        if (extractedDates.Count == 1)
        {
            date = extractedDates[0].Date;
            return true;
        }

        date = default;
        return false;
    }

    private static bool TryParseWeekdayDate(
        string value,
        DateOnly businessToday,
        out DateOnly date)
    {
        var normalized = NormalizeLeaveTypeSearch(value);
        var endsThisWeek = normalized.Contains("het tuan nay", StringComparison.Ordinal) ||
                           normalized.Contains("cuoi tuan nay", StringComparison.Ordinal);
        var weekOffset = normalized.Contains("tuan nay", StringComparison.Ordinal)
            ? 0
            : normalized.Contains("tuan sau", StringComparison.Ordinal) ||
              normalized.Contains("tuan toi", StringComparison.Ordinal)
                ? 1
                : -1;
        if (weekOffset < 0)
        {
            date = default;
            return false;
        }

        DayOfWeek targetDay;
        if (endsThisWeek)
            targetDay = DayOfWeek.Sunday;
        else if (normalized.Contains("chu nhat", StringComparison.Ordinal))
            targetDay = DayOfWeek.Sunday;
        else if (normalized.Contains("thu bay", StringComparison.Ordinal) ||
                 normalized.Contains("thu 7", StringComparison.Ordinal))
            targetDay = DayOfWeek.Saturday;
        else if (normalized.Contains("thu sau", StringComparison.Ordinal) ||
                 normalized.Contains("thu 6", StringComparison.Ordinal))
            targetDay = DayOfWeek.Friday;
        else if (normalized.Contains("thu nam", StringComparison.Ordinal) ||
                 normalized.Contains("thu 5", StringComparison.Ordinal))
            targetDay = DayOfWeek.Thursday;
        else if (normalized.Contains("thu tu", StringComparison.Ordinal) ||
                 normalized.Contains("thu 4", StringComparison.Ordinal))
            targetDay = DayOfWeek.Wednesday;
        else if (normalized.Contains("thu ba", StringComparison.Ordinal) ||
                 normalized.Contains("thu 3", StringComparison.Ordinal))
            targetDay = DayOfWeek.Tuesday;
        else if (normalized.Contains("thu hai", StringComparison.Ordinal) ||
                 normalized.Contains("thu 2", StringComparison.Ordinal))
            targetDay = DayOfWeek.Monday;
        else
        {
            date = default;
            return false;
        }

        var daysSinceMonday = ((int)businessToday.DayOfWeek + 6) % 7;
        var daysAfterMonday = targetDay == DayOfWeek.Sunday
            ? 6
            : (int)targetDay - 1;
        date = businessToday
            .AddDays(-daysSinceMonday)
            .AddDays(weekOffset * 7 + daysAfterMonday);
        return true;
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
        var normalizedQuery = NormalizeLeaveTypeSearch(query);
        if (normalizedQuery.Length == 0)
        {
            return [];
        }

        return activeTypes
            .Where(item =>
                NormalizeLeaveTypeSearch(item.Name).Contains(normalizedQuery, StringComparison.Ordinal) ||
                NormalizeLeaveTypeSearch(item.Code).Contains(normalizedQuery, StringComparison.Ordinal) ||
                GetLeaveTypeAliases(item)
                    .Any(alias => NormalizeLeaveTypeSearch(alias).Contains(normalizedQuery, StringComparison.Ordinal)))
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

    private static string NormalizeLeaveTypeSearch(string value)
    {
        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var withoutDiacritics = new string(decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray());
        return withoutDiacritics
            .Normalize(NormalizationForm.FormC)
            .Replace('đ', 'd');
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
        bool IsPaid,
        bool DeductsBalance,
        bool IsActive);

    private sealed record AgentHoliday(DateOnly HolidayDate);

    private sealed record LeaveWindowCheck(
        Dictionary<int, decimal> WorkingDaysByYear,
        DateOnly ReturnDate,
        AgentLeaveRequest[] Overlapping);

    private sealed record AgentLeaveRequest(
        Guid Id,
        DateOnly StartDate,
        DateOnly EndDate,
        int Status);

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
