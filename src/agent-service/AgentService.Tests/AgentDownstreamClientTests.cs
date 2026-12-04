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
    public async Task GetMyLeaveRequestsAsync_ReturnsOnlyOwnRequestDetailsAndNormalizesStatus()
    {
        const string requestId = "cbff2e26-cc55-43ce-83a9-bf3ea52d81b6";
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-requests/mine" => JsonResponse(
                    $$"""[{"id":"{{requestId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0,"createdAtUtc":"2026-12-01T10:00:00Z"}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyLeaveRequestsAsync(
            "pending", 5, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(1, root.GetProperty("returnedCount").GetInt32());
        var item = root.GetProperty("requests")[0];
        Assert.Equal(requestId, item.GetProperty("id").GetString());
        Assert.Equal("Nghỉ ốm", item.GetProperty("leaveType").GetString());
        Assert.Equal("2026-12-07", item.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-08", item.GetProperty("endDate").GetString());
        Assert.Equal(2m, item.GetProperty("workingDays").GetDecimal());
        Assert.Equal("Bị bệnh", item.GetProperty("reason").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.Equal("/api/v1/leave-requests/mine?page=1&pageSize=5&status=Pending", handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task GetMyLeaveRequestsAsync_RejectsInvalidStatusAndLimitWithoutCallingServices()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi dịch vụ khi trạng thái hoặc số lượng đơn không hợp lệ."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var invalidStatus = JsonDocument.Parse(
            await service.GetMyLeaveRequestsAsync("Đang chờ", 10, CancellationToken.None));
        Assert.Equal("invalid_status", invalidStatus.RootElement.GetProperty("code").GetString());

        using var invalidLimit = JsonDocument.Parse(
            await service.GetMyLeaveRequestsAsync(null, 21, CancellationToken.None));
        Assert.Equal("invalid_limit", invalidLimit.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeCancelLeaveRequestAsync_PreparesConfirmationOnlyForOwnPendingRequest()
    {
        var leaveRequestId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var handler = new TestHandler(async (request, cancellationToken) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case var requestPath when requestPath == $"/api/v1/leave-requests/{leaveRequestId:D}":
                    Assert.Equal(HttpMethod.Get, request.Method);
                    return JsonResponse(
                        $$"""{"id":"{{leaveRequestId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0}""");
                case "/api/v1/leave-types/2":
                    return JsonResponse(
                        """{"id":2,"code":"SICK","name":"Nghỉ ốm","isActive":true}""");
                case "/api/v1/agent-actions/cancel-leave":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    using (var body = JsonDocument.Parse(
                               await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        Assert.Equal(leaveRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                        Assert.Equal("Đổi kế hoạch", body.RootElement.GetProperty("note").GetString());
                    }
                    return JsonResponse(
                        $$"""{"id":"{{actionId}}","actionType":"LEAVE_CANCEL","summary":"Hủy đơn nghỉ ốm","status":"Pending","expiresAtUtc":"2026-12-01T10:00:00Z"}""",
                        HttpStatusCode.Created);
                default:
                    return JsonResponse("{}", HttpStatusCode.NotFound);
            }
        });
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCancelLeaveRequestAsync(
            leaveRequestId.ToString(),
            "Đổi kế hoạch",
            CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        Assert.Equal("LEAVE_CANCEL", response.RootElement.GetProperty("actionType").GetString());
        Assert.Equal(actionId, response.RootElement.GetProperty("id").GetGuid());
        Assert.Contains("Hủy đơn nghỉ ốm", response.RootElement.GetProperty("summary").GetString());
        Assert.Equal(
            new[]
            {
                $"/api/v1/leave-requests/{leaveRequestId:D}",
                "/api/v1/leave-types/2?authoritative=true",
                "/api/v1/agent-actions/cancel-leave"
            },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeCancelLeaveRequestAsync_RejectsNonPendingRequestWithoutCreatingAction()
    {
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}"
                ? JsonResponse(
                    $$"""{"id":"{{leaveRequestId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":1}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var result = JsonDocument.Parse(await service.ProposeCancelLeaveRequestAsync(
            leaveRequestId.ToString(), null, CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("leave_request_not_pending", result.RootElement.GetProperty("code").GetString());
        Assert.Single(handler.RequestedPathAndQueries);
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/agent-actions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProposeCancelLeaveRequestAsync_PreservesStructuredErrorWhenDetailsLookupFails()
    {
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((_, _) => Task.FromResult(
            JsonResponse("""{"title":"Forbidden","status":403}""", HttpStatusCode.Forbidden)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var result = JsonDocument.Parse(await service.ProposeCancelLeaveRequestAsync(
            leaveRequestId.ToString(), null, CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("forbidden", result.RootElement.GetProperty("code").GetString());
        Assert.Single(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeCancelLeaveRequestAsync_PreservesStructuredErrorWhenLeaveTypeLookupFails()
    {
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}"
                ? JsonResponse(JsonSerializer.Serialize(new
                {
                    id = leaveRequestId,
                    leaveTypeId = 2,
                    startDate = new DateOnly(2026, 12, 7),
                    endDate = new DateOnly(2026, 12, 8),
                    totalDays = 2,
                    reason = "Bị bệnh",
                    status = 0
                }))
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var result = JsonDocument.Parse(await service.ProposeCancelLeaveRequestAsync(
            leaveRequestId.ToString(), null, CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("not_found", result.RootElement.GetProperty("code").GetString());
        Assert.Equal(2, handler.RequestedPathAndQueries.Count);
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/agent-actions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetMyBalancesSummaryAsync_ReturnsHumanReadableCurrentYearBalances()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-balances/mine" => JsonResponse(
                    """[{"leaveTypeId":1,"year":2026,"entitled":15,"used":2,"pending":3,"available":10},{"leaveTypeId":1,"year":2023,"entitled":10,"used":0,"pending":0,"available":10}]"""),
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
        Assert.DoesNotContain("2023", result);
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
    public async Task GetMyBalancesSummaryAsync_ReportsZeroAsARealBalanceWhenRowExists()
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

        var result = await service.GetMyBalancesSummaryAsync(2026, CancellationToken.None);

        Assert.Contains("Nghỉ ốm: còn 0 ngày", result);
        Assert.Contains("được cấp 0", result);
    }

    [Fact]
    public async Task GetMyBalancesSummaryAsync_ResolvesInactiveLeaveTypeForExistingBalance()
    {
        const string activeLeaveTypes =
            """[{"id":1,"code":"ANNUAL","name":"Nghỉ phép năm","isPaid":true,"deductsBalance":true,"isActive":true},{"id":3,"code":"UNPAID","name":"Nghỉ không lương","isPaid":false,"deductsBalance":false,"isActive":true}]""";
        const string inactiveSickLeaveType =
            """{"id":2,"code":"SICK","name":"Nghỉ ốm","isPaid":true,"deductsBalance":true,"isActive":false}""";

        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-balances/mine" => JsonResponse(
                    """[{"leaveTypeId":2,"year":2026,"entitled":10,"used":0,"pending":6,"available":4}]"""),
                "/api/v1/leave-types" => JsonResponse(activeLeaveTypes),
                "/api/v1/leave-types/2" => JsonResponse(inactiveSickLeaveType),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetMyBalancesSummaryAsync(2026, CancellationToken.None);

        Assert.Contains("Nghỉ ốm: còn 4 ngày", result);
        Assert.Contains("được cấp 10", result);
        Assert.Contains("đang chờ 6", result);
        Assert.Contains("/api/v1/leave-types/2?authoritative=true", handler.RequestedPathAndQueries);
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
    public async Task CheckMyLeaveWindowAsync_DelegatesWindowCheckToLeaveService()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"startDate":"2026-12-02","endDate":"2026-12-04","workingDays":2,"workingDaysByYear":{"2026":2},"returnDate":"2026-12-07","nonWorkingDays":[{"date":"2026-12-03","reason":"HRHoliday"}],"overlapping":[{"startDate":"2026-12-02","endDate":"2026-12-02","status":"Pending"}]}"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "2026-12-02", workingDays: 2, endDateText: null, cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal("2026-12-02", root.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-04", root.GetProperty("endDate").GetString());
        Assert.Equal(2m, root.GetProperty("workingDays").GetDecimal());
        Assert.Equal("2026-12-07", root.GetProperty("returnDate").GetString());
        Assert.Equal("HRHoliday", root.GetProperty("nonWorkingDays")[0].GetProperty("reason").GetString());
        Assert.Equal("Pending", root.GetProperty("overlapping")[0].GetProperty("status").GetString());

        using var body = JsonDocument.Parse(handler.LeaveWindowCheckBody!);
        Assert.Equal("2026-12-02", body.RootElement.GetProperty("startDate").GetString());
        Assert.Equal(2, body.RootElement.GetProperty("workingDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("endDate").ValueKind);
        Assert.False(body.RootElement.GetProperty("allowPastDates").GetBoolean());
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/check-window", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/holidays", StringComparison.Ordinal) ||
                    path.StartsWith("/api/v1/leave-requests/calendar", StringComparison.Ordinal));
    }

    [Fact]
    public async Task CheckWorkingDayCalendarAsync_DelegatesPastDateWindowToLeaveService()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"startDate":"2026-11-30","endDate":"2026-12-30","workingDays":22,"workingDaysByYear":{"2026":22},"returnDate":"2026-12-31","nonWorkingDays":[],"overlapping":[]}"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckWorkingDayCalendarAsync(
            "2026-11-30", "2026-12-30", CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("2026-11-30", json.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-30", json.RootElement.GetProperty("endDate").GetString());

        using var body = JsonDocument.Parse(handler.LeaveWindowCheckBody!);
        Assert.Equal("2026-11-30", body.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-30", body.RootElement.GetProperty("endDate").GetString());
        Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("workingDays").ValueKind);
        Assert.True(body.RootElement.GetProperty("allowPastDates").GetBoolean());
        Assert.Single(handler.RequestedPathAndQueries);
        Assert.StartsWith("/api/v1/leave-requests/check-window", handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task CheckMyLeaveWindowAsync_RejectsNonIsoDateBeforeCallingLeaveService()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi Leave Service khi Agent nhận ngày chưa chuẩn hóa."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.CheckMyLeaveWindowAsync(
            "ngày mai", workingDays: null, endDateText: "2026-12-04", cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("invalid_start_date", json.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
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
            leaveTypeCode: "ANNUAL", startDateText: "2026-11-30", workingDays: null,
            endDateText: "2026-12-01", reason: "Kiểm thử ngày quá khứ", cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("invalid_leave_request", json.RootElement.GetProperty("code").GetString());
        Assert.Null(handler.PendingActionBody);
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized, """{"title":"Unauthorized"}""", "unauthorized")]
    [InlineData(HttpStatusCode.Forbidden, """{"title":"Forbidden"}""", "forbidden")]
    [InlineData(HttpStatusCode.Forbidden, """{"title":"business_rule"}""", "forbidden")]
    [InlineData(HttpStatusCode.Conflict, """{"title":"leave_request_overlap"}""", "leave_request_overlap")]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"title":"business_rule"}""", "business_rule")]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"title":"no_policy_for_year"}""", "no_policy_for_year")]
    [InlineData(HttpStatusCode.UnprocessableEntity, """{"title":"Validation failed"}""", "invalid_leave_request")]
    public async Task ProposeCreateLeaveActionAsync_MapsProblemDetailsToSpecificErrorCodes(
        HttpStatusCode statusCode, string problem, string expectedCode)
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/validate" => JsonResponse(problem, statusCode),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "ANNUAL", startDateText: "2026-12-04", workingDays: null,
            endDateText: "2026-12-10", reason: "Kiểm thử mã lỗi", cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(expectedCode, json.RootElement.GetProperty("code").GetString());
        Assert.Null(handler.PendingActionBody);
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_RequiresIsoDatesBeforeCallingServices()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi dịch vụ khi ngày chưa được chuẩn hóa."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "SICK", startDateText: "mai", workingDays: null,
            endDateText: "2026-12-04", reason: "Bị bệnh", cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("invalid_request", json.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_UsesIsoDatesAndResolvesSickLeave()
    {
        var handler = CreateProposalHandler();
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "SICK",
            startDateText: "2026-12-02",
            workingDays: null,
            endDateText: "2026-12-04",
            reason: "Bị bệnh",
            cancellationToken: CancellationToken.None);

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

    [Theory]
    [InlineData(null, null)]
    [InlineData(2, "2026-12-04")]
    public async Task ProposeCreateLeaveActionAsync_RequiresExactlyOneDurationOrEndDate(
        int? workingDays,
        string? endDateText)
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không gọi dịch vụ khi thiếu hoặc truyền đồng thời thời lượng và ngày kết thúc."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "SICK",
            startDateText: "2026-12-02",
            workingDays: workingDays,
            endDateText: endDateText,
            reason: "Bị bệnh",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("invalid_request", response.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_ResolvesEndDateFromWorkingDays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"status":"ok","startDate":"2026-12-02","endDate":"2026-12-04","workingDays":2,"workingDaysByYear":{"2026":2},"returnDate":"2026-12-07","nonWorkingDays":[],"overlapping":[]}"""),
                "/api/v1/leave-requests/validate" => JsonResponse("""{"workingDays":2}"""),
                "/api/v1/agent-actions" => JsonResponse(
                    """{"id":"a845302a-4822-4c8b-9a52-df3f95f1709c","actionType":"LEAVE_CREATE","summary":"Test proposal","status":"Pending","expiresAtUtc":"2026-12-01T10:00:00Z"}""",
                    HttpStatusCode.Created),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            "SICK",
            "2026-12-02",
            workingDays: 2,
            endDateText: null,
            reason: "Bị bệnh",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        Assert.Contains("2026-12-04", response.RootElement.GetProperty("summary").GetString());
        using var windowCheck = JsonDocument.Parse(handler.LeaveWindowCheckBody!);
        Assert.Equal(2, windowCheck.RootElement.GetProperty("workingDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, windowCheck.RootElement.GetProperty("endDate").ValueKind);
        using var validation = JsonDocument.Parse(handler.LeaveValidationBody!);
        Assert.Equal("2026-12-04", validation.RootElement.GetProperty("endDate").GetString());
        Assert.NotNull(handler.PendingActionBody);
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_ReturnsOverlapBeforeCreatingPendingActionWhenUsingWorkingDays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"status":"ok","startDate":"2026-12-02","endDate":"2026-12-04","workingDays":2,"workingDaysByYear":{"2026":2},"returnDate":"2026-12-07","nonWorkingDays":[],"overlapping":[{"startDate":"2026-12-03","endDate":"2026-12-04","status":"Pending"}]}"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            "SICK",
            "2026-12-02",
            workingDays: 2,
            endDateText: null,
            reason: "Bị bệnh",
            CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("ok", response.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, response.RootElement.GetProperty("overlapping").GetArrayLength());
        Assert.Null(handler.LeaveValidationBody);
        Assert.Null(handler.PendingActionBody);
    }

    [Theory]
    [InlineData("ANNUAL", 1)]
    [InlineData("SICK", 2)]
    [InlineData("UNPAID", 3)]
    public async Task ProposeCreateLeaveActionAsync_ResolvesCanonicalLeaveTypeCodes(
        string leaveTypeCode,
        int expectedLeaveTypeId)
    {
        var handler = CreateProposalHandler();
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: leaveTypeCode,
            startDateText: "2026-12-02",
            workingDays: null,
            endDateText: "2026-12-04",
            reason: "Kiểm thử mã loại nghỉ",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        using var validation = JsonDocument.Parse(handler.LeaveValidationBody!);
        Assert.Equal(expectedLeaveTypeId, validation.RootElement.GetProperty("leaveTypeId").GetInt32());
    }

    [Theory]
    [InlineData("Nghỉ ốm")]
    [InlineData("ốm đau")]
    [InlineData("phép thường niên")]
    public async Task ProposeCreateLeaveActionAsync_RejectsDisplayNamesAndAliases(
        string leaveTypeCode)
    {
        var handler = CreateProposalHandler();
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: leaveTypeCode,
            startDateText: "2026-12-02",
            workingDays: null,
            endDateText: "2026-12-04",
            reason: "Kiểm thử mã không hợp lệ",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("leave_type_not_found", response.RootElement.GetProperty("code").GetString());
        Assert.Null(handler.LeaveValidationBody);
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_StopsWhenLeaveServiceValidationFindsOverlap()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/validate" => JsonResponse(
                    """{"title":"leave_request_overlap","detail":"The requested dates overlap another pending or approved leave request."}""",
                    HttpStatusCode.Conflict),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "ANNUAL", startDateText: "2026-12-02", workingDays: null,
            endDateText: "2026-12-10", reason: "Nghỉ phép", cancellationToken: CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("error", json.RootElement.GetProperty("status").GetString());
        Assert.Equal("leave_request_overlap", json.RootElement.GetProperty("code").GetString());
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

        public string? LeaveWindowCheckBody { get; private set; }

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
            if (request.RequestUri?.AbsolutePath == "/api/v1/leave-requests/check-window" &&
                request.Method == HttpMethod.Post)
            {
                LeaveWindowCheckBody = await request.Content!.ReadAsStringAsync(cancellationToken);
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
