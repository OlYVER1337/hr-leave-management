using System.Text.Json;
using HrService.Application.Abstractions;
using HrService.Application.Common;
using HrService.Application.Dtos;
using HrService.Domain.Entities;

namespace HrService.Application.Services;

public sealed class UserRoleService(
    IUserRoleRepository userRoleRepository,
    IAgentRepository agentRepository,
    AuthorizationService authorizationService,
    IUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    // Chỉ cho cấp vai trò Quản lý theo phạm vi Team trong giao diện nghiệp vụ.
    // HR và Auditor có quyền toàn công ty nên không nằm trong danh sách tự cấp.
    private static readonly HashSet<string> ManagerRoleScopes = new(StringComparer.OrdinalIgnoreCase)
    {
        "employees.read:Self",
        "employees.read:Team",
        "leaves.read:Self",
        "leaves.read:Team",
        "leaves.create:Self",
        "leaves.cancel:Self",
        "leaves.decide:Team"
    };

    public async Task<IReadOnlyList<RoleOptionResponse>> GetAvailableRolesAsync(
        Guid actorId,
        CancellationToken cancellationToken = default)
    {
        var actorAuthorization = await RequireRoleManagementAsync(actorId, cancellationToken);

        var roles = await userRoleRepository.ListActiveRolesAsync(cancellationToken);
        var availableRoles = new List<RoleOptionResponse>();

        foreach (var role in roles)
        {
            if (!string.Equals(role.Code, "Manager", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var grants = await userRoleRepository.GetRolePermissionScopesAsync(role.Id, cancellationToken);
            if (!IsSafeManagerRole(role.Code, grants) ||
                !CanGrantEveryScope(actorAuthorization, grants))
            {
                continue;
            }

            availableRoles.Add(new RoleOptionResponse(
                role.Code,
                role.Name,
                role.Description,
                role.IsSystem));
        }

        return availableRoles;
    }

    public async Task<IReadOnlyList<UserRoleAssignmentResponse>> GetEmployeeRolesAsync(
        Guid actorId,
        Guid employeeId,
        CancellationToken cancellationToken = default)
    {
        await RequireRoleManagementAsync(actorId, cancellationToken);
        await RequireEmployeeAsync(employeeId, cancellationToken);

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var assignments = await userRoleRepository.ListActiveAssignmentsAsync(
            employeeId,
            now,
            cancellationToken);

        return assignments.Select(ToResponse).ToArray();
    }

    public async Task<UserRoleAssignmentResponse> GrantAsync(
        Guid actorId,
        Guid employeeId,
        GrantUserRoleRequest request,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        int? managerRoleId = null;
        UserRoleAssignmentResponse? response = null;

        await userRoleRepository.ExecuteSerializableTransactionAsync(
            async token =>
            {
                var actorAuthorization = await RequireRoleManagementAsync(actorId, token);
                EnsureNotSelf(actorId, employeeId);

                var employee = await RequireEmployeeAsync(employeeId, token);
                if (!employee.IsActive)
                {
                    throw new ConflictException("Cannot assign a role to an inactive employee.");
                }

                // Manager RBAC phải khớp phân loại Manager của hồ sơ nhân viên.
                if (employee.Role != Role.Manager)
                {
                    throw new ForbiddenException(
                        "Chỉ nhân viên đã được phân loại Quản lý mới được cấp vai trò Manager.");
                }

                var roleCode = request.RoleCode?.Trim();
                if (string.IsNullOrWhiteSpace(roleCode) || roleCode.Length > 50)
                {
                    throw ValidationError(
                        "roleCode",
                        "Role code is required and cannot exceed 50 characters.");
                }

                if (!string.Equals(roleCode, "Manager", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ForbiddenException(
                        "Chỉ được cấp vai trò Manager có phạm vi Team từ màn hình nhân sự.");
                }

                var role = await userRoleRepository.GetRoleByCodeAsync(roleCode, token);
                if (role is null || !role.IsActive)
                {
                    throw new NotFoundException($"Active role '{roleCode}' was not found.");
                }

                managerRoleId = role.Id;

                var activeAssignments = await userRoleRepository.ListActiveAssignmentsAsync(
                    employeeId,
                    now,
                    token);
                if (activeAssignments.Any(assignment =>
                        !string.Equals(assignment.Role.Code, "Employee", StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(assignment.Role.Code, "Manager", StringComparison.OrdinalIgnoreCase)))
                {
                    throw new ForbiddenException(
                        "Không thể cấp thêm quyền Quản lý khi nhân viên đang có vai trò đặc quyền khác.");
                }

                if (request.ExpiresAtUtc.HasValue)
                {
                    throw ValidationError(
                        "expiresAtUtc",
                        "Vai trò Manager được cấp không thời hạn; cần thu hồi thủ công sau khi bàn giao đội nhóm.");
                }

                var targetGrants = await userRoleRepository.GetRolePermissionScopesAsync(
                    role.Id,
                    token);
                if (!IsSafeManagerRole(role.Code, targetGrants))
                {
                    throw new ForbiddenException(
                        "Vai trò Manager hiện có quyền ngoài phạm vi Team cho phép; không thể cấp tự động.");
                }

                EnsureGrantDoesNotEscalate(actorAuthorization, targetGrants);

                var existing = await userRoleRepository.GetUnrevokedAssignmentAsync(
                    employeeId,
                    role.Id,
                    token);

                if (existing is not null &&
                    (!existing.ExpiresAtUtc.HasValue || existing.ExpiresAtUtc.Value > now))
                {
                    throw new ConflictException(
                        $"Employee already has the active role '{role.Code}'.");
                }

                string? beforeJson = null;
                var auditAction = "USER_ROLE_GRANTED";
                UserRole assignment;

                if (existing is not null)
                {
                    // Khôi phục assignment hết hạn; lưu trạng thái trước trong audit.
                    beforeJson = SerializeAssignment(existing);
                    existing.GrantedByEmployeeId = actorId;
                    existing.GrantedAtUtc = now;
                    existing.ExpiresAtUtc = null;
                    existing.RevokedByEmployeeId = null;
                    existing.RevokedAtUtc = null;
                    assignment = existing;
                    auditAction = "USER_ROLE_RENEWED";
                }
                else
                {
                    assignment = new UserRole
                    {
                        EmployeeId = employeeId,
                        RoleId = role.Id,
                        GrantedByEmployeeId = actorId,
                        GrantedAtUtc = now,
                        ExpiresAtUtc = null
                    };
                    userRoleRepository.Add(assignment);
                }

                userRoleRepository.Add(CreateAuditLog(
                    actorId,
                    employeeId,
                    auditAction,
                    $"{employeeId:N}:{role.Code}",
                    beforeJson,
                    SerializeAssignment(role, assignment),
                    now));

                await unitOfWork.SaveChangesAsync(token);
                await agentRepository.RevokeSessionsAsync(employeeId, now, token);
                response = ToResponse(role, assignment);
            },
            async token =>
            {
                if (!managerRoleId.HasValue)
                {
                    return false;
                }

                var persisted = await userRoleRepository.GetUnrevokedAssignmentAsync(
                    employeeId,
                    managerRoleId.Value,
                    token);

                return persisted is not null &&
                    persisted.GrantedAtUtc == now &&
                    persisted.GrantedByEmployeeId == actorId &&
                    persisted.ExpiresAtUtc is null;
            },
            cancellationToken);

        return response
            ?? throw new InvalidOperationException("Manager role assignment completed without a response.");
    }

    public async Task RevokeAsync(
        Guid actorId,
        Guid employeeId,
        string roleCode,
        CancellationToken cancellationToken = default)
    {
        int? managerRoleId = null;

        await userRoleRepository.ExecuteSerializableTransactionAsync(
            async token =>
            {
                await RequireRoleManagementAsync(actorId, token);
                EnsureNotSelf(actorId, employeeId);

                var normalizedRoleCode = roleCode?.Trim();
                if (string.IsNullOrWhiteSpace(normalizedRoleCode) ||
                    !string.Equals(normalizedRoleCode, "Manager", StringComparison.OrdinalIgnoreCase))
                {
                    throw new ForbiddenException(
                        "Từ màn hình nhân sự chỉ được thu hồi vai trò Manager; không được thu hồi Employee, HR hoặc Auditor.");
                }

                var employee = await userRoleRepository.GetEmployeeForUpdateByIdAsync(
                    employeeId,
                    token)
                    ?? throw new NotFoundException($"Employee with id '{employeeId}' was not found.");

                // Không để đội nhóm mất người có quyền duyệt khi còn báo cáo trực tiếp.
                if (await userRoleRepository.HasDirectReportsAsync(employeeId, token))
                {
                    throw new ConflictException(
                        "Không thể thu hồi vai trò Manager khi nhân viên còn nhân viên báo cáo trực tiếp. Hãy bàn giao đội nhóm trước.");
                }

                var role = await userRoleRepository.GetRoleByCodeAsync(
                    normalizedRoleCode,
                    token);
                if (role is null)
                {
                    throw new NotFoundException($"Role '{normalizedRoleCode}' was not found.");
                }

                managerRoleId = role.Id;
                var assignment = await userRoleRepository.GetUnrevokedAssignmentAsync(
                    employeeId,
                    role.Id,
                    token);
                if (assignment is null)
                {
                    throw new NotFoundException(
                        $"Employee does not have an unrevoked assignment for role '{role.Code}'.");
                }

                var now = timeProvider.GetUtcNow().UtcDateTime;
                var beforeJson = SerializeAssignment(assignment);
                assignment.RevokedByEmployeeId = actorId;
                assignment.RevokedAtUtc = now;

                // Đồng bộ Role legacy cùng transaction với việc thu hồi RBAC.
                if (employee.Role == Role.Manager)
                {
                    employee.Role = Role.Employee;
                }

                userRoleRepository.Add(CreateAuditLog(
                    actorId,
                    employeeId,
                    "USER_ROLE_REVOKED",
                    $"{employeeId:N}:{role.Code}",
                    beforeJson,
                    SerializeAssignment(assignment),
                    now));

                await unitOfWork.SaveChangesAsync(token);
                await agentRepository.RevokeSessionsAsync(employeeId, now, token);
            },
            async token =>
            {
                if (!managerRoleId.HasValue)
                {
                    return false;
                }

                var persisted = await userRoleRepository.GetUnrevokedAssignmentAsync(
                    employeeId,
                    managerRoleId.Value,
                    token);

                return persisted is null;
            },
            cancellationToken);
    }

    private async Task<EffectiveAuthorization> RequireRoleManagementAsync(
        Guid actorId,
        CancellationToken cancellationToken)
    {
        if (actorId == Guid.Empty)
        {
            throw new ForbiddenException();
        }

        // Re-read from HR_DB for every management operation. A stale JWT claim
        // must not be enough to grant or revoke roles after the actor loses access.
        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            actorId,
            cancellationToken);

        if (!authorization.HasScope("roles.manage", "All"))
        {
            throw new ForbiddenException();
        }

        return authorization;
    }

    private async Task<Employee> RequireEmployeeAsync(
        Guid employeeId,
        CancellationToken cancellationToken)
    {
        if (employeeId == Guid.Empty)
        {
            throw new NotFoundException("Employee was not found.");
        }

        return await userRoleRepository.GetEmployeeByIdAsync(employeeId, cancellationToken)
            ?? throw new NotFoundException($"Employee with id '{employeeId}' was not found.");
    }

    private static void EnsureNotSelf(Guid actorId, Guid targetEmployeeId)
    {
        if (actorId == targetEmployeeId)
        {
            throw new ForbiddenException("You cannot grant or revoke roles for your own account.");
        }
    }

    private static bool IsSafeManagerRole(
        string roleCode,
        IReadOnlyList<PermissionScopeGrant> grants)
    {
        if (!string.Equals(roleCode, "Manager", StringComparison.OrdinalIgnoreCase) || grants.Count == 0)
        {
            return false;
        }

        // Yêu cầu chính xác bộ quyền đã thiết kế: thiếu hoặc thêm bất kỳ grant nào
        // đều fail closed cho tới khi allowlist được rà soát và cập nhật rõ ràng.
        var keys = grants
            .Select(grant => $"{grant.PermissionCode}:{grant.Scope}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return ManagerRoleScopes.SetEquals(keys);
    }

    private static bool CanGrantEveryScope(
        EffectiveAuthorization actorAuthorization,
        IReadOnlyList<PermissionScopeGrant> targetGrants) =>
        targetGrants.All(grant =>
        {
            var actorScopes = actorAuthorization.GetScopes(grant.PermissionCode);
            return actorScopes.Contains(grant.Scope, StringComparer.OrdinalIgnoreCase) ||
                   actorScopes.Contains("All", StringComparer.OrdinalIgnoreCase);
        });

    private static void EnsureGrantDoesNotEscalate(
        EffectiveAuthorization actorAuthorization,
        IReadOnlyList<PermissionScopeGrant> targetGrants)
    {
        foreach (var grant in targetGrants)
        {
            if (!CanGrantEveryScope(actorAuthorization, [grant]))
            {
                throw new ForbiddenException(
                    $"You cannot grant role permissions beyond your own access ({grant.PermissionCode}:{grant.Scope}).");
            }
        }
    }

    private static UserRoleAssignmentResponse ToResponse(UserRole assignment) =>
        ToResponse(assignment.Role, assignment);

    private static UserRoleAssignmentResponse ToResponse(
        SecurityRole role,
        UserRole assignment) =>
        new(
            role.Code,
            role.Name,
            assignment.GrantedAtUtc,
            assignment.ExpiresAtUtc,
            assignment.GrantedByEmployeeId);

    private static string SerializeAssignment(UserRole assignment) =>
        JsonSerializer.Serialize(new
        {
            assignment.Id,
            assignment.EmployeeId,
            RoleCode = assignment.Role.Code,
            assignment.GrantedByEmployeeId,
            assignment.GrantedAtUtc,
            assignment.ExpiresAtUtc,
            assignment.RevokedByEmployeeId,
            assignment.RevokedAtUtc
        });

    private static string SerializeAssignment(SecurityRole role, UserRole assignment) =>
        JsonSerializer.Serialize(new
        {
            assignment.Id,
            assignment.EmployeeId,
            RoleCode = role.Code,
            assignment.GrantedByEmployeeId,
            assignment.GrantedAtUtc,
            assignment.ExpiresAtUtc,
            assignment.RevokedByEmployeeId,
            assignment.RevokedAtUtc
        });

    private static AuthzAuditLog CreateAuditLog(
        Guid actorId,
        Guid targetEmployeeId,
        string action,
        string targetId,
        string? beforeJson,
        string? afterJson,
        DateTime createdAtUtc) =>
        new()
        {
            ActorEmployeeId = actorId,
            TargetEmployeeId = targetEmployeeId,
            Action = action,
            TargetType = "UserRole",
            TargetId = targetId,
            BeforeJson = beforeJson,
            AfterJson = afterJson,
            CreatedAtUtc = createdAtUtc
        };

    private static RequestValidationException ValidationError(string field, string message) =>
        new(new Dictionary<string, string[]>
        {
            [field] = [message]
        });
}
