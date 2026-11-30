using HrService.Application.Dtos;
using HrService.Domain.Entities;

namespace HrService.Application.Abstractions;

public interface IUserRoleRepository
{
    Task<Employee?> GetEmployeeByIdAsync(
        Guid employeeId,
        CancellationToken cancellationToken = default);

    Task<Employee?> GetEmployeeForUpdateByIdAsync(
        Guid employeeId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SecurityRole>> ListActiveRolesAsync(
        CancellationToken cancellationToken = default);

    Task<SecurityRole?> GetRoleByCodeAsync(
        string roleCode,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<UserRole>> ListActiveAssignmentsAsync(
        Guid employeeId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<UserRole?> GetUnrevokedAssignmentAsync(
        Guid employeeId,
        int roleId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PermissionScopeGrant>> GetRolePermissionScopesAsync(
        int roleId,
        CancellationToken cancellationToken = default);

    Task<bool> HasDirectReportsAsync(
        Guid managerId,
        CancellationToken cancellationToken = default);

    Task<bool> HasOtherActiveRoleManagersAsync(
        Guid excludedEmployeeId,
        int excludedRoleId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    // Chạy toàn bộ thao tác đọc/ghi trong một transaction có retry, tránh mở transaction ngoài execution strategy.
    Task ExecuteSerializableTransactionAsync(
        Func<CancellationToken, Task> operation,
        Func<CancellationToken, Task<bool>> verifySucceeded,
        CancellationToken cancellationToken = default);

    void Add(UserRole assignment);
    void Add(AuthzAuditLog auditLog);
}
