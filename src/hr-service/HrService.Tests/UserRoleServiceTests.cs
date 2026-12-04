using HrService.Application.Abstractions;
using HrService.Application.Common;
using HrService.Application.Dtos;
using HrService.Application.Services;
using HrService.Domain.Entities;
using Moq;
using Xunit;

namespace HrService.Tests;

public sealed class UserRoleServiceTests
{
    private static readonly DateTimeOffset Now =
        new(2026, 11, 30, 8, 0, 0, TimeSpan.Zero);

    private static readonly PermissionScopeGrant[] ManagerGrants =
    [
        new("employees.read", "Self"),
        new("employees.read", "Team"),
        new("leaves.read", "Self"),
        new("leaves.read", "Team"),
        new("leaves.create", "Self"),
        new("leaves.cancel", "Self"),
        new("leaves.decide", "Team")
    ];

    // Danh sách cấp quyền chỉ hiển thị Manager; HR và Auditor có phạm vi rộng không xuất hiện.
    [Fact]
    public async Task GetAvailableRolesAsync_ReturnsOnlySafeManagerRole()
    {
        var actorId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.ListActiveRolesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([manager, CreateRole("HR"), CreateRole("Auditor")]);
        repository.Setup(item => item.GetRolePermissionScopesAsync(
                manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ManagerGrants);

        var service = CreateService(
            repository,
            new Mock<IUnitOfWork>(),
            [..RoleManagerActorGrants(), ..ManagerGrants]);

        var roles = await service.GetAvailableRolesAsync(actorId);

        var role = Assert.Single(roles);
        Assert.Equal("Manager", role.Code);
    }

    // Có roles.manage nhưng thiếu một scope nghiệp vụ thì không hiển thị lựa chọn Manager.
    [Fact]
    public async Task GetAvailableRolesAsync_HidesManagerWhenActorCannotGrantEveryScope()
    {
        var actorId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.ListActiveRolesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([manager]);
        repository.Setup(item => item.GetRolePermissionScopesAsync(
                manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ManagerGrants);
        var actorGrants = RoleManagerActorGrants()
            .Concat(ManagerGrants.Where(grant => grant.Scope != "Team"))
            .ToArray();
        var service = CreateService(repository, new Mock<IUnitOfWork>(), actorGrants);

        var roles = await service.GetAvailableRolesAsync(actorId);

        Assert.Empty(roles);
    }

    // Chỉ nhân viên đã phân loại Manager, đang active và không có role đặc quyền khác mới được cấp Manager.
    [Fact]
    public async Task GrantAsync_AddsTeamScopedManagerAssignmentAndAudit()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        UserRole? addedAssignment = null;
        AuthzAuditLog? addedAudit = null;
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.GetRolePermissionScopesAsync(manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ManagerGrants);
        repository.Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                new UserRole { Role = CreateRole("Employee") }
            ]);
        repository.Setup(item => item.GetUnrevokedAssignmentAsync(
                targetId, manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync((UserRole?)null);
        repository.Setup(item => item.Add(It.IsAny<UserRole>()))
            .Callback<UserRole>(assignment => addedAssignment = assignment);
        repository.Setup(item => item.Add(It.IsAny<AuthzAuditLog>()))
            .Callback<AuthzAuditLog>(audit => addedAudit = audit);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(item => item.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);

        var agentRepository = new Mock<IAgentRepository>();
        agentRepository.Setup(item => item.RevokeSessionsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = CreateService(
            repository,
            unitOfWork,
            [..RoleManagerActorGrants(), ..ManagerGrants],
            agentRepository);

        var result = await service.GrantAsync(
            actorId,
            targetId,
            new GrantUserRoleRequest(" Manager ", null));

        Assert.Equal("Manager", result.RoleCode);
        agentRepository.Verify(item => item.RevokeSessionsAsync(
            targetId,
            Now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(targetId, addedAssignment?.EmployeeId);
        Assert.Equal(manager.Id, addedAssignment?.RoleId);
        Assert.Equal(actorId, addedAssignment?.GrantedByEmployeeId);
        Assert.Equal(Now.UtcDateTime, addedAssignment?.GrantedAtUtc);
        Assert.Null(addedAssignment?.ExpiresAtUtc);
        Assert.Equal("USER_ROLE_GRANTED", addedAudit?.Action);
        Assert.Equal(actorId, addedAudit?.ActorEmployeeId);
        Assert.Equal(targetId, addedAudit?.TargetEmployeeId);
        Assert.Equal("UserRole", addedAudit?.TargetType);
        Assert.NotNull(addedAudit?.AfterJson);
        unitOfWork.Verify(item => item.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.ExecuteSerializableTransactionAsync(
            It.IsAny<Func<CancellationToken, Task>>(),
            It.IsAny<Func<CancellationToken, Task<bool>>>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Không cấp quyền Manager cho nhân viên vẫn đang có phân loại hồ sơ là Employee.
    [Fact]
    public async Task GrantAsync_RejectsEmployeeWhoseProfileIsNotManager()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Employee, IsActive = true });
        var service = CreateService(
            repository,
            new Mock<IUnitOfWork>(),
            RoleManagerActorGrants());

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.GrantAsync(actorId, targetId, new GrantUserRoleRequest("Manager", null)));

        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
    }

    // API không chấp nhận HR, Auditor hoặc role bất kỳ khác dù người gọi có roles.manage.
    [Fact]
    public async Task GrantAsync_RejectsPrivilegedOrUnapprovedRole()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        var service = CreateService(
            repository,
            new Mock<IUnitOfWork>(),
            RoleManagerActorGrants());

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.GrantAsync(actorId, targetId, new GrantUserRoleRequest("HR", null)));

        repository.Verify(item => item.GetRoleByCodeAsync(
            It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
    }

    // Nếu catalog bị chỉnh để Manager có thêm scope/quyền All, service phải fail closed.
    [Fact]
    public async Task GrantAsync_RejectsManagerRoleWhenCatalogGrantsBroaderPermissions()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.GetRolePermissionScopesAsync(manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync([..ManagerGrants, new PermissionScopeGrant("employees.read", "All")]);
        repository.Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<UserRole>());
        var service = CreateService(
            repository,
            new Mock<IUnitOfWork>(),
            [..RoleManagerActorGrants(), ..ManagerGrants]);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.GrantAsync(actorId, targetId, new GrantUserRoleRequest("Manager", null)));

        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
    }

    // Không cộng dồn Manager lên người đang có role HR/Auditor hoặc role đặc quyền khác.
    [Fact]
    public async Task GrantAsync_RejectsManagerWhenTargetHasAnotherPrivilegedRole()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([new UserRole { Role = CreateRole("Auditor") }]);
        var service = CreateService(
            repository,
            new Mock<IUnitOfWork>(),
            [..RoleManagerActorGrants(), ..ManagerGrants]);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.GrantAsync(actorId, targetId, new GrantUserRoleRequest("Manager", null)));

