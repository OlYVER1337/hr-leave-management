using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using LeaveService.Api.Authorization;
using LeaveService.Api.Controllers;
using LeaveService.Application.Abstractions;
using LeaveService.Application.Dtos;
using LeaveService.Application.Services;
using LeaveService.Api.Middleware;
using LeaveService.Domain.Entities;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using Xunit;

namespace LeaveService.Tests;

public sealed class LeavePaginationApiTests
{
    private const string Permissions =
        """[{"p":"leaves.read","s":["All"]},{"p":"leaves.decide","s":["All"]}]""";

    // Các list endpoint bắt buộc page/pageSize hợp lệ; dữ liệu sai phải bị từ chối trước khi truy vấn.
    [Theory]
    [InlineData("/api/v1/leave-requests", "")]
    [InlineData("/api/v1/leave-requests", "?page=1")]
    [InlineData("/api/v1/leave-requests", "?pageSize=10")]
    [InlineData("/api/v1/leave-requests", "?page=0&pageSize=10")]
    [InlineData("/api/v1/leave-requests", "?page=1&pageSize=101")]
    [InlineData("/api/v1/leave-requests/mine", "")]
    [InlineData("/api/v1/leave-requests/mine", "?page=1")]
    [InlineData("/api/v1/leave-requests/mine", "?pageSize=10")]
    [InlineData("/api/v1/leave-requests/mine", "?page=0&pageSize=10")]
    [InlineData("/api/v1/leave-requests/mine", "?page=1&pageSize=101")]
    [InlineData("/api/v1/leave-requests/pending-approval", "")]
    [InlineData("/api/v1/leave-requests/pending-approval", "?page=1")]
    [InlineData("/api/v1/leave-requests/pending-approval", "?pageSize=10")]
    [InlineData("/api/v1/leave-requests/pending-approval", "?page=0&pageSize=10")]
    [InlineData("/api/v1/leave-requests/pending-approval", "?page=1&pageSize=101")]
    public async Task ListEndpoints_RequireValidPageAndPageSize(
        string path,
        string query)
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();

