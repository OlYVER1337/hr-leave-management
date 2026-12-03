using System.Net;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentService.Tests;

public sealed class AgentDownstreamClientTests
{
    private static readonly DateTimeOffset FixedUtcNow =
        new(2026, 12, 1, 16, 30, 0, TimeSpan.Zero);
    private const string ActiveLeaveTypesJson =
        """[{"id":1,"code":"ANNUAL","name":"Nghỉ phép năm","isPaid":true,"deductsBalance":true,"isActive":true},{"id":2,"code":"SICK","name":"Nghỉ ốm","isPaid":true,"deductsBalance":true,"isActive":true},{"id":3,"code":"UNPAID","name":"Nghỉ không lương","isPaid":false,"deductsBalance":false,"isActive":true}]""";

    [Fact]
    public async Task GetMyBalancesAsync_UsesCurrentVietnameseYearWhenYearIsOmitted()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-balances/mine" => JsonResponse(
                    """[{"leaveTypeId":1,"year":2026,"entitled":12,"used":0,"pending":0,"available":12},{"leaveTypeId":1,"year":2023,"entitled":10,"used":0,"pending":0,"available":10}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyBalancesAsync(null, CancellationToken.None);

        Assert.Equal("/api/v1/leave-balances/mine?year=2026", handler.FirstPathAndQuery);
        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(2026, json.RootElement.GetProperty("year").GetInt32());
        var balances = json.RootElement.GetProperty("balances");
        Assert.Single(balances.EnumerateArray());
        Assert.Equal(2026, balances[0].GetProperty("year").GetInt32());
        Assert.Equal("Nghỉ phép năm", balances[0].GetProperty("leaveType").GetString());
        Assert.False(balances[0].TryGetProperty("leaveTypeId", out _));
    }

    [Fact]
    public async Task GetMyBalancesSummaryAsync_ReturnsHumanReadableCurrentYearBalances()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-balances/mine" => JsonResponse(
                    """[{"leaveTypeId":1,"year":2026,"entitled":15,"used":2,"pending":3,"available":10}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyBalancesSummaryAsync(null, CancellationToken.None);

        Assert.Equal("/api/v1/leave-balances/mine?year=2026", handler.FirstPathAndQuery);
        Assert.Contains("Năm 2026", result);
        Assert.Contains("Nghỉ phép năm: còn 10 ngày", result);
        Assert.Contains("được cấp 15", result);
        Assert.Contains("đã dùng 2", result);
        Assert.Contains("đang chờ 3", result);
        Assert.DoesNotContain("leaveTypeId", result, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task GetMyBalancesSummaryAsync_DistinguishesNoDataFromZeroBalance()
    {
        var handler = new TestHandler((_, _) => Task.FromResult(JsonResponse("[]")));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyBalancesSummaryAsync(2026, CancellationToken.None);

        Assert.Contains("Năm 2026", result);
        Assert.Contains("chưa có dữ liệu số dư", result);
        Assert.DoesNotContain("còn 0 ngày", result);
    }

    [Fact]
    public async Task GetMyBalancesAsync_ReturnsNoDataWhenNoBalanceRowsExist()
    {
        var handler = new TestHandler((_, _) => Task.FromResult(JsonResponse("[]")));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyBalancesAsync(2026, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("no_data", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(2026, json.RootElement.GetProperty("year").GetInt32());
        Assert.Contains("không thể kết luận số dư bằng 0", json.RootElement.GetProperty("message").GetString());
        Assert.False(json.RootElement.TryGetProperty("balances", out _));
    }

    [Fact]
    public async Task GetMyBalancesAsync_ReportsZeroAsARealBalanceWhenRowExists()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-balances/mine" => JsonResponse(
                    """[{"leaveTypeId":2,"year":2026,"entitled":0,"used":0,"pending":0,"available":0}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyBalancesAsync(2026, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(0m, json.RootElement.GetProperty("balances")[0].GetProperty("available").GetDecimal());
    }

    [Fact]
    public void GetToday_ReturnsVietnameseLocalDateAndWeekday()
    {
        var service = CreateService(CreateHttpClient(new TestHandler((_, _) =>
            Task.FromResult(JsonResponse("[]")))));

        using var json = JsonDocument.Parse(service.GetToday());

        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-12-01", json.RootElement.GetProperty("date").GetString());
        Assert.Equal("Thứ ba", json.RootElement.GetProperty("weekday").GetString());
    }

    [Fact]
    public async Task CheckMyLeaveWindowAsync_ReturnsWorkingDaysReturnDateAndOverlaps()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse(
                    """[{"id":1,"holidayDate":"2026-12-03","name":"Ngày nghỉ lễ"}]"""),
                "/api/v1/leave-requests/calendar" => JsonResponse(
                    """[{"id":"e6c1b4e1-92c5-4cc4-8b5e-e877f6bce301","startDate":"2026-12-03","endDate":"2026-12-03","status":0}]"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "ngày mai",
            workingDays: null,
            endDateText: "thứ sáu tuần này",
            cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-12-02", json.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-04", json.RootElement.GetProperty("endDate").GetString());
        Assert.Equal(2m, json.RootElement.GetProperty("workingDays").GetDecimal());
        Assert.Equal("2026-12-07", json.RootElement.GetProperty("returnDate").GetString());
        Assert.Single(json.RootElement.GetProperty("overlapping").EnumerateArray());
        Assert.Equal("Pending", json.RootElement.GetProperty("overlapping")[0].GetProperty("status").GetString());
        Assert.Contains("/api/v1/leave-requests/calendar?from=2026-12-02&to=2026-12-04", handler.LastPathAndQuery);
    }

    [Fact]
    public async Task CheckWorkingDayCalendarAsync_ReturnsOneWorkingDayForSpecificBusinessDate()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse("[]"),
                "/api/v1/leave-requests/calendar" => JsonResponse("[]"),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckWorkingDayCalendarAsync(
            "25/12/2026",
            "25/12/2026",
            CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-12-25", json.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-25", json.RootElement.GetProperty("endDate").GetString());
        Assert.Equal(1m, json.RootElement.GetProperty("workingDays").GetDecimal());
        Assert.Contains(
            "/api/v1/leave-requests/calendar?from=2026-12-25&to=2026-12-25",
            handler.LastPathAndQuery);
    }

    [Fact]
    public async Task CheckWorkingDayCalendarAsync_ReturnsHolidayAndOverlappingRequestWhenDateHasNoWorkingDays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse(
                    """[{"id":1,"holidayDate":"2026-12-24","name":"Ngày nghỉ lễ"}]"""),
                "/api/v1/leave-requests/calendar" => JsonResponse(
                    """[{"id":"e6c1b4e1-92c5-4cc4-8b5e-e877f6bce301","startDate":"2026-12-24","endDate":"2026-12-24","status":0}]"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckWorkingDayCalendarAsync(
            "24/12/2026",
            "24/12/2026",
            CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(0m, root.GetProperty("workingDays").GetDecimal());
        Assert.Equal("2026-12-24", root.GetProperty("nonWorkingDays")[0].GetProperty("date").GetString());
        Assert.Equal("HRHoliday", root.GetProperty("nonWorkingDays")[0].GetProperty("reason").GetString());
        Assert.Single(root.GetProperty("overlapping").EnumerateArray());
        Assert.Equal("Pending", root.GetProperty("overlapping")[0].GetProperty("status").GetString());
        Assert.Contains(
            "/api/v1/leave-requests/calendar?from=2026-12-24&to=2026-12-24",
            handler.LastPathAndQuery);
    }

    [Fact]
    public async Task CheckWorkingDayCalendarAsync_ReportsWeekendAsNonWorkingDayWithoutHrHoliday()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse("[]"),
                "/api/v1/leave-requests/calendar" => JsonResponse("[]"),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckWorkingDayCalendarAsync(
            "26/12/2026",
            "26/12/2026",
            CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(0m, root.GetProperty("workingDays").GetDecimal());
        Assert.Equal("Weekend", root.GetProperty("nonWorkingDays")[0].GetProperty("reason").GetString());
        Assert.Empty(root.GetProperty("overlapping").EnumerateArray());
    }

    [Fact]
    public async Task CheckWorkingDayCalendarAsync_AllowsPastDatesForCalendarLookup()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse("[]"),
                "/api/v1/leave-requests/calendar" => JsonResponse("[]"),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckWorkingDayCalendarAsync(
            "30/11",
            "30/12",
            CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-11-30", json.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-30", json.RootElement.GetProperty("endDate").GetString());
        Assert.Contains(
            "/api/v1/leave-requests/calendar?from=2026-11-30&to=2026-12-30",
            handler.LastPathAndQuery);
    }

    [Fact]
    public async Task CheckMyLeaveWindowAsync_StillRejectsDateRangeWithNoWorkingDays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse(
                    """[{"id":1,"holidayDate":"2026-12-24","name":"Ngày nghỉ lễ"}]"""),
                _ => throw new InvalidOperationException(
                    "Không được truy vấn đơn nghỉ nếu khoảng nghỉ không có ngày làm việc.")
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "24/12/2026",
            workingDays: null,
            endDateText: "24/12/2026",
            cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("no_working_days", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task CheckMyLeaveWindowAsync_StillRejectsPastDatesBeforeCreatingLeaveProposal()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi dịch vụ khi ngày bắt đầu nằm trong quá khứ."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "30/11",
            workingDays: null,
            endDateText: "1/12",
            cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("invalid_start_date", json.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_DelegatesPastDateValidationToLeaveService()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/validate" => JsonResponse(
                    """{"title":"Validation failed","detail":"Invalid request data"}""",
                    HttpStatusCode.UnprocessableEntity),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            "nghỉ phép năm", "30/11", "1/12", "Kiểm thử ngày quá khứ", CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("business_rule", json.RootElement.GetProperty("code").GetString());
        Assert.Null(handler.PendingActionBody);
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CheckMyLeaveWindowAsync_ExtractsDatesFromVietnamesePhrases()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse("[]"),
                "/api/v1/leave-requests/calendar" => JsonResponse("[]"),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "từ ngày 3/12",
            workingDays: null,
            endDateText: "đến ngày 10/12",
            cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-12-03", json.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-10", json.RootElement.GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task CheckMyLeaveWindowAsync_CalculatesEndDateFromWorkingDaysAndHolidays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/holidays" => JsonResponse(
                    """[{"id":1,"holidayDate":"2026-12-03","name":"Ngày nghỉ lễ"}]"""),
                "/api/v1/leave-requests/calendar" => JsonResponse("[]"),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "ngày mai",
            workingDays: 2,
            endDateText: null,
            cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-12-02", json.RootElement.GetProperty("startDate").GetString());
        // 03/12 là ngày lễ nên hai ngày làm việc kết thúc vào 04/12.
        Assert.Equal("2026-12-04", json.RootElement.GetProperty("endDate").GetString());
        Assert.Equal(2m, json.RootElement.GetProperty("workingDays").GetDecimal());
        Assert.Equal("2026-12-07", json.RootElement.GetProperty("returnDate").GetString());
        Assert.Contains("/api/v1/leave-requests/calendar?from=2026-12-02&to=2026-12-04", handler.LastPathAndQuery);
    }

    [Theory]
    [InlineData("ngày mai", "ngày mốt", "2026-12-02", "2026-12-03")]
    [InlineData("ngày mai", "thứ 6 tuần này", "2026-12-02", "2026-12-04")]
    [InlineData("ngày mai", "thứ sáu tuần này", "2026-12-02", "2026-12-04")]
    [InlineData("ngày mai", "hết tuần này", "2026-12-02", "2026-12-06")]
    [InlineData("ngày mai", "thứ 6 tuần sau", "2026-12-02", "2026-12-11")]
    [InlineData("ngày hôm nay", "12/12", "2026-12-01", "2026-12-12")]
    [InlineData("ngày hôm nay", "12/12/2026", "2026-12-01", "2026-12-12")]
    [InlineData("2026-12-1", "2026-12-02", "2026-12-01", "2026-12-02")]
    [InlineData("ngày 3/12", "ngày 10/12", "2026-12-03", "2026-12-10")]
    [InlineData("bắt đầu từ ngày 03/12/2026", "kết thúc ngày 10/12/2026", "2026-12-03", "2026-12-10")]
    public async Task ProposeCreateLeaveActionAsync_NormalizesRelativeAndUnpaddedDates(
        string startDate,
        string endDate,
        string expectedStart,
        string expectedEnd)
    {
        var handler = CreateProposalHandler();
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            "nghỉ không lương",
            startDate,
            endDate,
            "Kiểm thử ngày",
            CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        Assert.StartsWith("Nghỉ không lương từ ", response.RootElement.GetProperty("summary").GetString());
        Assert.DoesNotContain("Nghỉ Nghỉ", response.RootElement.GetProperty("summary").GetString(), StringComparison.Ordinal);
        Assert.Contains("ngày làm việc", response.RootElement.GetProperty("summary").GetString());
        Assert.Contains("Kiểm thử ngày", response.RootElement.GetProperty("summary").GetString());
        using var proposal = JsonDocument.Parse(handler.PendingActionBody!);
        Assert.Equal(3, proposal.RootElement.GetProperty("leaveTypeId").GetInt32());
        Assert.Equal("Nghỉ không lương", proposal.RootElement.GetProperty("leaveTypeName").GetString());
        Assert.True(proposal.RootElement.GetProperty("workingDays").GetDecimal() > 0);
        Assert.Equal(expectedStart, proposal.RootElement.GetProperty("startDate").GetString());
        Assert.Equal(expectedEnd, proposal.RootElement.GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_ResolvesSickLeaveTomorrowThroughThisFriday()
    {
        var handler = CreateProposalHandler();
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            "nghỉ ốm",
            "mai",
            "thứ 6 tuần này",
            "Bị bệnh",
            CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        var summary = response.RootElement.GetProperty("summary").GetString();
        Assert.StartsWith("Nghỉ ốm từ ", summary);
        Assert.DoesNotContain("Nghỉ Nghỉ", summary, StringComparison.Ordinal);
        Assert.Contains("2026-12-02", summary);
        Assert.Contains("2026-12-04", summary);
        Assert.Contains("3 ngày làm việc", summary);
        Assert.Contains("Bị bệnh", summary);
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestedPathAndQueries, path =>
            path.StartsWith("/api/v1/holidays", StringComparison.Ordinal) ||
            path.StartsWith("/api/v1/leave-balances", StringComparison.Ordinal) ||
            path.StartsWith("/api/v1/leave-requests/calendar", StringComparison.Ordinal));
        using var validation = JsonDocument.Parse(handler.LeaveValidationBody!);
        Assert.Equal(2, validation.RootElement.GetProperty("leaveTypeId").GetInt32());
        Assert.Equal("2026-12-02", validation.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-04", validation.RootElement.GetProperty("endDate").GetString());
        Assert.Equal("Bị bệnh", validation.RootElement.GetProperty("reason").GetString());

        using var proposal = JsonDocument.Parse(handler.PendingActionBody!);
        Assert.Equal("2026-12-02", proposal.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-04", proposal.RootElement.GetProperty("endDate").GetString());
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_StopsWhenLeaveServiceValidationFindsConflict()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/validate" => JsonResponse(
                    """{"title":"Conflict","detail":"The requested dates overlap another leave request."}""",
                    HttpStatusCode.Conflict),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            "phép năm", "2026-12-02", "2026-12-10", "Nghỉ phép", CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("conflict", json.RootElement.GetProperty("code").GetString());
        Assert.Null(handler.PendingActionBody);
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestedPathAndQueries, path =>
            path.StartsWith("/api/v1/holidays", StringComparison.Ordinal) ||
            path.StartsWith("/api/v1/leave-balances", StringComparison.Ordinal) ||
            path.StartsWith("/api/v1/leave-requests/calendar", StringComparison.Ordinal));
    }

    private static TestHandler CreateProposalHandler()
    {
        var actionId = Guid.Parse("a845302a-4822-4c8b-9a52-df3f95f1709c");
        return new TestHandler(async (request, cancellationToken) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/v1/leave-types":
                    return JsonResponse(ActiveLeaveTypesJson);
                case "/api/v1/leave-requests/validate":
                    return JsonResponse("""{"workingDays":3}""");
                case "/api/v1/agent-actions":
                    return JsonResponse(
                        $$"""{"id":"{{actionId}}","actionType":"LEAVE_CREATE","summary":"Test proposal","status":"Pending","expiresAtUtc":"2026-12-01T10:00:00Z"}""",
                        HttpStatusCode.Created);
                default:
                    return JsonResponse("{}", HttpStatusCode.NotFound);
            }
        });
    }

    private static AgentDownstreamClient CreateService(HttpClient httpClient)
    {
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext()
        };
        accessor.HttpContext.Request.Headers.Authorization = "Bearer test-agent-token";
        return new AgentDownstreamClient(
            accessor,
            new RecordingHttpClientFactory(httpClient),
            new FixedTimeProvider(FixedUtcNow),
            NullLogger<AgentDownstreamClient>.Instance);
    }

    private static HttpClient CreateHttpClient(TestHandler handler) => new(handler)
    {
        BaseAddress = new Uri("http://services.test")
    };

    private static HttpResponseMessage JsonResponse(
        string json,
        HttpStatusCode statusCode = HttpStatusCode.OK) =>
        new(statusCode)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        };

    private sealed class RecordingHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class TestHandler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        public string? LastPathAndQuery { get; private set; }

        public string? FirstPathAndQuery { get; private set; }

        public string? PendingActionBody { get; private set; }

        public string? LeaveValidationBody { get; private set; }

        public List<string> RequestedPathAndQueries { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastPathAndQuery = request.RequestUri?.PathAndQuery;
            FirstPathAndQuery ??= LastPathAndQuery;
            if (LastPathAndQuery is not null)
                RequestedPathAndQueries.Add(LastPathAndQuery);
            if (request.RequestUri?.AbsolutePath == "/api/v1/leave-requests/validate" &&
                request.Method == HttpMethod.Post)
            {
                LeaveValidationBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            }
            if (request.RequestUri?.AbsolutePath == "/api/v1/agent-actions" &&
                request.Method == HttpMethod.Post)
            {
                PendingActionBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            }

            return await send(request, cancellationToken);
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
