using System.Net;
using System.Security.Claims;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentService.Tests;

public sealed class AgentDownstreamClientTests
{
    [Fact]
    public async Task SearchEmployeeInformationAsync_ErrorEnvelopeContainsStableFields()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "HTTP should not be called for an invalid employee query."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var result = JsonDocument.Parse(await service.SearchEmployeeInformationAsync(
            " ",
            CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("invalid_employee_query", result.RootElement.GetProperty("code").GetString());
        Assert.False(string.IsNullOrWhiteSpace(
            result.RootElement.GetProperty("message").GetString()));
        Assert.False(result.RootElement.GetProperty("retryable").GetBoolean());
    }

    [Fact]
    public async Task ListManagedEmployeesAsync_ReturnsDirectReportsInTeamScope()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees"
                ? JsonResponse(
                    """[{"id":"11111111-1111-1111-1111-111111111111","code":"Employee001","fullName":"Nguyen Van B","email":"examble01@gmail.com","role":"Employee","hireDate":"2026-12-01","isActive":true,"departmentId":1,"departmentName":"Demo","managerId":"22222222-2222-2222-2222-222222222222","managerName":"Nguyen Van A"}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["Team"]}]""");

        using var result = JsonDocument.Parse(await service.ListManagedEmployeesAsync(
            20,
            null,
            null,
            null,
            1,
            CancellationToken.None));

        Assert.Equal("ok", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("Team", result.RootElement.GetProperty("scope").GetString());
        Assert.True(result.RootElement.GetProperty("directReportsOnly").GetBoolean());
        Assert.Equal(1, result.RootElement.GetProperty("returnedCount").GetInt32());
        Assert.Equal("Employee001", result.RootElement.GetProperty("employees")[0].GetProperty("code").GetString());
        Assert.Equal(
            "/api/v1/employees?page=1&pageSize=20&sortBy=fullName&sortDirection=asc&directReportsOnly=true",
            handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task ListManagedEmployeesAsync_ReturnsAllEmployeesInHrAllScope()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees"
                ? JsonResponse(
                    """[{"id":"11111111-1111-1111-1111-111111111111","code":"Employee001","fullName":"Nguyen Van B","email":"examble01@gmail.com","role":"Employee","hireDate":"2026-12-01","isActive":true,"departmentId":1,"departmentName":"Demo","managerId":"22222222-2222-2222-2222-222222222222","managerName":"Nguyen Van A"},{"id":"33333333-3333-3333-3333-333333333333","code":"Manager001","fullName":"Nguyen Van A","email":"examble@gmail.com","role":"Manager","hireDate":"2026-12-01","isActive":true,"departmentId":1,"departmentName":"Demo","managerId":null,"managerName":null}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.ListManagedEmployeesAsync(
            20,
            null,
            null,
            null,
            1,
            CancellationToken.None));

        Assert.Equal("ok", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("All", result.RootElement.GetProperty("scope").GetString());
        Assert.False(result.RootElement.GetProperty("directReportsOnly").GetBoolean());
        Assert.Equal(2, result.RootElement.GetProperty("returnedCount").GetInt32());
        Assert.DoesNotContain(
            "directReportsOnly=true",
            handler.FirstPathAndQuery,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task ListManagedEmployeesAsync_RejectsLimitAbove20AndInvalidPage()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "HTTP should not be called for invalid paging."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var tooLarge = JsonDocument.Parse(await service.ListManagedEmployeesAsync(
            21, null, null, null, 1, CancellationToken.None));
        using var badPage = JsonDocument.Parse(await service.ListManagedEmployeesAsync(
            10, null, null, null, 0, CancellationToken.None));

        Assert.Equal("invalid_limit", tooLarge.RootElement.GetProperty("code").GetString());
        Assert.Equal("invalid_page", badPage.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task ListManagedEmployeesAsync_PassesPageAndReportsMoreFromTotalCount()
    {
        var handler = new TestHandler((_, _) =>
        {
            var response = JsonResponse(
                """[{"id":"11111111-1111-1111-1111-111111111111","code":"E001","fullName":"Nguyen Van B","role":"Employee"}]""");
            response.Headers.Add("X-Total-Count", "25");
            return Task.FromResult(response);
        });
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.ListManagedEmployeesAsync(
            10, null, null, null, 2, CancellationToken.None));

        Assert.Equal(2, result.RootElement.GetProperty("page").GetInt32());
        Assert.Equal(25, result.RootElement.GetProperty("totalCount").GetInt32());
        Assert.True(result.RootElement.GetProperty("mayHaveMore").GetBoolean());
        Assert.Contains("page=2&pageSize=10", handler.FirstPathAndQuery, StringComparison.Ordinal);
    }

    private static readonly DateTimeOffset FixedUtcNow =
        new(2026, 12, 1, 16, 30, 0, TimeSpan.Zero);
    private const string ActiveLeaveTypesJson =
        """[{"id":1,"code":"ANNUAL","name":"Nghỉ phép năm","isPaid":true,"deductsBalance":true,"isActive":true},{"id":2,"code":"SICK","name":"Nghỉ ốm","isPaid":true,"deductsBalance":true,"isActive":true},{"id":3,"code":"UNPAID","name":"Nghỉ không lương","isPaid":false,"deductsBalance":false,"isActive":true}]""";

    [Fact]
    public async Task SearchEmployeeInformationAsync_ReturnsWorkProfileWithinTeamScope()
    {
        var employeeId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees"
                ? JsonResponse($$"""[{"id":"{{employeeId}}","code":"E001","fullName":"Nguyễn Văn An","email":"an@example.test","role":"Employee","hireDate":"2024-03-01","isActive":true,"departmentId":2,"departmentName":"Kỹ thuật","managerId":null,"managerName":"Trần Quản lý"}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["Team"]}]""");

        using var result = JsonDocument.Parse(await service.SearchEmployeeInformationAsync(
            "Nguyễn Văn An", CancellationToken.None));

        Assert.Equal("ok", result.RootElement.GetProperty("status").GetString());
        var employee = result.RootElement.GetProperty("employee");
        Assert.Equal("E001", employee.GetProperty("code").GetString());
        Assert.Equal("Nguyễn Văn An", employee.GetProperty("fullName").GetString());
        Assert.Equal("Kỹ thuật", employee.GetProperty("departmentName").GetString());
        Assert.Equal("Trần Quản lý", employee.GetProperty("managerName").GetString());
        Assert.Equal("/api/v1/employees?page=1&pageSize=100&search=Nguy%E1%BB%85n%20V%C4%83n%20An&sortBy=fullName&sortDirection=asc",
            handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task SearchEmployeeInformationAsync_RequiresTeamOrAllScopeBeforeCallingHr()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi HR khi chỉ có scope Self."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["Self"]}]""");

        using var result = JsonDocument.Parse(await service.SearchEmployeeInformationAsync(
            "Nguyễn Văn An", CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("forbidden", result.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task SearchEmployeeInformationAsync_ReturnsAmbiguousCandidatesInsteadOfSelectingFirst()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees"
                ? JsonResponse($$"""[{"id":"{{firstId}}","code":"E001","fullName":"Nguyễn Văn An"},{"id":"{{secondId}}","code":"E002","fullName":"Nguyễn Văn An"}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.SearchEmployeeInformationAsync(
            "Nguyễn Văn An", CancellationToken.None));

        Assert.Equal("ambiguous", result.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, result.RootElement.GetProperty("candidates").GetArrayLength());
    }

    [Theory]
    [InlineData("Team", "Team")]
    [InlineData("All", "All")]
    public async Task GetEmployeeSummaryAsync_UsesExistingHrOverviewAndReturnsScopedCounts(
        string grantedScope,
        string expectedScope)
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees/overview"
                ? JsonResponse("""{"items":[],"totalCount":1,"summary":{"total":8,"active":6,"managers":2}}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: $$"""[{"p":"employees.read","s":["{{grantedScope}}"]}]""");

        using var result = JsonDocument.Parse(await service.GetEmployeeSummaryAsync(null, null, null, false, CancellationToken.None));

        var root = result.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(expectedScope, root.GetProperty("scope").GetString());
        Assert.Equal(8, root.GetProperty("total").GetInt32());
        Assert.Equal(6, root.GetProperty("active").GetInt32());
        Assert.Equal(2, root.GetProperty("inactive").GetInt32());
        Assert.Equal(2, root.GetProperty("activeManagers").GetInt32());
        Assert.Equal("/api/v1/employees/overview?page=1&pageSize=1", handler.FirstPathAndQuery);
        Assert.Single(handler.RequestedPathAndQueries);
    }


    [Fact]
    public async Task GetEmployeeSummaryAsync_FiltersByDepartmentUsingScopedDepartmentSummary()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees/department-summary"
                ? JsonResponse("""{"scope":"All","departments":[{"departmentName":"HR","employeeCount":7},{"departmentName":"IT","employeeCount":0}]}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.GetEmployeeSummaryAsync(
            "Phòng HR", null, null, false, CancellationToken.None));

        var root = result.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("filtered").GetBoolean());
        Assert.Equal("HR", root.GetProperty("departmentName").GetString());
        Assert.Equal(7, root.GetProperty("count").GetInt32());
        Assert.Equal(
            new[] { "/api/v1/employees/department-summary" },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetEmployeeSummaryAsync_GroupsAllDepartmentsAndKeepsZeroCounts()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees/department-summary"
                ? JsonResponse("""{"scope":"All","departments":[{"departmentName":"HR","employeeCount":3},{"departmentName":"IT","employeeCount":0}]}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.GetEmployeeSummaryAsync(
            null, null, null, true, CancellationToken.None));

        var root = result.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.True(root.GetProperty("groupedByDepartment").GetBoolean());
        Assert.Equal(2, root.GetProperty("departments").GetArrayLength());
        Assert.Equal(0, root.GetProperty("departments")[1].GetProperty("count").GetInt32());
        Assert.Equal("/api/v1/employees/department-summary", handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task GetEmployeeSummaryAsync_ReturnsNotFoundWhenDepartmentDoesNotExist()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees/department-summary"
                ? JsonResponse("""{"scope":"All","departments":[{"departmentName":"IT","employeeCount":4}]}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.GetEmployeeSummaryAsync(
            "HR", null, null, false, CancellationToken.None));

        Assert.Equal("department_not_found", result.RootElement.GetProperty("code").GetString());
        Assert.Single(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetEmployeeSummaryAsync_PreservesDownstreamErrorsAsStructuredPayloads()
    {
        var handler = new TestHandler((_, _) => Task.FromResult(
            JsonResponse("""{"title":"Forbidden"}""", HttpStatusCode.Forbidden)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.GetEmployeeSummaryAsync(null, null, null, false, CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("forbidden", result.RootElement.GetProperty("code").GetString());
        Assert.Equal("/api/v1/employees/overview?page=1&pageSize=1", handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task GetEmployeeSummaryAsync_RejectsSelfOnlyScopeBeforeCallingHr()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi HR khi chỉ có scope Self."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"employees.read","s":["Self"]}]""");

        using var result = JsonDocument.Parse(await service.GetEmployeeSummaryAsync(null, null, null, false, CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("employee_summary_scope_required", result.RootElement.GetProperty("code").GetString());
        Assert.Contains("phạm vi Team hoặc All", result.RootElement.GetProperty("message").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetLeaveRequestSummaryAsync_ReturnsCountsAndEffectiveScopes()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/leave-requests/summary"
                ? JsonResponse("""{"pending":2,"approved":5,"total":11,"pendingEmployeeCount":1,"approvedEmployeeCount":4,"rejectedEmployeeCount":2,"cancelledEmployeeCount":3,"totalEmployeeCount":8,"rejected":6,"cancelled":7}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"leaves.read","s":["All"]},{"p":"leaves.decide","s":["All"]}]""");

        var result = await service.GetLeaveRequestSummaryAsync(null, null, null, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(11, root.GetProperty("total").GetInt32());
        Assert.Equal(2, root.GetProperty("pending").GetInt32());
        Assert.Equal(5, root.GetProperty("approved").GetInt32());
        Assert.Equal(6, root.GetProperty("rejected").GetInt32());
        Assert.Equal(7, root.GetProperty("cancelled").GetInt32());

        var requestStatusCounts = root.GetProperty("requestStatusCounts");
        Assert.Equal(4, requestStatusCounts.GetArrayLength());
        Assert.Equal(new[] { "Pending", "Approved", "Rejected", "Cancelled" },
            requestStatusCounts.EnumerateArray()
                .Select(item => item.GetProperty("status").GetString()).ToArray());
        Assert.Equal(new[] { "đang chờ duyệt", "đã duyệt", "đã từ chối", "đã hủy" },
            requestStatusCounts.EnumerateArray()
                .Select(item => item.GetProperty("label").GetString()).ToArray());
        Assert.Equal(new[] { 2, 5, 6, 7 },
            requestStatusCounts.EnumerateArray()
                .Select(item => item.GetProperty("count").GetInt32()).ToArray());

        var employeeStatusCounts = root.GetProperty("employeeStatusCounts");
        Assert.Equal(4, employeeStatusCounts.GetArrayLength());
        Assert.Equal(new[] { 1, 4, 2, 3 },
            employeeStatusCounts.EnumerateArray()
                .Select(item => item.GetProperty("count").GetInt32()).ToArray());
        Assert.Equal(1, root.GetProperty("pendingEmployeeCount").GetInt32());
        Assert.Equal(4, root.GetProperty("approvedEmployeeCount").GetInt32());
        Assert.Equal(2, root.GetProperty("rejectedEmployeeCount").GetInt32());
        Assert.Equal(3, root.GetProperty("cancelledEmployeeCount").GetInt32());
        Assert.Equal(8, root.GetProperty("totalEmployeeCount").GetInt32());
        Assert.Equal("All", root.GetProperty("readScope").GetString());
        Assert.Equal("All", root.GetProperty("decisionScope").GetString());
        Assert.Equal("/api/v1/leave-requests/summary", handler.FirstPathAndQuery);
    }


    [Fact]
    public async Task GetLeaveRequestSummaryAsync_PassesLeaveDateRangeToSummaryEndpoint()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/leave-requests/summary"
                ? JsonResponse("""{"pending":2,"approved":5,"total":11}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"leaves.read","s":["All"]},{"p":"leaves.decide","s":["All"]}]""");

        var result = await service.GetLeaveRequestSummaryAsync(
            "2026-12-09", "2026-12-20", null, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("2026-12-09", root.GetProperty("fromDate").GetString());
        Assert.Equal("2026-12-20", root.GetProperty("toDate").GetString());
        Assert.Equal("leave_period_overlap", root.GetProperty("dateBasis").GetString());
        Assert.Equal("/api/v1/leave-requests/summary?from=2026-12-09&to=2026-12-20", handler.FirstPathAndQuery);
    }


    [Fact]
    public async Task GetLeaveRequestSummaryAsync_PreservesDownstreamErrorsAsStructuredPayloads()
    {
        var handler = new TestHandler((_, _) => Task.FromResult(
            JsonResponse("""{"title":"Forbidden"}""", HttpStatusCode.Forbidden)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"leaves.read","s":["All"]},{"p":"leaves.decide","s":["All"]}]""");

        using var result = JsonDocument.Parse(await service.GetLeaveRequestSummaryAsync(
            "2026-12-09", "2026-12-20", null, CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("forbidden", result.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public async Task GetLeaveRequestSummaryAsync_PassesStatusFilterWithDateRange()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/leave-requests/summary"
                ? JsonResponse("""{"pending":0,"approved":0,"total":2}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(
            httpClient,
            permissionJson: """[{"p":"leaves.read","s":["All"]},{"p":"leaves.decide","s":["All"]}]""");

        var result = await service.GetLeaveRequestSummaryAsync(
            "2026-12-09", "2026-12-20", "đã hủy", CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("Cancelled", json.RootElement.GetProperty("statusFilter").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("total").GetInt32());
        Assert.Equal(
            "/api/v1/leave-requests/summary?from=2026-12-09&to=2026-12-20&status=Cancelled",
            handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task GetLeaveRequestSummaryAsync_RejectsUnknownStatusBeforeCallingLeaveService()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi Leave Service với trạng thái không hợp lệ."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var result = JsonDocument.Parse(await service.GetLeaveRequestSummaryAsync(
            null, null, "Archived", CancellationToken.None));

        Assert.Equal("invalid_status", result.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_FindsEmployeeAndReturnsScopedLeaveRequests()
    {
        var employeeId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/employees" => JsonResponse(
                    $$"""[{"id":"{{employeeId}}","code":"Employee001","fullName":"Nguyễn Văn B","email":"b@example.test","role":"Employee","isActive":true,"departmentId":1,"departmentName":"Demo","managerId":null,"managerName":null}]"""),
                "/api/v1/leave-requests" => JsonResponse(
                    $$"""[{"id":"{{leaveRequestId}}","employeeId":"{{employeeId}}","leaveTypeId":2,"startDate":"2026-12-04","endDate":"2026-12-07","totalDays":2,"reason":"Nghỉ ốm","status":"Pending","createdAtUtc":"2026-12-03T10:00:00Z","balances":[]}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        handler.TotalCountHeader = 8;
        var service = CreateService(httpClient);

        var result = await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", "Pending", null, null, null, 5, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.False(root.TryGetProperty("employee", out _));
        Assert.Equal(1, root.GetProperty("returnedCount").GetInt32());
        Assert.Equal(8, root.GetProperty("totalCount").GetInt32());
        Assert.True(root.GetProperty("mayHaveMore").GetBoolean());
        Assert.Equal(leaveRequestId, root.GetProperty("requests")[0].GetProperty("id").GetGuid());
        Assert.Equal(
            new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero),
            root.GetProperty("requests")[0].GetProperty("createdAtUtc").GetDateTimeOffset());
        Assert.Equal(
            new[]
            {
                "/api/v1/employees?page=1&pageSize=100&search=Nguy%E1%BB%85n%20V%C4%83n%20B&sortBy=fullName&sortDirection=asc",
                $"/api/v1/leave-requests?page=1&pageSize=5&employeeId={employeeId:D}&status=Pending",
                "/api/v1/leave-types?authoritative=true"
            },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_AppliesStatusTypeAndDateFiltersAndCapsResults()
    {
        var employeeId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/employees" => JsonResponse(
                    $$"""[{"id":"{{employeeId}}","code":"E001","fullName":"Nguyễn Văn B"}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests" => JsonResponse(
                    $$"""[{"id":"{{leaveRequestId}}","employeeId":"{{employeeId}}","leaveTypeId":2,"startDate":"2026-12-04","endDate":"2026-12-07","totalDays":2,"reason":"Nghỉ ốm","status":"Pending","createdAtUtc":"2026-12-03T10:00:00Z","balances":[]}]"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        handler.TotalCountHeader = 37;
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", "Pending", "SICK", "2026-12-01", "2026-12-31", 10, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.False(root.TryGetProperty("employee", out _));
        Assert.Equal(37, root.GetProperty("totalCount").GetInt32());
        Assert.Equal(1, root.GetProperty("returnedCount").GetInt32());
        Assert.True(root.GetProperty("mayHaveMore").GetBoolean());
        Assert.Equal("Pending", root.GetProperty("filters").GetProperty("status").GetString());
        Assert.Equal("SICK", root.GetProperty("filters").GetProperty("leaveType").GetString());
        Assert.Equal("2026-12-01", root.GetProperty("filters").GetProperty("from").GetString());
        Assert.Equal("2026-12-31", root.GetProperty("filters").GetProperty("to").GetString());
        Assert.Equal(
            $"/api/v1/leave-requests?page=1&pageSize=10&employeeId={employeeId:D}&status=Pending&leaveTypeId=2&from=2026-12-01&to=2026-12-31",
            handler.RequestedPathAndQueries[2]);
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_RequiresFilterBeforeCallingServices()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi HR hoặc Leave khi chưa có tiêu chí lọc."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var noFilter = JsonDocument.Parse(await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", null, null, null, null, 10, CancellationToken.None));
        Assert.Equal("needs_filter", noFilter.RootElement.GetProperty("status").GetString());

        using var incompleteDate = JsonDocument.Parse(await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", null, null, "2026-12-01", null, 10, CancellationToken.None));
        Assert.Equal("needs_filter", incompleteDate.RootElement.GetProperty("status").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_RecentModeReturnsProfileAndLatestRequestsWithoutFilters()
    {
        var employeeId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/employees" => JsonResponse(
                    $$"""[{"id":"{{employeeId}}","code":"Manager001","fullName":"Nguyễn Văn A","email":"manager@example.test","role":"Manager","hireDate":"2020-03-15","isActive":true,"departmentId":1,"departmentName":"IT","managerId":null,"managerName":null}]"""),
                "/api/v1/leave-requests" => JsonResponse(
                    $$"""[{"id":"{{leaveRequestId}}","employeeId":"{{employeeId}}","leaveTypeId":2,"startDate":"2026-12-28","endDate":"2026-12-29","totalDays":2,"reason":"Nghỉ ốm","status":"Approved","createdAtUtc":"2026-12-20T10:00:00Z","balances":[]}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        handler.TotalCountHeader = 12;
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.SearchEmployeeLeaveRequestsAsync(
            "Manager001", null, null, null, null, 10, CancellationToken.None, recent: true);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        var employee = root.GetProperty("employee");
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal("Manager001", employee.GetProperty("code").GetString());
        Assert.Equal("manager@example.test", employee.GetProperty("email").GetString());
        Assert.Equal("Manager", employee.GetProperty("role").GetString());
        Assert.Equal("2020-03-15", employee.GetProperty("hireDate").GetString());
        Assert.Equal("IT", employee.GetProperty("departmentName").GetString());
        Assert.True(employee.GetProperty("isActive").GetBoolean());
        Assert.True(root.GetProperty("filters").GetProperty("recent").GetBoolean());
        Assert.Equal(1, root.GetProperty("returnedCount").GetInt32());
        Assert.Equal(12, root.GetProperty("totalCount").GetInt32());
        Assert.Equal(leaveRequestId, root.GetProperty("requests")[0].GetProperty("id").GetGuid());
        Assert.Equal(
            new[]
            {
                "/api/v1/employees?page=1&pageSize=100&search=Manager001&sortBy=fullName&sortDirection=asc",
                $"/api/v1/leave-requests?page=1&pageSize=10&employeeId={employeeId:D}",
                "/api/v1/leave-types?authoritative=true"
            },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_RejectsInvalidDateRangeAndLimitBeforeCallingServices()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi dịch vụ khi bộ lọc không hợp lệ."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var invalidDate = JsonDocument.Parse(await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", null, null, "2026-02-30", null, 10, CancellationToken.None));
        Assert.Equal("invalid_date_range", invalidDate.RootElement.GetProperty("code").GetString());

        using var excessiveRange = JsonDocument.Parse(await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", null, null, "2026-01-01", "2027-01-02", 10, CancellationToken.None));
        Assert.Equal("invalid_date_range", excessiveRange.RootElement.GetProperty("code").GetString());

        using var excessiveLimit = JsonDocument.Parse(await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", null, null, null, null, 21, CancellationToken.None));
        Assert.Equal("invalid_limit", excessiveLimit.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_RetriesWithoutVietnameseDiacritics()
    {
        var employeeId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) =>
        {
            var pathAndQuery = request.RequestUri!.PathAndQuery;
            if (request.RequestUri.AbsolutePath == "/api/v1/employees")
            {
                return Task.FromResult(pathAndQuery.Contains("search=Nguyen%20Van%20B", StringComparison.Ordinal)
                    ? JsonResponse($$"""[{"id":"{{employeeId}}","code":"E001","fullName":"Nguyen Van B"}]""")
                    : JsonResponse("[]"));
            }

            return Task.FromResult(request.RequestUri.AbsolutePath switch
            {
                "/api/v1/leave-requests" => JsonResponse(
                    $$"""[{"id":"{{leaveRequestId}}","employeeId":"{{employeeId}}","leaveTypeId":2,"startDate":"2026-12-04","endDate":"2026-12-04","totalDays":1,"reason":"Ốm","status":"Pending","createdAtUtc":"2026-12-03T10:00:00Z","balances":[]}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            });
        });
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", "Pending", null, null, null, 10, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.False(json.RootElement.TryGetProperty("employee", out _));
        Assert.Equal(4, handler.RequestedPathAndQueries.Count);
        Assert.Contains(handler.RequestedPathAndQueries,
            value => value.Contains("search=Nguyen%20Van%20B", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SearchEmployeeLeaveRequestsAsync_AsksForClarificationWhenEmployeeNameIsAmbiguous()
    {
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/employees"
                ? JsonResponse(
                    $$"""[{"id":"{{firstId}}","code":"E001","fullName":"Nguyễn Văn B"},{"id":"{{secondId}}","code":"E002","fullName":"Nguyễn Văn B"}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.SearchEmployeeLeaveRequestsAsync(
            "Nguyễn Văn B", "Pending", null, null, null, 10, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ambiguous", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("candidates").GetArrayLength());
        Assert.Single(handler.RequestedPathAndQueries);
    }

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
        Assert.Equal("mine", root.GetProperty("source").GetString());
        Assert.Equal(1, root.GetProperty("returnedCount").GetInt32());
        Assert.Equal(1, root.GetProperty("totalCount").GetInt32());
        Assert.False(root.GetProperty("mayHaveMore").GetBoolean());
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
    public async Task GetPendingLeaveApprovalsAsync_ReturnsAuthorizedPendingRequestsAndEmployeeNames()
    {
        var managerId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-requests/pending-approval" => JsonResponse(
                    $$"""[{"id":"{{requestId}}","employeeId":"{{employeeId}}","approverId":null,"departmentId":1,"leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0,"createdAtUtc":"2026-12-01T10:00:00Z","balances":[]}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/lookup/employees/batch" => JsonResponse(
                    $$"""[{"id":"{{employeeId}}","fullName":"Nguyễn Văn A"}]"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, managerId);

        var result = await service.GetPendingLeaveApprovalsAsync(5, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, json.RootElement.GetProperty("returnedCount").GetInt32());
        var item = json.RootElement.GetProperty("requests")[0];
        Assert.Equal(requestId, item.GetProperty("id").GetGuid());
        Assert.Equal("Nguyễn Văn A", item.GetProperty("employeeName").GetString());
        Assert.Equal("Nghỉ ốm", item.GetProperty("leaveType").GetString());
        Assert.Equal("2026-12-07", item.GetProperty("startDate").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.Equal(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero), item.GetProperty("createdAtUtc").GetDateTimeOffset());
        Assert.Equal(
            new[]
            {
                "/api/v1/leave-requests/pending-approval?page=1&pageSize=5",
                "/api/v1/leave-types?authoritative=true",
                "/api/v1/lookup/employees/batch"
            },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeApproveLatestLeaveRequestAsync_PreparesConfirmationForNewestPendingRequest()
    {
        var managerId = Guid.NewGuid();
        var olderEmployeeId = Guid.NewGuid();
        var newestEmployeeId = Guid.NewGuid();
        var olderRequestId = Guid.NewGuid();
        var newestRequestId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var handler = new TestHandler(async (request, cancellationToken) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/api/v1/leave-requests/pending-approval":
                    return JsonResponse(JsonSerializer.Serialize(new[]
                    {
                        new
                        {
                            id = olderRequestId,
                            employeeId = olderEmployeeId,
                            leaveTypeId = 2,
                            startDate = "2026-12-01",
                            endDate = "2026-12-02",
                            totalDays = 2,
                            reason = "Bị ốm",
                            status = 0,
                            createdAtUtc = "2026-12-01T08:00:00Z"
                        },
                        new
                        {
                            id = newestRequestId,
                            employeeId = newestEmployeeId,
                            leaveTypeId = 2,
                            startDate = "2026-12-07",
                            endDate = "2026-12-08",
                            totalDays = 2,
                            reason = "Nghỉ ốm",
                            status = 0,
                            createdAtUtc = "2026-12-02T08:00:00Z"
                        }
                    }));
                case "/api/v1/leave-types":
                    return JsonResponse(ActiveLeaveTypesJson);
                case "/api/v1/lookup/employees/batch":
                    return JsonResponse(JsonSerializer.Serialize(new[]
                    {
                        new { id = olderEmployeeId, fullName = "Nhân viên cũ" },
                        new { id = newestEmployeeId, fullName = "Nguyễn Văn A" }
                    }));
                case var path when path == $"/api/v1/leave-requests/{newestRequestId:D}":
                    return JsonResponse(
                        $$"""{"id":"{{newestRequestId}}","employeeId":"{{newestEmployeeId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Nghỉ ốm","status":0,"createdAtUtc":"2026-12-02T08:00:00Z","history":[]}""");
                case "/api/v1/leave-types/2":
                    return JsonResponse("""{"id":2,"code":"SICK","name":"Nghỉ ốm","isActive":true}""");
                case "/api/v1/agent-actions/decision-leave":
                    using (var body = JsonDocument.Parse(
                               await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        Assert.Equal(newestRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                        Assert.Equal("approve", body.RootElement.GetProperty("decision").GetString());
                    }
                    return JsonResponse(
                        $$"""{"id":"{{actionId}}","actionType":"LEAVE_DECISION","summary":"Duyệt đơn nghỉ ốm của Nguyễn Văn A","status":"Pending","expiresAtUtc":"2026-12-07T03:00:00Z"}""",
                        HttpStatusCode.Created);
                default:
                    return JsonResponse("{}", HttpStatusCode.NotFound);
            }
        });
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, managerId);

        var result = await service.ProposeApproveLatestLeaveRequestAsync(CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        Assert.Equal("LEAVE_DECISION", response.RootElement.GetProperty("actionType").GetString());
        Assert.Equal("approve", response.RootElement.GetProperty("decision").GetString());
        Assert.Equal(actionId, response.RootElement.GetProperty("id").GetGuid());
        Assert.Contains("Duyệt đơn nghỉ ốm", response.RootElement.GetProperty("summary").GetString());
        Assert.Contains(
            $"/api/v1/leave-requests/{newestRequestId:D}",
            handler.RequestedPathAndQueries);
        Assert.DoesNotContain(
            $"/api/v1/leave-requests/{olderRequestId:D}",
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeApproveLatestLeaveRequestAsync_ReturnsClearErrorWhenInboxIsEmpty()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/leave-requests/pending-approval"
                ? JsonResponse("[]")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, Guid.NewGuid());

        using var result = JsonDocument.Parse(
            await service.ProposeApproveLatestLeaveRequestAsync(CancellationToken.None));

        Assert.Equal("error", result.RootElement.GetProperty("status").GetString());
        Assert.Equal("no_pending_leave_requests", result.RootElement.GetProperty("code").GetString());
        Assert.Single(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task ProposeLeaveDecisionAsync_PreparesConfirmationForAuthorizedPendingRequest()
    {
        var managerId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var handler = new TestHandler(async (request, cancellationToken) =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case var path when path == $"/api/v1/leave-requests/{leaveRequestId:D}":
                    return JsonResponse(
                        $$"""{"id":"{{leaveRequestId}}","employeeId":"{{employeeId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0,"createdAtUtc":"2026-12-01T10:00:00Z","history":[]}""");
                case "/api/v1/leave-types/2":
                    return JsonResponse("""{"id":2,"code":"SICK","name":"Nghỉ ốm","isActive":true}""");
                case "/api/v1/lookup/employees/batch":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    return JsonResponse(
                        $$"""[{"id":"{{employeeId}}","fullName":"Nguyễn Văn A"}]""");
                case "/api/v1/agent-actions/decision-leave":
                    Assert.Equal(HttpMethod.Post, request.Method);
                    using (var body = JsonDocument.Parse(
                               await request.Content!.ReadAsStringAsync(cancellationToken)))
                    {
                        Assert.Equal(leaveRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                        Assert.Equal("approve", body.RootElement.GetProperty("decision").GetString());
                        Assert.Equal("Đã bố trí người thay ca.", body.RootElement.GetProperty("note").GetString());
                        Assert.Contains("Nguyễn Văn A", body.RootElement.GetProperty("summary").GetString());
                    }
                    return JsonResponse(
                        $$"""{"id":"{{actionId}}","actionType":"LEAVE_DECISION","summary":"Duyệt đơn nghỉ ốm của Nguyễn Văn A","status":"Pending","expiresAtUtc":"2026-12-01T10:00:00Z"}""",
                        HttpStatusCode.Created);
                default:
                    return JsonResponse("{}", HttpStatusCode.NotFound);
            }
        });
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, managerId);

        var result = await service.ProposeLeaveDecisionAsync(
            leaveRequestId.ToString(),
            "approve",
            "Đã bố trí người thay ca.",
            CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("awaiting_confirmation", response.RootElement.GetProperty("status").GetString());
        Assert.Equal("LEAVE_DECISION", response.RootElement.GetProperty("actionType").GetString());
        Assert.Equal("approve", response.RootElement.GetProperty("decision").GetString());
        Assert.Equal(actionId, response.RootElement.GetProperty("id").GetGuid());
        Assert.Contains("Duyệt đơn nghỉ ốm", response.RootElement.GetProperty("summary").GetString());
    }

    [Fact]
    public async Task ProposeLeaveDecisionAsync_RejectsSelfDecisionWithoutCreatingAction()
    {
        var employeeId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}"
                ? JsonResponse(
                    $$"""{"id":"{{leaveRequestId}}","employeeId":"{{employeeId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0,"createdAtUtc":"2026-12-01T10:00:00Z","history":[]}""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, employeeId);

        using var result = JsonDocument.Parse(await service.ProposeLeaveDecisionAsync(
            leaveRequestId.ToString(), "reject", null, CancellationToken.None));

        Assert.Equal("self_decision_not_allowed", result.RootElement.GetProperty("code").GetString());
        Assert.Single(handler.RequestedPathAndQueries);
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/agent-actions", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetLeaveRequestDetailsAsync_ReturnsRequestAndHistoryWithoutInternalIdentifiers()
    {
        var requestId = Guid.NewGuid();
        var historyId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                _ when request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{requestId:D}" => JsonResponse(
                    $$"""{"id":"{{requestId}}","leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0,"createdAtUtc":"2026-12-01T10:00:00Z","history":[{"id":"{{historyId}}","actorId":"{{actorId}}","action":"Created","fromStatus":null,"toStatus":"Pending","note":null,"createdAtUtc":"2026-12-01T10:00:00Z"}]}"""),
                "/api/v1/leave-types/2" => JsonResponse(
                    """{"id":2,"code":"SICK","name":"Nghỉ ốm","isActive":true}"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetLeaveRequestDetailsAsync(requestId.ToString(), CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        var item = root.GetProperty("request");
        Assert.Equal("Nghỉ ốm", item.GetProperty("leaveType").GetString());
        Assert.Equal("2026-12-07", item.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-08", item.GetProperty("endDate").GetString());
        Assert.Equal(2m, item.GetProperty("workingDays").GetDecimal());
        Assert.Equal("Bị bệnh", item.GetProperty("reason").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        var history = item.GetProperty("history");
        Assert.Single(history.EnumerateArray());
        Assert.Equal("Created", history[0].GetProperty("action").GetString());
        Assert.Equal("Pending", history[0].GetProperty("toStatus").GetString());
        Assert.Contains("+07:00", history[0].GetProperty("occurredAt").GetString());
        Assert.DoesNotContain(requestId.ToString(), result);
        Assert.DoesNotContain(historyId.ToString(), result);
        Assert.DoesNotContain(actorId.ToString(), result);
        Assert.Equal(
            new[]
            {
                $"/api/v1/leave-requests/{requestId:D}",
                "/api/v1/leave-types/2?authoritative=true"
            },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetHrHolidaysAsync_ReturnsAuthoritativeHolidaysInDateOrder()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/holidays"
                ? JsonResponse(
                    """[{"id":2,"holidayDate":"2026-12-31","name":"New Year Eve"},{"id":1,"holidayDate":"2026-12-25","name":"Christmas"}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetHrHolidaysAsync(
            "2026-12-01", "2026-12-31", CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(2, json.RootElement.GetProperty("returnedCount").GetInt32());
        var holidays = json.RootElement.GetProperty("holidays");
        Assert.Equal("2026-12-25", holidays[0].GetProperty("date").GetString());
        Assert.Equal("Christmas", holidays[0].GetProperty("name").GetString());
        Assert.Equal("2026-12-31", holidays[1].GetProperty("date").GetString());
        Assert.Contains("authoritative=true", handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task GetHrHolidaysAsync_RejectsInvalidRangeWithoutCallingServices()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi dịch vụ khi khoảng ngày không hợp lệ."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var result = JsonDocument.Parse(await service.GetHrHolidaysAsync(
            "2026-12-31", "2026-12-01", CancellationToken.None));

        Assert.Equal("invalid_date_range", result.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetLeavePoliciesAsync_ReturnsAllVersionsForRequestedYear()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/leave-policies"
                ? JsonResponse(
                    """[{"id":1,"leaveTypeId":1,"leaveTypeCode":"ANNUAL","leaveTypeName":"Nghỉ phép năm","year":2026,"daysPerYear":12,"effectiveFrom":"2026-01-01","createdAtUtc":"2025-12-01T10:00:00Z","reason":"Đầu năm"},{"id":2,"leaveTypeId":1,"leaveTypeCode":"ANNUAL","leaveTypeName":"Nghỉ phép năm","year":2026,"daysPerYear":15,"effectiveFrom":"2026-07-01","createdAtUtc":"2026-06-01T10:00:00Z","reason":"Điều chỉnh"}]""")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.GetLeavePoliciesAsync(2026, CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        Assert.Equal("ok", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(2026, json.RootElement.GetProperty("year").GetInt32());
        Assert.Equal(2, json.RootElement.GetProperty("returnedCount").GetInt32());
        var policies = json.RootElement.GetProperty("policies");
        Assert.Equal(12m, policies[0].GetProperty("daysPerYear").GetDecimal());
        Assert.Equal("2026-01-01", policies[0].GetProperty("effectiveFrom").GetString());
        Assert.Equal(15m, policies[1].GetProperty("daysPerYear").GetDecimal());
        Assert.Equal("Điều chỉnh", policies[1].GetProperty("reason").GetString());
        Assert.Equal("/api/v1/leave-policies?year=2026&authoritative=true", handler.FirstPathAndQuery);
    }

    [Fact]
    public async Task GetMyLeaveCalendarAsync_FiltersToCurrentEmployeeAndResolvesLeaveType()
    {
        var employeeId = Guid.NewGuid();
        var otherEmployeeId = Guid.NewGuid();
        var requestId = Guid.NewGuid();
        var otherRequestId = Guid.NewGuid();
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-requests/calendar" => JsonResponse(
                    $$"""[{"id":"{{requestId}}","employeeId":"{{employeeId}}","approverId":null,"departmentId":1,"leaveTypeId":2,"startDate":"2026-12-07","endDate":"2026-12-08","totalDays":2,"reason":"Bị bệnh","status":0,"createdAtUtc":"2026-12-01T10:00:00Z"},{"id":"{{otherRequestId}}","employeeId":"{{otherEmployeeId}}","approverId":null,"departmentId":1,"leaveTypeId":1,"startDate":"2026-12-09","endDate":"2026-12-09","totalDays":1,"reason":"Khác","status":0,"createdAtUtc":"2026-12-01T10:00:00Z"}]"""),
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, employeeId);

        var result = await service.GetMyLeaveCalendarAsync(
            "2026-12-01", "2026-12-31", CancellationToken.None);

        using var json = JsonDocument.Parse(result);
        var root = json.RootElement;
        Assert.Equal("ok", root.GetProperty("status").GetString());
        Assert.Equal(1, root.GetProperty("returnedCount").GetInt32());
        var item = root.GetProperty("requests")[0];
        Assert.Equal("Nghỉ ốm", item.GetProperty("leaveType").GetString());
        Assert.Equal("2026-12-07", item.GetProperty("startDate").GetString());
        Assert.Equal("Pending", item.GetProperty("status").GetString());
        Assert.DoesNotContain(requestId.ToString(), result);
        Assert.DoesNotContain(otherRequestId.ToString(), result);
        Assert.DoesNotContain(otherEmployeeId.ToString(), result);
        Assert.Equal(
            new[]
            {
                "/api/v1/leave-requests/calendar?from=2026-12-01&to=2026-12-31",
                "/api/v1/leave-types?authoritative=true"
            },
            handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetMyLeaveCalendarAsync_RejectsRangeOver62DaysWithoutCallingServices()
    {
        var handler = new TestHandler((_, _) => throw new InvalidOperationException(
            "Không được gọi dịch vụ khi khoảng ngày vượt giới hạn."));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient, Guid.NewGuid());

        using var result = JsonDocument.Parse(await service.GetMyLeaveCalendarAsync(
            "2026-01-01", "2026-03-31", CancellationToken.None));

        Assert.Equal("invalid_date_range", result.RootElement.GetProperty("code").GetString());
        Assert.Empty(handler.RequestedPathAndQueries);
    }

    [Fact]
    public async Task GetMyLeaveRequestsAsync_EmptyResultIncludesStableRequestsShape()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath == "/api/v1/leave-requests/mine"
                ? JsonResponse("[]")
                : JsonResponse("{}", HttpStatusCode.NotFound)));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        using var json = JsonDocument.Parse(await service.GetMyLeaveRequestsAsync(
            null, 10, CancellationToken.None));
        var root = json.RootElement;

        Assert.Equal("mine", root.GetProperty("source").GetString());
        Assert.Equal(0, root.GetProperty("returnedCount").GetInt32());
        Assert.Equal(0, root.GetProperty("totalCount").GetInt32());
        Assert.False(root.GetProperty("mayHaveMore").GetBoolean());
        Assert.Empty(root.GetProperty("requests").EnumerateArray());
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
                "/api/v1/leave-requests/check-window" => JsonResponse(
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
            path => path.StartsWith("/api/v1/leave-requests/check-window", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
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
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"status":"ok","startDate":"2026-12-04","endDate":"2026-12-10","workingDays":5,"workingDaysByYear":{"2026":5},"returnDate":"2026-12-11","nonWorkingDays":[],"overlapping":[]}"""),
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
            path => path.StartsWith("/api/v1/leave-requests/check-window", StringComparison.Ordinal));
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
        using var windowCheck = JsonDocument.Parse(handler.LeaveWindowCheckBody!);
        Assert.Equal("2026-12-02", windowCheck.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-04", windowCheck.RootElement.GetProperty("endDate").GetString());
        Assert.Equal(JsonValueKind.Null, windowCheck.RootElement.GetProperty("workingDays").ValueKind);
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
    public async Task ProposeCreateLeaveActionAsync_RejectsDateRangeWithoutWorkingDays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"status":"ok","startDate":"2026-12-26","endDate":"2026-12-27","workingDays":0,"workingDaysByYear":{"2026":0},"returnDate":"2026-12-28","nonWorkingDays":[{"date":"2026-12-26","reason":"Weekend"},{"date":"2026-12-27","reason":"Weekend"}],"overlapping":[]}"""),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "ANNUAL",
            startDateText: "2026-12-26",
            workingDays: null,
            endDateText: "2026-12-27",
            reason: "Về quê",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("error", response.RootElement.GetProperty("status").GetString());
        Assert.Equal("no_working_days_in_range", response.RootElement.GetProperty("code").GetString());
        Assert.Null(handler.LeaveValidationBody);
        Assert.Null(handler.PendingActionBody);
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-types", StringComparison.Ordinal));
        Assert.Contains(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/check-window", StringComparison.Ordinal));
        Assert.DoesNotContain(handler.RequestedPathAndQueries,
            path => path.StartsWith("/api/v1/leave-requests/validate", StringComparison.Ordinal));
        Assert.Equal(2, handler.RequestedPathAndQueries.Count);
        using var windowCheck = JsonDocument.Parse(handler.LeaveWindowCheckBody!);
        Assert.Equal("2026-12-26", windowCheck.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2026-12-27", windowCheck.RootElement.GetProperty("endDate").GetString());
        Assert.Equal(JsonValueKind.Null, windowCheck.RootElement.GetProperty("workingDays").ValueKind);
        Assert.False(windowCheck.RootElement.GetProperty("allowPastDates").GetBoolean());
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
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """{"status":"ok","startDate":"2026-12-02","endDate":"2026-12-10","workingDays":7,"workingDaysByYear":{"2026":7},"returnDate":"2026-12-11","nonWorkingDays":[],"overlapping":[]}"""),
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
                case "/api/v1/leave-requests/check-window":
                    return JsonResponse(
                        """{"status":"ok","startDate":"2026-12-02","endDate":"2026-12-04","workingDays":3,"workingDaysByYear":{"2026":3},"returnDate":"2026-12-07","nonWorkingDays":[],"overlapping":[]}""");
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

    private static AgentDownstreamClient CreateService(
        HttpClient httpClient,
        Guid? employeeId = null,
        string? permissionJson = null)
    {
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext()
        };
        accessor.HttpContext.Request.Headers.Authorization = "Bearer test-agent-token";
        var claims = new List<Claim>();
        if (employeeId.HasValue)
            claims.Add(new Claim(ClaimTypes.NameIdentifier, employeeId.Value.ToString()));
        if (permissionJson is not null)
            claims.Add(new Claim("perm", permissionJson));
        if (claims.Count > 0)
            accessor.HttpContext.User = new ClaimsPrincipal(new ClaimsIdentity(claims, "test"));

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

        public int? TotalCountHeader { get; set; }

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

            var response = await send(request, cancellationToken);
            if (TotalCountHeader.HasValue)
                response.Headers.TryAddWithoutValidation(
                    "X-Total-Count",
                    TotalCountHeader.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return response;
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }

    [Fact]
    public async Task ProposeCreateLeaveActionAsync_RejectsJanuaryWeekendRangeWithoutExtendingIt()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """
                    {"status":"ok","startDate":"2027-01-02","endDate":"2027-01-03","workingDays":0,"workingDaysByYear":{},"returnDate":"2027-01-04","nonWorkingDays":[{"date":"2027-01-02","reason":"Weekend"},{"date":"2027-01-03","reason":"Weekend"}],"overlapping":[]}
                    """),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "ANNUAL",
            startDateText: "2027-01-02",
            workingDays: null,
            endDateText: "2027-01-03",
            reason: "Việc gia đình",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("error", response.RootElement.GetProperty("status").GetString());
        Assert.Equal("no_working_days_in_range", response.RootElement.GetProperty("code").GetString());
        Assert.Contains("không có ngày làm việc", response.RootElement.GetProperty("message").GetString());
        using var windowCheck = JsonDocument.Parse(handler.LeaveWindowCheckBody!);
        Assert.Equal("2027-01-02", windowCheck.RootElement.GetProperty("startDate").GetString());
        Assert.Equal("2027-01-03", windowCheck.RootElement.GetProperty("endDate").GetString());
        Assert.Null(handler.PendingActionBody);
        Assert.Null(handler.LeaveValidationBody);
        Assert.Equal(2, handler.RequestedPathAndQueries.Count);
    }


    [Fact]
    public async Task ProposeCreateLeaveActionAsync_PreservesOverlappingRequestsEvenWhenRangeHasZeroWorkingDays()
    {
        var handler = new TestHandler((request, _) => Task.FromResult(
            request.RequestUri!.AbsolutePath switch
            {
                "/api/v1/leave-types" => JsonResponse(ActiveLeaveTypesJson),
                "/api/v1/leave-requests/check-window" => JsonResponse(
                    """
                    {"status":"ok","startDate":"2027-01-02","endDate":"2027-01-03","workingDays":0,"workingDaysByYear":{},"returnDate":"2027-01-04","nonWorkingDays":[{"date":"2027-01-02","reason":"Weekend"},{"date":"2027-01-03","reason":"Weekend"}],"overlapping":[{"startDate":"2027-01-02","endDate":"2027-01-03","status":"Pending"}]}
                    """),
                _ => JsonResponse("{}", HttpStatusCode.NotFound)
            }));
        using var httpClient = CreateHttpClient(handler);
        var service = CreateService(httpClient);

        var result = await service.ProposeCreateLeaveActionAsync(
            leaveTypeCode: "ANNUAL",
            startDateText: "2027-01-02",
            workingDays: null,
            endDateText: "2027-01-03",
            reason: "Việc gia đình",
            cancellationToken: CancellationToken.None);

        using var response = JsonDocument.Parse(result);
        Assert.Equal("ok", response.RootElement.GetProperty("status").GetString());
        Assert.Equal(0m, response.RootElement.GetProperty("workingDays").GetDecimal());
        Assert.Equal(1, response.RootElement.GetProperty("overlapping").GetArrayLength());
        Assert.Null(handler.PendingActionBody);
        Assert.Null(handler.LeaveValidationBody);
    }

}