        using var host = await CreateHostAsync(repository, hrClient);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, Guid.NewGuid());

        var response = await client.GetAsync($"{path}{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }


    [Fact]
    public async Task VisibleList_WithoutEmployeeIdsDoesNotApplyAnEmptyEmployeeFilter()
    {
        var employeeId = Guid.NewGuid();
        var emptyRows = Array.Empty<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListVisiblePageAsync(
                employeeId,
                It.Is<LeaveAccess>(access => access.CanReadAll),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                null,
                null,
                null,
                1,
                10,
                It.IsAny<CancellationToken>(),
                It.IsAny<Guid?>(),
                It.IsAny<IReadOnlyCollection<Guid>?>()))
            .ReturnsAsync((emptyRows, 0));

        var hrClient = new Mock<ILeaveHrClient>();
        using var host = await CreateHostAsync(repository, hrClient);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, employeeId);

        var response = await client.GetAsync("/api/v1/leave-requests?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        repository.Verify(item => item.ListVisiblePageAsync(
            employeeId,
            It.Is<LeaveAccess>(access => access.CanReadAll),
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
            false,
            null,
            null,
            null,
            null,
            null,
            1,
            10,
            It.IsAny<CancellationToken>(),
            It.IsAny<Guid?>(),
            It.Is<IReadOnlyCollection<Guid>?>(ids => ids == null)), Times.Once);
        hrClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task PendingApprovalList_WithoutEmployeeIdsDoesNotApplyAnEmptyEmployeeFilter()
    {
        var employeeId = Guid.NewGuid();
        var emptyRows = Array.Empty<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListPendingPageAsync(
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                true,
                null,
                1,
                10,
                It.IsAny<CancellationToken>(),
                It.IsAny<IReadOnlyCollection<Guid>?>()))
            .ReturnsAsync((emptyRows, 0));

        var hrClient = new Mock<ILeaveHrClient>();
        using var host = await CreateHostAsync(repository, hrClient);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, employeeId);

        var response = await client.GetAsync(
            "/api/v1/leave-requests/pending-approval?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        repository.Verify(item => item.ListPendingPageAsync(
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
            true,
            null,
            1,
            10,
            It.IsAny<CancellationToken>(),
            It.Is<IReadOnlyCollection<Guid>?>(ids => ids == null)), Times.Once);
        hrClient.VerifyNoOtherCalls();
    }

    // Calendar route sử dụng projection gọn và giữ leaves.read:All, không yêu cầu HR team lookup.
    [Fact]
    public async Task CalendarEndpoint_ReturnsProjectedCalendarItems()
    {
        var employeeId = Guid.NewGuid();
        var from = new DateOnly(2026, 1, 1);
        var to = new DateOnly(2026, 1, 31);
        var expected = new[]
        {
            new LeaveCalendarItemResponse(
                Guid.NewGuid(),
                employeeId,
                null,
                3,
                2,
                new DateOnly(2026, 1, 12),
                new DateOnly(2026, 1, 12),
                1m,
                "Calendar API test",
                LeaveRequestStatus.Approved,
                DateTime.UtcNow)
        };

        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListCalendarAsync(
                employeeId,
                It.Is<LeaveAccess>(access => access.CanReadAll),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                from,
                to,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var hrClient = new Mock<ILeaveHrClient>();
        using var host = await CreateHostAsync(repository, hrClient);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, employeeId);

        var response = await client.GetAsync(
            $"/api/v1/leave-requests/calendar?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        Assert.Contains(expected[0].Id.ToString(), json);
        Assert.Contains("\"status\"", json);
        Assert.DoesNotContain("\"balances\"", json);
        hrClient.VerifyNoOtherCalls();
        repository.Verify(item => item.ListCalendarAsync(
            employeeId,
            It.Is<LeaveAccess>(access => access.CanReadAll),
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
            from,
            to,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Xác nhận hai route approve/reject cũ trả 404; route PATCH decision là contract duy nhất.
    [Theory]
    [InlineData("/api/v1/leave-requests/00000000-0000-0000-0000-000000000001/approve")]
    [InlineData("/api/v1/leave-requests/00000000-0000-0000-0000-000000000001/reject")]
    public async Task LegacyDecisionRoutes_AreNotMapped(string path)
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();

        using var host = await CreateHostAsync(repository, hrClient);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, Guid.NewGuid());

        var response = await client.PostAsync(path, new StringContent("{}"));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    // Gửi HTTP qua TestServer với claim leaves.read:All để xác nhận endpoint không yêu cầu permission mới.
    [Fact]
    public async Task BalanceSynchronization_UsesExistingSelfReadPermission()
    {
        var employeeId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.SynchronizeBalancesAsync(
                employeeId,
                2027,
                It.Is<IReadOnlyList<LeaveBalanceEntitlement>>(values => values.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IReadOnlyList<LeaveBalance>)[]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetLeaveCatalogAsync(
                2027, "Bearer test-token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrLeaveCatalog([], []));

        using var host = await CreateHostAsync(repository, hrClient);
        using var client = host.GetTestClient();
        // Gắn employee ID, authz version, permission và bearer token cho request kiểm thử.
        AddPermissionHeaders(client, employeeId);

        // Gọi route POST thật qua pipeline ASP.NET để kiểm tra routing, authorization và DI.
        var response = await client.PostAsync(
            "/api/v1/leave-balances/mine/synchronize?year=2027",
            content: null);

        // API trả 200 và phải gọi HR/repository đúng một lần.
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        hrClient.Verify(item => item.GetLeaveCatalogAsync(
            2027, "Bearer test-token", It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.SynchronizeBalancesAsync(
            employeeId,
            2027,
            It.IsAny<IReadOnlyList<LeaveBalanceEntitlement>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task AgentCallingAccessibleLeaveRoute_AllowsValidSession()
    {
        var employeeId = Guid.NewGuid();
        var emptyRows = Array.Empty<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>();
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.ListByEmployeePageAsync(
                employeeId,
                null,
                null,
                null,
                1,
                10,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((emptyRows, 0));
        var hrClient = new Mock<ILeaveHrClient>();
        var sessionClient = new HttpClient(new SessionValidationHandler(HttpStatusCode.OK))
        {
            BaseAddress = new Uri("http://hr.test")
        };

        using var host = await CreateHostAsync(
            repository,
            hrClient,
            new FixedHttpClientFactory(sessionClient));
        using var client = host.GetTestClient();
        AddAgentHeaders(client, employeeId);

        var response = await client.GetAsync(
            "/api/v1/leave-requests/mine?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task AgentCallingUnlistedLeaveRoute_IsRejectedBeforeSessionValidation()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var sessionClient = new HttpClient(new SessionValidationHandler(HttpStatusCode.OK))
        {
            BaseAddress = new Uri("http://hr.test")
        };

        using var host = await CreateHostAsync(
            repository,
            hrClient,
            new FixedHttpClientFactory(sessionClient));
        using var client = host.GetTestClient();
        AddAgentHeaders(client, Guid.NewGuid());

        var response = await client.GetAsync(
            "/api/v1/leave-requests/not-an-guid/history");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private static void AddPermissionHeaders(HttpClient client, Guid employeeId)
    {
        client.DefaultRequestHeaders.Add("X-Test-Employee-Id", employeeId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Authz-Version", "1");
        client.DefaultRequestHeaders.Add("X-Test-Permissions", Permissions);
        client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "test-token");
    }

    private static void AddAgentHeaders(HttpClient client, Guid employeeId)
    {
        AddPermissionHeaders(client, employeeId);
        client.DefaultRequestHeaders.Add("X-Test-Token-Use", "agent");
    }

    private static async Task<IHost> CreateHostAsync(
        Mock<ILeaveRequestRepository> repository,
        Mock<ILeaveHrClient> hrClient,
        IHttpClientFactory? httpClientFactory = null)
    {
        var host = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services
                        .AddControllers()
                        .AddApplicationPart(typeof(LeaveRequestsController).Assembly);
                    services
                        .AddAuthentication(options =>
                        {
                            options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                            options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
                            options.DefaultForbidScheme = TestAuthenticationHandler.SchemeName;
                        })
                        .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                            TestAuthenticationHandler.SchemeName,
                            _ => { });
                    services.AddLeavePermissionAuthorization();
                    services.AddAgentAuthorization();
                    services.AddScoped<LeaveRequestService>();
                    services.AddScoped<LeaveBalanceService>();
                    services.AddSingleton<ILeaveRequestRepository>(repository.Object);
                    services.AddSingleton<ILeaveHrClient>(hrClient.Object);
                    services.AddSingleton<IHttpClientFactory>(
                        httpClientFactory ?? new FixedHttpClientFactory(
                            new HttpClient(new SessionValidationHandler(HttpStatusCode.OK))));
                    services.AddSingleton(TimeProvider.System);
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseAuthentication();
                    app.UseMiddleware<AgentAudienceGateMiddleware>();
                    app.UseAuthorization();
                    app.UseEndpoints(endpoints => endpoints.MapControllers());
                });
            });

        var builtHost = host.Build();
        await builtHost.StartAsync();
        return builtHost;
    }

    private sealed class TestAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "LeavePaginationIntegrationTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var employeeId = Request.Headers["X-Test-Employee-Id"].FirstOrDefault();
            var authzVersion = Request.Headers["X-Test-Authz-Version"].FirstOrDefault();
            var permissions = Request.Headers["X-Test-Permissions"].FirstOrDefault();
            var tokenUse = Request.Headers["X-Test-Token-Use"].FirstOrDefault();

            if (string.IsNullOrWhiteSpace(employeeId) ||
                string.IsNullOrWhiteSpace(authzVersion) ||
                string.IsNullOrWhiteSpace(permissions))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var claims = new List<Claim>
            {
                new Claim(ClaimTypes.NameIdentifier, employeeId),
                new Claim("authz_v", authzVersion),
                new Claim("perm", permissions)
            };
            if (!string.IsNullOrWhiteSpace(tokenUse))
                claims.Add(new Claim("token_use", tokenUse));
            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }

    private sealed class FixedHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class SessionValidationHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statusCode));
    }
}