        repository.Verify(item => item.GetRolePermissionScopesAsync(
            manager.Id, It.IsAny<CancellationToken>()), Times.Never);
        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
    }

    // Người gọi phải có đủ quyền quản lý cả các scope mà Manager được cấp.
    [Fact]
    public async Task GrantAsync_RejectsManagerWhenActorCannotGrantTeamScope()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.GetRolePermissionScopesAsync(manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ManagerGrants);
        repository.Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<UserRole>());
        var actorGrants = RoleManagerActorGrants()
            .Concat(ManagerGrants.Where(grant => grant.Scope != "Team"))
            .ToArray();
        var service = CreateService(repository, new Mock<IUnitOfWork>(), actorGrants);

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.GrantAsync(actorId, targetId, new GrantUserRoleRequest("Manager", null)));

        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
    }

    // Không tự gán quyền cho chính mình.
    [Fact]
    public async Task GrantAsync_RejectsSelfAssignment()
    {
        var actorId = Guid.NewGuid();
        var repository = new Mock<IUserRoleRepository>();
        var service = CreateService(repository, new Mock<IUnitOfWork>(), RoleManagerActorGrants());

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.GrantAsync(actorId, actorId, new GrantUserRoleRequest("Manager", null)));

        repository.Verify(
            item => item.GetEmployeeByIdAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // Manager không nhận thời hạn tự hết hạn để tránh một đội nhóm bị mất người duyệt bất ngờ.
    [Fact]
    public async Task GrantAsync_RejectsAutomaticExpirationForManager()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<UserRole>());
        var service = CreateService(
            repository,
            new Mock<IUnitOfWork>(),
            [..RoleManagerActorGrants(), ..ManagerGrants]);

        await Assert.ThrowsAsync<RequestValidationException>(() =>
            service.GrantAsync(
                actorId,
                targetId,
                new GrantUserRoleRequest("Manager", Now.AddDays(30))));

        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
    }

    // Gia hạn assignment Manager hết hạn trên chính row hiện tại và ghi lại trạng thái trước đó.
    [Fact]
    public async Task GrantAsync_RenewsExpiredManagerAssignmentWithoutIntroducingExpiry()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var existing = new UserRole
        {
            Id = 12,
            EmployeeId = targetId,
            RoleId = manager.Id,
            Role = manager,
            GrantedAtUtc = Now.AddDays(-60).UtcDateTime,
            ExpiresAtUtc = Now.AddDays(-1).UtcDateTime
        };
        AuthzAuditLog? audit = null;
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = targetId, Role = Role.Manager, IsActive = true });
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.GetRolePermissionScopesAsync(manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(ManagerGrants);
        repository.Setup(item => item.ListActiveAssignmentsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(Array.Empty<UserRole>());
        repository.Setup(item => item.GetUnrevokedAssignmentAsync(
                targetId, manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(existing);
        repository.Setup(item => item.Add(It.IsAny<AuthzAuditLog>()))
            .Callback<AuthzAuditLog>(value => audit = value);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(item => item.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        var service = CreateService(
            repository,
            unitOfWork,
            [..RoleManagerActorGrants(), ..ManagerGrants]);

        var result = await service.GrantAsync(
            actorId,
            targetId,
            new GrantUserRoleRequest("Manager", null));

        Assert.Equal("Manager", result.RoleCode);
        Assert.Equal(Now.UtcDateTime, existing.GrantedAtUtc);
        Assert.Null(existing.ExpiresAtUtc);
        Assert.Equal(actorId, existing.GrantedByEmployeeId);
        Assert.Null(existing.RevokedAtUtc);
        Assert.Equal("USER_ROLE_RENEWED", audit?.Action);
        Assert.Contains(Now.AddDays(-1).ToString("yyyy-MM-dd"), audit!.BeforeJson!);
        repository.Verify(item => item.Add(It.IsAny<UserRole>()), Times.Never);
        unitOfWork.Verify(item => item.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    // Không thu hồi Employee, HR hoặc Auditor qua giao diện HR thông thường.
    [Fact]
    public async Task RevokeAsync_RejectsRolesOutsideManagerAllowlist()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var repository = new Mock<IUserRoleRepository>();
        var service = CreateService(repository, new Mock<IUnitOfWork>(), RoleManagerActorGrants());

        await Assert.ThrowsAsync<ForbiddenException>(() =>
            service.RevokeAsync(actorId, targetId, "HR"));

        repository.Verify(item => item.GetEmployeeForUpdateByIdAsync(
            It.IsAny<Guid>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // Không thể thu hồi quyền Manager khi còn nhân viên trực thuộc.
    [Fact]
    public async Task RevokeAsync_RejectsManagerWithActiveDirectReports()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var repository = new Mock<IUserRoleRepository>();
        var employee = new Employee { Id = targetId, Role = Role.Manager, IsActive = true };
        repository.Setup(item => item.GetEmployeeForUpdateByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        repository.Setup(item => item.HasDirectReportsAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);
        var service = CreateService(repository, new Mock<IUnitOfWork>(), RoleManagerActorGrants());

        await Assert.ThrowsAsync<ConflictException>(() =>
            service.RevokeAsync(actorId, targetId, "Manager"));

        Assert.Equal(Role.Manager, employee.Role);
        repository.Verify(item => item.Add(It.IsAny<AuthzAuditLog>()), Times.Never);
    }

    // Thu hồi Manager khi không còn nhân viên trực thuộc phải cập nhật cả UserRole và Role legacy.
    [Fact]
    public async Task RevokeAsync_RevokesManagerAndSynchronizesLegacyEmployeeRole()
    {
        var actorId = Guid.NewGuid();
        var targetId = Guid.NewGuid();
        var manager = CreateRole("Manager");
        var employee = new Employee { Id = targetId, Role = Role.Manager, IsActive = true };
        var assignment = new UserRole
        {
            EmployeeId = targetId,
            RoleId = manager.Id,
            Role = manager,
            GrantedAtUtc = Now.AddDays(-20).UtcDateTime
        };
        AuthzAuditLog? audit = null;
        var repository = new Mock<IUserRoleRepository>();
        repository.Setup(item => item.GetEmployeeForUpdateByIdAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        repository.Setup(item => item.HasDirectReportsAsync(targetId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);
        repository.Setup(item => item.GetRoleByCodeAsync("Manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(manager);
        repository.Setup(item => item.GetUnrevokedAssignmentAsync(
                targetId, manager.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(assignment);
        repository.Setup(item => item.Add(It.IsAny<AuthzAuditLog>()))
            .Callback<AuthzAuditLog>(value => audit = value);
        var unitOfWork = new Mock<IUnitOfWork>();
        unitOfWork.Setup(item => item.SaveChangesAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(1);
        var agentRepository = new Mock<IAgentRepository>();
        agentRepository.Setup(item => item.RevokeSessionsAsync(
                targetId, It.IsAny<DateTime>(), It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = CreateService(repository, unitOfWork, RoleManagerActorGrants(), agentRepository);

        await service.RevokeAsync(actorId, targetId, "Manager");

        Assert.Equal(Now.UtcDateTime, assignment.RevokedAtUtc);
        Assert.Equal(actorId, assignment.RevokedByEmployeeId);
        Assert.Equal(Role.Employee, employee.Role);
        Assert.Equal("USER_ROLE_REVOKED", audit?.Action);
        agentRepository.Verify(item => item.RevokeSessionsAsync(
            targetId,
            Now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(actorId, audit?.ActorEmployeeId);
        Assert.Equal(targetId, audit?.TargetEmployeeId);
        Assert.NotNull(audit?.BeforeJson);
        Assert.NotNull(audit?.AfterJson);
        unitOfWork.Verify(item => item.SaveChangesAsync(It.IsAny<CancellationToken>()), Times.Once);
    }

    private static IReadOnlyList<PermissionScopeGrant> RoleManagerActorGrants() =>
        [new("roles.manage", "All")];

    private static UserRoleService CreateService(
        Mock<IUserRoleRepository> repository,
        Mock<IUnitOfWork> unitOfWork,
        IReadOnlyList<PermissionScopeGrant> actorGrants,
        Mock<IAgentRepository>? agentRepository = null)
    {
        repository
            .Setup(item => item.ExecuteSerializableTransactionAsync(
                It.IsAny<Func<CancellationToken, Task>>(),
                It.IsAny<Func<CancellationToken, Task<bool>>>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                Func<CancellationToken, Task> operation,
                Func<CancellationToken, Task<bool>> _,
                CancellationToken token) => operation(token));

        var authorizationRepository = new Mock<IAuthorizationRepository>();
        authorizationRepository
            .Setup(item => item.GetEffectivePermissionScopesAsync(
                It.IsAny<Guid>(),
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(actorGrants);

        agentRepository ??= new Mock<IAgentRepository>();
        agentRepository
            .Setup(item => item.RevokeSessionsAsync(
                It.IsAny<Guid>(),
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        return new UserRoleService(
            repository.Object,
            agentRepository.Object,
            new AuthorizationService(authorizationRepository.Object, new FixedTimeProvider(Now)),
            unitOfWork.Object,
            new FixedTimeProvider(Now));
    }

    private static SecurityRole CreateRole(string code) =>
        new()
        {
            Id = 10,
            Code = code,
            Name = code,
            IsSystem = true,
            IsActive = true,
            CreatedAtUtc = Now.UtcDateTime
        };

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
