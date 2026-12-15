using HrService.Api.Authorization;
using HrService.Api.Controllers;
using HrService.Api.Middleware;
using HrService.Application.Abstractions;
using HrService.Application.Dtos;
using HrService.Application.Services;
using HrService.Domain.Entities;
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
using System.Net.Http.Json;
using System.Security.Claims;
using Xunit;

namespace HrService.Tests;

public sealed class UserRoleApiIntegrationTests
{
    // Role HR legacy không được tự truy cập API quản lý role khi thiếu permission claim.
    [Fact]
    public async Task RolesEndpoint_RejectsLegacyHrRoleWithoutPermissionClaim()
    {
        using var host = await CreateHostAsync(
            new Mock<IUserRoleRepository>(),
            new Mock<IAuthorizationRepository>());
        using var client = host.GetTestClient();
        client.DefaultRequestHeaders.Add("X-Test-Role", "HR");

        var response = await client.GetAsync("/api/v1/roles");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    // Sau khi JWT policy pass, API vẫn phải kiểm tra permission hiện tại trong database để quyền bị thu hồi có hiệu lực.
    [Fact]
    public async Task RolesEndpoint_RechecksCurrentDatabasePermissionAfterJwtPolicyPasses()
    {
        var actorId = Guid.NewGuid();
        var userRoleRepository = new Mock<IUserRoleRepository>();
        var authorizationRepository = new Mock<IAuthorizationRepository>();
        authorizationRepository
            .Setup(item => item.GetEffectivePermissionScopesAsync(
                actorId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        using var host = await CreateHostAsync(userRoleRepository, authorizationRepository);
        using var client = host.GetTestClient();
        AddAuthorizationHeaders(
            client,
            actorId,
            """[{"p":"roles.manage","s":["All"]},{"p":"employees.read","s":["All"]},{"p":"leaves.read","s":["All"]},{"p":"leaves.create","s":["Self"]},{"p":"leaves.cancel","s":["Self"]},{"p":"leaves.decide","s":["All"]}]""");

        var response = await client.GetAsync("/api/v1/roles");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        userRoleRepository.Verify(
            item => item.ListActiveRolesAsync(It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // Caller đủ quyền chỉ nhận danh sách role đang hoạt động theo contract API.
    [Fact]
    public async Task RolesEndpoint_ReturnsActiveRolesForAuthorizedCaller()
    {
        var actorId = Guid.NewGuid();
        var userRoleRepository = new Mock<IUserRoleRepository>();
        var managerRole = new SecurityRole
        {
            Id = 4,
            Code = "Manager",
            Name = "Quản lý",
            Description = "Quản lý trực tiếp nhân viên.",
            IsSystem = true,
            IsActive = true
        };
        userRoleRepository
            .Setup(item => item.ListActiveRolesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([managerRole]);
        userRoleRepository
            .Setup(item => item.GetRolePermissionScopesAsync(
                managerRole.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new PermissionScopeGrant("employees.read", "Self"),
                new PermissionScopeGrant("employees.read", "Team"),
                new PermissionScopeGrant("leaves.read", "Self"),
                new PermissionScopeGrant("leaves.read", "Team"),
                new PermissionScopeGrant("leaves.create", "Self"),
                new PermissionScopeGrant("leaves.cancel", "Self"),
                new PermissionScopeGrant("leaves.decide", "Team")
            ]);
        var authorizationRepository = new Mock<IAuthorizationRepository>();
        authorizationRepository
            .Setup(item => item.GetEffectivePermissionScopesAsync(
                actorId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new PermissionScopeGrant("roles.manage", "All"),
                new PermissionScopeGrant("employees.read", "All"),
                new PermissionScopeGrant("leaves.read", "All"),
                new PermissionScopeGrant("leaves.create", "Self"),
                new PermissionScopeGrant("leaves.cancel", "Self"),
                new PermissionScopeGrant("leaves.decide", "All")
            ]);
        using var host = await CreateHostAsync(userRoleRepository, authorizationRepository);
        using var client = host.GetTestClient();
        AddAuthorizationHeaders(
            client,
            actorId,
            """[{"p":"roles.manage","s":["All"]}]""");

        var response = await client.GetAsync("/api/v1/roles");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("Manager", body, StringComparison.Ordinal);
        Assert.Contains("Quản lý", body, StringComparison.Ordinal);
        Assert.DoesNotContain("Auditor", body, StringComparison.Ordinal);
        Assert.DoesNotContain("HR", body, StringComparison.Ordinal);
    }

    // POST endpoint phải đi qua service policy và trả HTTP 201 khi cấp đúng Manager Team.
    [Fact]
    public async Task GrantEndpoint_CreatesOnlyAllowlistedManagerRole()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var managerRole = new SecurityRole
        {
            Id = 4,
            Code = "Manager",
            Name = "Quản lý",
            Description = "Quản lý trực tiếp nhân viên.",
            IsSystem = true,
            IsActive = true
        };
        var roleGrants = new[]
        {
            new PermissionScopeGrant("employees.read", "Self"),
            new PermissionScopeGrant("employees.read", "Team"),
            new PermissionScopeGrant("leaves.read", "Self"),
            new PermissionScopeGrant("leaves.read", "Team"),
            new PermissionScopeGrant("leaves.create", "Self"),
            new PermissionScopeGrant("leaves.cancel", "Self"),
            new PermissionScopeGrant("leaves.decide", "Team")
        };

        var userRoleRepository = new Mock<IUserRoleRepository>();
        userRoleRepository
            .Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        userRoleRepository
            .Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(managerRole);
        userRoleRepository
            .Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new UserRole
                {
                    Role = new SecurityRole
                    {
                        Id = 2,
                        Code = "Employee",
                        Name = "Nhân viên",
                        IsActive = true
                    }
                }
            ]);
        userRoleRepository
            .Setup(item => item.GetRolePermissionScopesAsync(
                managerRole.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(roleGrants);

        var authorizationRepository = new Mock<IAuthorizationRepository>();
        authorizationRepository
            .Setup(item => item.GetEffectivePermissionScopesAsync(
                actorId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new PermissionScopeGrant("roles.manage", "All"),
                ..roleGrants
            ]);

        var agentRepository = new Mock<IAgentRepository>();
        using var host = await CreateHostAsync(
            userRoleRepository,
            authorizationRepository,
            agentRepository);
        using var client = host.GetTestClient();
        AddAuthorizationHeaders(
            client,
            actorId,
            """[{"p":"roles.manage","s":["All"]},{"p":"employees.read","s":["Self","Team"]},{"p":"leaves.read","s":["Self","Team"]},{"p":"leaves.create","s":["Self"]},{"p":"leaves.cancel","s":["Self"]},{"p":"leaves.decide","s":["Team"]}]""");

        var response = await client.PostAsJsonAsync(
            $"/api/v1/employees/{targetId}/roles",
            new GrantUserRoleRequest("Manager", null));

        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("Manager", body, StringComparison.Ordinal);
        Assert.Contains("Quản lý", body, StringComparison.Ordinal);
        userRoleRepository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Once);
        userRoleRepository.Verify(item => item.Add(It.IsAny<AuthzAuditLog>()), Times.Once);
        agentRepository.Verify(
            item => item.RevokeSessionsAsync(
                targetId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static void AddAuthorizationHeaders(
        HttpClient client,
        Guid employeeId,
        string permissions)
    {
        client.DefaultRequestHeaders.Add("X-Test-Employee-Id", employeeId.ToString());
        client.DefaultRequestHeaders.Add("X-Test-Authz-Version", "1");
        client.DefaultRequestHeaders.Add("X-Test-Permissions", permissions);
    }

    private static async Task<IHost> CreateHostAsync(
        Mock<IUserRoleRepository> userRoleRepository,
        Mock<IAuthorizationRepository> authorizationRepository,
        Mock<IAgentRepository>? agentRepository = null)
    {
        var unitOfWork = new Mock<IUnitOfWork>();
        agentRepository ??= new Mock<IAgentRepository>();
        agentRepository
            .Setup(item => item.RevokeSessionsAsync(
                It.IsAny<Guid>(),
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        userRoleRepository
            .Setup(item => item.ExecuteSerializableTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                Func<CancellationToken, Task> operation,
                Func<CancellationToken, Task<bool>> _,
                CancellationToken token) => operation(token));

        var host = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    services
                        .AddControllers()
                        .AddApplicationPart(typeof(EmployeeRolesController).Assembly);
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
                    services.AddScoped<AuthorizationService>();
                    services.AddScoped<UserRoleService>();
                    services.AddSingleton<IUserRoleRepository>(userRoleRepository.Object);
                    services.AddSingleton<IAuthorizationRepository>(authorizationRepository.Object);
                    services.AddSingleton<IAgentRepository>(agentRepository.Object);
                    services.AddSingleton<IUnitOfWork>(unitOfWork.Object);
                    services.AddSingleton(TimeProvider.System);
                });
                webHost.Configure(app =>
                {
                    app.UseMiddleware<ExceptionHandlingMiddleware>();
                    app.UseRouting();
                    app.UseAuthentication();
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
        public const string SchemeName = "UserRoleIntegrationTest";

        protected override Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            var role = Request.Headers["X-Test-Role"].FirstOrDefault();
            var employeeIdValue = Request.Headers["X-Test-Employee-Id"].FirstOrDefault();
            var authzVersion = Request.Headers["X-Test-Authz-Version"].FirstOrDefault();
            var permissions = Request.Headers["X-Test-Permissions"].FirstOrDefault();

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

            var identity = new ClaimsIdentity(claims, SchemeName);
            var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName);
            return Task.FromResult(AuthenticateResult.Success(ticket));
        }
    }
}
