using HrService.Api.Authorization;
using HrService.Api.Controllers;
using HrService.Api.Middleware;
using HrService.Application.Abstractions;
using HrService.Application.Dtos;
using HrService.Application.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Moq;
using System.Net;
using System.Security.Claims;
using System.Text;
using Xunit;

namespace HrService.Tests;

public sealed class ApiIntegrationTests
{
    // Endpoint danh sách nhân viên phải từ chối request không có bearer token.
    [Fact]
    public async Task EmployeeList_RequiresAuthentication()
    {
        using var host = await CreateHostAsync();
        using var client = host.GetTestClient();

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task AgentAccessibleEmployeeEndpoint_AllowsValidAgentSession()
    {
        var actorId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var agentRepository = new Mock<IAgentRepository>();
        agentRepository
            .Setup(repository => repository.GetValidSessionAsync(
                sid,
                actorId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrService.Domain.Entities.AgentSession
            {
                Sid = sid,
                EmployeeId = actorId,
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
            });

        var authorizationRepository = new Mock<IAuthorizationRepository>();
        authorizationRepository
            .Setup(repository => repository.GetEffectivePermissionScopesAsync(
                actorId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new PermissionScopeGrant("employees.read", "All")
            ]);

        var employeeRepository = new Mock<IEmployeeRepository>();
        employeeRepository
            .Setup(repository => repository.ListVisiblePageAsync(
                actorId, false, false, true, false,
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(),
                It.IsAny<bool?>(), It.IsAny<int?>(), It.IsAny<string>(),
                It.IsAny<bool>(), 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<HrService.Application.Abstractions.EmployeeReadModel>(), 0));

        using var host = await CreateHostAsync(
            employeeRepository,
            agentRepository: agentRepository,
            authorizationRepository: authorizationRepository);
        using var client = host.GetTestClient();
        AddAgentHeaders(
            client,
            actorId,
            sid,
            """[{"p":"employees.read","s":["All"]}]""");

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        agentRepository.Verify(repository => repository.GetValidSessionAsync(
            sid,
            actorId,
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task AgentAccessibleEmployeeEndpoint_RejectsRevokedAgentSession()
    {
        var actorId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var agentRepository = new Mock<IAgentRepository>();
        agentRepository
            .Setup(repository => repository.GetValidSessionAsync(
                sid,
                actorId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((HrService.Domain.Entities.AgentSession?)null);
        agentRepository
            .Setup(repository => repository.GetActiveEmployeeAsync(
                actorId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((HrService.Domain.Entities.Employee?)null);

        using var host = await CreateHostAsync(agentRepository: agentRepository);
        using var client = host.GetTestClient();
        AddAgentHeaders(
            client,
            actorId,
            sid,
            """[{"p":"employees.read","s":["All"]}]""");

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Kiểm tra page/pageSize thiếu, bằng 0 hoặc vượt giới hạn đều bị từ chối trước khi truy vấn.
    [Theory]
    [InlineData("")]
    [InlineData("?page=1")]
    [InlineData("?pageSize=10")]
    [InlineData("?page=0&pageSize=10")]
    [InlineData("?page=1&pageSize=101")]
    public async Task EmployeeList_RequiresValidPageAndPageSize(string query)
    {
        var employeeRepository = new Mock<IEmployeeRepository>();
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(
            client,
            Guid.NewGuid(),
            """[{"p":"employees.read","s":["All"]}]""");

        var response = await client.GetAsync($"/api/v1/employees{query}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        employeeRepository.Verify(
            repository => repository.ListVisiblePageAsync(
                It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(),
                It.IsAny<bool?>(), It.IsAny<int?>(), It.IsAny<string>(),
                It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // directReportsOnly dùng chung validation phân trang với danh sách nhân viên.
    [Theory]
    [InlineData("?directReportsOnly=true")]
    [InlineData("?directReportsOnly=true&page=1")]
    [InlineData("?directReportsOnly=true&pageSize=10")]
    [InlineData("?directReportsOnly=true&page=0&pageSize=10")]
    [InlineData("?directReportsOnly=true&page=1&pageSize=101")]
    public async Task EmployeeList_DirectReportsOnly_RequiresValidPageAndPageSize(string query)
    {
        var employeeRepository = new Mock<IEmployeeRepository>();
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, Guid.NewGuid(), """[{"p":"employees.read","s":["Team"]}]""");
        var response = await client.GetAsync($"/api/v1/employees{query}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        employeeRepository.Verify(repository => repository.ListVisiblePageAsync(
            It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
            It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(), It.IsAny<bool?>(),
            It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // directReportsOnly chỉ được dùng khi JWT thực sự cấp employees.read:Team.
    [Theory]
    [InlineData("""[{"p":"employees.read","s":["Self"]}]""")]
    [InlineData("""[{"p":"employees.read","s":["All"]}]""")]
    public async Task EmployeeList_DirectReportsOnly_RequiresTeamScope(string permissions)
    {
        var employeeRepository = new Mock<IEmployeeRepository>();
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, Guid.NewGuid(), permissions);
        var response = await client.GetAsync("/api/v1/employees?directReportsOnly=true&page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        employeeRepository.Verify(repository => repository.ListVisiblePageAsync(
            It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
            It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(), It.IsAny<bool?>(),
            It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    // Manager có Team scope dùng endpoint employees chung nhưng chỉ nhận direct reports.
    [Fact]
    public async Task EmployeeList_DirectReportsOnly_UsesVisiblePagedQueryWithTeamScope()
    {
        var actorId = Guid.NewGuid();
        var repository = new Mock<IEmployeeRepository>();
        repository.Setup(item => item.ListVisiblePageAsync(
            actorId, true, true, false, true, It.IsAny<string?>(),
            It.IsAny<HrService.Domain.Entities.Role?>(), It.IsAny<bool?>(), It.IsAny<int?>(),
            "fullName", false, 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<HrService.Application.Abstractions.EmployeeReadModel>(), 0));
        using var host = await CreateHostAsync(repository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, actorId, """[{"p":"employees.read","s":["Self","Team"]}]""");
        var response = await client.GetAsync("/api/v1/employees?directReportsOnly=true&page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("0", response.Headers.GetValues("X-Total-Count").Single());
        repository.Verify(item => item.ListVisiblePageAsync(
            actorId, true, true, false, true, It.IsAny<string?>(),
            It.IsAny<HrService.Domain.Entities.Role?>(), It.IsAny<bool?>(), It.IsAny<int?>(),
            "fullName", false, 1, 10, It.IsAny<CancellationToken>()), Times.Once);
    }

    // Xác nhận route lookup team cũ đã bị gỡ, tránh khôi phục API không còn caller.
    [Fact]
    public async Task EmployeeLookupTeamRoute_IsRemoved()
    {
        var employeeRepository = new Mock<IEmployeeRepository>();
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        var managerId = Guid.NewGuid();
        AddPermissionHeaders(
            client,
            managerId,
            """[{"p":"employees.read","s":["Team"]}]""");

        var response = await client.GetAsync(
            $"/api/v1/lookup/employees/{managerId}/team?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        employeeRepository.Verify(
            repository => repository.ListVisiblePageAsync(
                It.IsAny<Guid>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(), It.IsAny<bool>(),
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(), It.IsAny<bool?>(),
                It.IsAny<int?>(), It.IsAny<string>(), It.IsAny<bool>(), It.IsAny<int>(), It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // Route đội nhóm cũ được gỡ; direct reports dùng GET /employees?directReportsOnly=true.
    [Fact]
    public async Task CurrentEmployeeTeamRoute_IsRemoved()
    {
        using var host = await CreateHostAsync();
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, Guid.NewGuid(), """[{"p":"employees.read","s":["Team"]}]""");
        var response = await client.GetAsync("/api/v1/me/team?page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Role HR cũ không tự cấp quyền; request phải có permission claim hợp lệ.
    [Fact]
    public async Task EmployeeList_RejectsLegacyHrRoleWithoutPermissionClaim()
    {
        using var host = await CreateHostAsync();
        using var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "HR");

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Scope All quyết định phạm vi truy cập, không phụ thuộc role claim legacy.
    [Fact]
    public async Task EmployeeList_ReturnsAllEmployeesForAllScopeWithoutRoleClaim()
    {
        var actorId = Guid.NewGuid();
        var employeeRepository = new Mock<IEmployeeRepository>();
        employeeRepository
            .Setup(repository => repository.ListVisiblePageAsync(
                actorId, false, false, true, false,
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(),
                It.IsAny<bool?>(), It.IsAny<int?>(), It.IsAny<string>(),
                It.IsAny<bool>(), 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<HrService.Application.Abstractions.EmployeeReadModel>(), 0));
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, actorId, """[{"p":"employees.read","s":["All"]}]""");

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
        employeeRepository.Verify(
            repository => repository.ListVisiblePageAsync(
                actorId, false, false, true, false,
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(),
                It.IsAny<bool?>(), It.IsAny<int?>(), It.IsAny<string>(),
                It.IsAny<bool>(), 1, 10, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Xác nhận endpoint summary độc lập đã được gỡ vì overview trả summary cùng danh sách.
    [Fact]
    public async Task EmployeeSummaryRoute_IsRemoved()
    {
        using var host = await CreateHostAsync();
        using var client = host.GetTestClient();
        AddPermissionHeaders(
            client,
            Guid.NewGuid(),
            """[{"p":"employees.read","s":["All"]}]""");

        var response = await client.GetAsync("/api/v1/employees/summary");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Kết hợp quyền Self và Team chỉ trả nhân viên thuộc hai phạm vi được cấp.
    [Fact]
    public async Task EmployeeList_CombinesSelfAndTeamScopes()
    {
        var actorId = Guid.NewGuid();
        var employeeRepository = new Mock<IEmployeeRepository>();
        employeeRepository
            .Setup(repository => repository.ListVisiblePageAsync(
                actorId, true, true, false, false,
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(),
                It.IsAny<bool?>(), It.IsAny<int?>(), It.IsAny<string>(),
                It.IsAny<bool>(), 1, 10, It.IsAny<CancellationToken>()))
            .ReturnsAsync((Array.Empty<HrService.Application.Abstractions.EmployeeReadModel>(), 0));
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, actorId, """[{"p":"employees.read","s":["Self","Team"]}]""");

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        employeeRepository.Verify(
            repository => repository.ListVisiblePageAsync(
                actorId, true, true, false, false,
                It.IsAny<string?>(), It.IsAny<HrService.Domain.Entities.Role?>(),
                It.IsAny<bool?>(), It.IsAny<int?>(), It.IsAny<string>(),
                It.IsAny<bool>(), 1, 10, It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Department scope chưa hỗ trợ trong V1 nên không được mở rộng quyền đọc.
    [Fact]
    public async Task EmployeeList_RejectsUnsupportedDepartmentScope()
    {
        using var host = await CreateHostAsync();
        using var client = host.GetTestClient();
        AddPermissionHeaders(
            client,
            Guid.NewGuid(),
            """[{"p":"employees.read","s":["Department"]}]""");

        var response = await client.GetAsync("/api/v1/employees?page=1&pageSize=10");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Email không tồn tại phải trả Problem Details 401 mà không tiết lộ tài khoản.
    [Fact]
    public async Task Login_WithUnknownEmail_ReturnsProblemDetailsUnauthorized()
    {
        var employeeRepository = new Mock<IEmployeeRepository>();
        employeeRepository
            .Setup(repository => repository.GetActiveByEmailAsync(
                "unknown@example.com",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((HrService.Domain.Entities.Employee?)null);
        using var host = await CreateHostAsync(employeeRepository);
        using var client = host.GetTestClient();
        using var content = new StringContent(
            """{"email":"unknown@example.com","password":"some-password"}""",
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/v1/auth/login", content);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.StartsWith(
            "application/problem+json",
            response.Content.Headers.ContentType?.ToString(),
            StringComparison.OrdinalIgnoreCase);
    }

    // Refresh token phải nằm trong HttpOnly cookie; response body chỉ trả access token.
    [Fact]
    public async Task Login_SetsHttpOnlyRefreshCookieAndReturnsOnlyAccessToken()
    {
        var employee = new HrService.Domain.Entities.Employee
        {
            Email = "employee@example.com",
            FullName = "Test Employee",
            Role = HrService.Domain.Entities.Role.Employee
        };
        var employeeRepository = new Mock<IEmployeeRepository>();
        employeeRepository
            .Setup(repository => repository.GetActiveByEmailAsync(
                employee.Email,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        var passwordHasher = new Mock<IPasswordHasher>();
        passwordHasher.Setup(hasher => hasher.Verify(employee, "password")).Returns(true);
        var refreshTokenRepository = new Mock<IRefreshTokenRepository>();
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(work => work.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        var tokenGenerator = new Mock<IJwtTokenGenerator>();
        tokenGenerator
            .Setup(generator => generator.GenerateToken(
                employee,
                It.IsAny<HrService.Application.Dtos.EffectiveAuthorization>()))
            .Returns(new HrService.Application.Dtos.AuthenticationResponse(
                "access-token",
                DateTimeOffset.UtcNow.AddMinutes(15),
                employee.FullName,
                employee.Email,
                employee.Id,
                employee.Role.ToString()));

        using var host = await CreateHostAsync(
            employeeRepository,
            passwordHasher,
            refreshTokenRepository,
            unitOfWork,
            tokenGenerator);
        using var client = host.GetTestClient();
        using var content = new StringContent(
            """{"email":"employee@example.com","password":"password"}""",
            Encoding.UTF8,
            "application/json");

        var response = await client.PostAsync("/api/v1/auth/login", content);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains(
            response.Headers.GetValues("Set-Cookie"),
            cookie => cookie.Contains("HttpOnly", StringComparison.OrdinalIgnoreCase));
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("accessToken", body, StringComparison.Ordinal);
        Assert.DoesNotContain("refreshToken", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Logout_RevokesAgentSessionsForAuthenticatedEmployee()
    {
        var employeeId = Guid.NewGuid();
        var agentRepository = new Mock<IAgentRepository>();
        using var host = await CreateHostAsync(agentRepository: agentRepository);
        using var client = host.GetTestClient();
        AddPermissionHeaders(client, employeeId, "[]");

        var response = await client.PostAsync("/api/v1/auth/logout", content: null);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        agentRepository.Verify(item => item.RevokeSessionsAsync(
            employeeId,
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    private static void AddPermissionHeaders(
        HttpClient client,
        Guid employeeId,
        string permissions)
    {
        client.DefaultRequestHeaders.Add("X-Test-Employee-Id", employeeId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Authz-Version", "1");
        client.DefaultRequestHeaders.Add("X-Test-Permissions", permissions);
    }

    private static void AddAgentHeaders(
        HttpClient client,
        Guid employeeId,
        Guid sid,
        string permissions)
    {
        AddPermissionHeaders(client, employeeId, permissions);
        client.DefaultRequestHeaders.Add("X-Test-Token-Use", "agent");
        client.DefaultRequestHeaders.Add("X-Test-Sid", sid.ToString());
    }

    private static async Task<IHost> CreateHostAsync(
        Mock<IEmployeeRepository>? employeeRepository = null,
        Mock<IPasswordHasher>? passwordHasher = null,
        Mock<IRefreshTokenRepository>? refreshTokenRepository = null,
        Mock<IUnitOfWork>? unitOfWork = null,
        Mock<IJwtTokenGenerator>? tokenGenerator = null,
        Mock<IAgentRepository>? agentRepository = null,
        Mock<IAuthorizationRepository>? authorizationRepository = null)
    {
        employeeRepository ??= new Mock<IEmployeeRepository>();
        var departmentRepository = new Mock<IDepartmentRepository>();
        var leaveCatalogRepository = new Mock<ILeaveCatalogRepository>();
        var authorizationRepositoryWasProvided = authorizationRepository is not null;
        authorizationRepository ??= new Mock<IAuthorizationRepository>();
        agentRepository ??= new Mock<IAgentRepository>();
        var userRoleRepository = new Mock<IUserRoleRepository>();
        if (!authorizationRepositoryWasProvided)
        {
            authorizationRepository
                .Setup(repository => repository.GetEffectivePermissionScopesAsync(
                    It.IsAny<Guid>(),
                    It.IsAny<DateTime>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
        }
        var cache = new Mock<ILeaveCatalogCache>();
        unitOfWork ??= new Mock<IUnitOfWork>();
        unitOfWork
            .Setup(work => work.ExecuteInTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<CancellationToken>()))
            .Returns<Func<CancellationToken, Task>, CancellationToken>(
                (operation, ct) => operation(ct));
        passwordHasher ??= new Mock<IPasswordHasher>();
        refreshTokenRepository ??= new Mock<IRefreshTokenRepository>();
        tokenGenerator ??= new Mock<IJwtTokenGenerator>();

        var host = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services
                        .AddControllers()
                        .AddApplicationPart(typeof(EmployeesController).Assembly);
                    services.AddAuthentication(options =>
                    {
                        options.DefaultAuthenticateScheme = TestAuthenticationHandler.SchemeName;
                        options.DefaultChallengeScheme = TestAuthenticationHandler.SchemeName;
                        options.DefaultForbidScheme = TestAuthenticationHandler.SchemeName;
                    })
                    .AddScheme<AuthenticationSchemeOptions, TestAuthenticationHandler>(
                        TestAuthenticationHandler.SchemeName,
                        _ => { });
                    services.AddPermissionAuthorization();
                    services.AddAgentAuthorization();
                    services.AddScoped<DepartmentService>();
                    services.AddScoped<EmployeeService>();
                    services.AddScoped<LeaveCatalogService>();
                    services.AddScoped<HrService.Application.Services.AuthorizationService>();
                    services.AddScoped<HrService.Application.Services.AuthenticationService>();
                    services.AddScoped<AgentSessionService>();
                    services.AddSingleton<IEmployeeRepository>(employeeRepository.Object);
                    services.AddSingleton<IDepartmentRepository>(departmentRepository.Object);
                    services.AddSingleton<ILeaveCatalogRepository>(leaveCatalogRepository.Object);
                    services.AddSingleton<IAuthorizationRepository>(authorizationRepository.Object);
                    services.AddSingleton<IAgentRepository>(agentRepository.Object);
                    services.AddSingleton(new HrService.Application.Dtos.AgentOptions());
                    services.AddSingleton<IUserRoleRepository>(userRoleRepository.Object);
                    services.AddSingleton<ILeaveCatalogCache>(cache.Object);
                    services.AddSingleton<IUnitOfWork>(unitOfWork.Object);
                    services.AddSingleton<IPasswordHasher>(passwordHasher.Object);
                    services.AddSingleton<IRefreshTokenRepository>(refreshTokenRepository.Object);
                    services.AddSingleton<IJwtTokenGenerator>(tokenGenerator.Object);
                    services.AddSingleton(TimeProvider.System);
                });
                webHost.Configure(app =>
                {
                    app.UseMiddleware<ExceptionHandlingMiddleware>();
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
        System.Text.Encodings.Web.UrlEncoder encoder)
        : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
    {
        public const string SchemeName = "IntegrationTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault();
            var employeeIdValue = Request.Headers["X-Test-Employee-Id"].FirstOrDefault();
            var authzVersion = Request.Headers["X-Test-Authz-Version"].FirstOrDefault();
            var permissions = Request.Headers["X-Test-Permissions"].FirstOrDefault();
            var tokenUse = Request.Headers["X-Test-Token-Use"].FirstOrDefault();
            var sid = Request.Headers["X-Test-Sid"].FirstOrDefault();

            if (string.IsNullOrWhiteSpace(role) &&
                string.IsNullOrWhiteSpace(employeeIdValue) &&
                string.IsNullOrWhiteSpace(authzVersion) &&
                string.IsNullOrWhiteSpace(permissions))
            {
                return Task.FromResult(AuthenticateResult.NoResult());
            }

            var employeeId = Guid.TryParse(employeeIdValue, out var parsedEmployeeId)
                ? parsedEmployeeId
                : Guid.NewGuid();
            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, employeeId.ToString())
            };

            if (!string.IsNullOrWhiteSpace(role))
                claims.Add(new Claim(ClaimTypes.Role, role));
            if (!string.IsNullOrWhiteSpace(authzVersion))
                claims.Add(new Claim("authz_v", authzVersion));
            if (!string.IsNullOrWhiteSpace(permissions))
                claims.Add(new Claim("perm", permissions));
            if (!string.IsNullOrWhiteSpace(tokenUse))
                claims.Add(new Claim("token_use", tokenUse));
            if (!string.IsNullOrWhiteSpace(sid))
                claims.Add(new Claim("sid", sid));

            var identity = new ClaimsIdentity(claims, SchemeName);
            var principal = new ClaimsPrincipal(identity);
            var ticket = new AuthenticationTicket(principal, SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
