using System.Data;
using HrService.Application.Abstractions;
using HrService.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace HrService.Infrastructure.Persistence.Repositories;

public sealed class AgentRepository(HrDbContext context) : IAgentRepository
{
    public Task<Employee?> GetActiveEmployeeAsync(
        Guid employeeId,
        CancellationToken cancellationToken = default) =>
        context.Employees
            .AsNoTracking()
            .SingleOrDefaultAsync(
                employee => employee.Id == employeeId && employee.IsActive,
                cancellationToken);

    public Task<AgentSession?> GetValidSessionAsync(
        Guid sid,
        Guid employeeId,
        DateTime utcNow,
        CancellationToken cancellationToken = default) =>
        context.AgentSessions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                session => session.Sid == sid &&
                           session.EmployeeId == employeeId &&
                           session.RevokedAtUtc == null &&
                           session.ExpiresAtUtc > utcNow &&
                           session.Employee.IsActive,
                cancellationToken);

    public async Task AddSessionAsync(
        AgentSession session,
        AuthzAuditLog auditLog,
        CancellationToken cancellationToken = default)
    {
        context.AgentSessions.Add(session);
        context.AuthzAuditLogs.Add(auditLog);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task RevokeSessionsAsync(
        Guid employeeId,
        DateTime revokedAtUtc,
        CancellationToken cancellationToken = default)
    {
        await context.AgentSessions
            .Where(session => session.EmployeeId == employeeId && session.RevokedAtUtc == null)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(session => session.RevokedAtUtc, revokedAtUtc),
                cancellationToken);
    }

    public async Task AddPendingActionAsync(
        PendingAgentAction action,
        CancellationToken cancellationToken = default)
    {
        context.PendingAgentActions.Add(action);
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<ConfirmAgentActionResult> ConfirmPendingActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var updated = await context.PendingAgentActions
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid &&
                action.Status == AgentActionStatus.Pending &&
                action.ExpiresAtUtc > utcNow)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(action => action.Status, AgentActionStatus.Confirmed)
                    .SetProperty(action => action.ConfirmedAtUtc, utcNow),
                cancellationToken);
        if (updated == 1)
            return ConfirmAgentActionResult.Confirmed;

        var existing = await context.PendingAgentActions
            .AsNoTracking()
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid)
            .Select(action => new { action.Status, action.ExpiresAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
            return ConfirmAgentActionResult.NotFound;

        if (existing.Status == AgentActionStatus.Pending && existing.ExpiresAtUtc <= utcNow)
        {
            await context.PendingAgentActions
                .Where(action =>
                    action.Id == actionId &&
                    action.EmployeeId == employeeId &&
                    action.SessionSid == sid &&
                    action.Status == AgentActionStatus.Pending &&
                    action.ExpiresAtUtc <= utcNow)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(action => action.Status, AgentActionStatus.Expired),
                    cancellationToken);
            return ConfirmAgentActionResult.Expired;
        }

        return existing.Status == AgentActionStatus.Expired
            ? ConfirmAgentActionResult.Expired
            : ConfirmAgentActionResult.AlreadyUsed;
    }

    public async Task<(ConfirmAgentActionResult Result, Guid? ActionId)> ConfirmSinglePendingActionAsync(
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        await using var transaction = await context.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            cancellationToken);

        var pendingActions = await context.PendingAgentActions
            .Where(action =>
                action.EmployeeId == employeeId &&
                action.SessionSid == sid &&
                action.ActionType == "LEAVE_CREATE" &&
                action.Status == AgentActionStatus.Pending &&
                action.ExpiresAtUtc > utcNow)
            .Select(action => action.Id)
            .Take(2)
            .ToListAsync(cancellationToken);

        if (pendingActions.Count > 1)
        {
            await transaction.CommitAsync(cancellationToken);
            return (ConfirmAgentActionResult.AmbiguousPending, null);
        }

        if (pendingActions.Count == 0)
        {
            var expiredCount = await context.PendingAgentActions
                .Where(action =>
                    action.EmployeeId == employeeId &&
                    action.SessionSid == sid &&
                    action.ActionType == "LEAVE_CREATE" &&
                    action.Status == AgentActionStatus.Pending &&
                    action.ExpiresAtUtc <= utcNow)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(action => action.Status, AgentActionStatus.Expired),
                    cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return (
                expiredCount > 0 ? ConfirmAgentActionResult.Expired : ConfirmAgentActionResult.NotFound,
                null);
        }

        var actionId = pendingActions[0];
        var updated = await context.PendingAgentActions
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid &&
                action.Status == AgentActionStatus.Pending &&
                action.ExpiresAtUtc > utcNow)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(action => action.Status, AgentActionStatus.Confirmed)
                    .SetProperty(action => action.ConfirmedAtUtc, utcNow),
                cancellationToken);

        await transaction.CommitAsync(cancellationToken);
        return updated == 1
            ? (ConfirmAgentActionResult.Confirmed, actionId)
            : (ConfirmAgentActionResult.AlreadyUsed, null);
    }

    public async Task<ConfirmAgentActionResult> CancelPendingActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var updated = await context.PendingAgentActions
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid &&
                action.Status == AgentActionStatus.Pending &&
                action.ExpiresAtUtc > utcNow)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(action => action.Status, AgentActionStatus.Cancelled),
                cancellationToken);
        if (updated == 1)
            return ConfirmAgentActionResult.Cancelled;

        var existing = await context.PendingAgentActions
            .AsNoTracking()
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid)
            .Select(action => new { action.Status, action.ExpiresAtUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (existing is null)
            return ConfirmAgentActionResult.NotFound;

        if (existing.Status == AgentActionStatus.Pending && existing.ExpiresAtUtc <= utcNow)
        {
            await context.PendingAgentActions
                .Where(action =>
                    action.Id == actionId &&
                    action.EmployeeId == employeeId &&
                    action.SessionSid == sid &&
                    action.Status == AgentActionStatus.Pending &&
                    action.ExpiresAtUtc <= utcNow)
                .ExecuteUpdateAsync(
                    setters => setters.SetProperty(action => action.Status, AgentActionStatus.Expired),
                    cancellationToken);
            return ConfirmAgentActionResult.Expired;
        }

        return existing.Status == AgentActionStatus.Expired
            ? ConfirmAgentActionResult.Expired
            : ConfirmAgentActionResult.AlreadyUsed;
    }

    public async Task<PendingAgentAction?> ClaimActionExecutionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        DateTime staleExecutionBeforeUtc,
        CancellationToken cancellationToken = default)
    {
        // Chỉ một request đồng thời được chuyển Confirmed/OutcomeUnknown sang Executing.
        // Claim Executing cũ chỉ được lấy lại sau khi lease hết hạn; mọi lần gửi Leave đều
        // dùng cùng Idempotency-Key nên có thể đối soát an toàn sau timeout/crash.
        var updated = await context.PendingAgentActions
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid &&
                (action.Status == AgentActionStatus.Confirmed ||
                 action.Status == AgentActionStatus.OutcomeUnknown ||
                 (action.Status == AgentActionStatus.Executing &&
                  action.ExecutionStartedAtUtc.HasValue &&
                  action.ExecutionStartedAtUtc.Value <= staleExecutionBeforeUtc)))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(action => action.Status, AgentActionStatus.Executing)
                    .SetProperty(action => action.ExecutionStartedAtUtc, utcNow)
                    .SetProperty(action => action.ResultCode, (int?)null)
                    .SetProperty(action => action.LeaveRequestId, (Guid?)null),
                cancellationToken);

        if (updated != 1)
        {
            return null;
        }

        return await context.PendingAgentActions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                action => action.Id == actionId &&
                          action.EmployeeId == employeeId &&
                          action.SessionSid == sid &&
                          action.Status == AgentActionStatus.Executing &&
                          action.ExecutionStartedAtUtc == utcNow,
                cancellationToken);
    }

    public Task<PendingAgentAction?> GetActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default) =>
        context.PendingAgentActions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                action => action.Id == actionId &&
                          action.EmployeeId == employeeId &&
                          action.SessionSid == sid,
                cancellationToken);

    public Task<PendingAgentAction?> GetConfirmedActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default) =>
        context.PendingAgentActions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                action => action.Id == actionId &&
                          action.EmployeeId == employeeId &&
                          action.SessionSid == sid &&
                          action.Status == AgentActionStatus.Confirmed,
                cancellationToken);

    public Task<PendingAgentAction?> GetReplayableActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default) =>
        context.PendingAgentActions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                action => action.Id == actionId &&
                          action.EmployeeId == employeeId &&
                          action.SessionSid == sid &&
                          (action.Status == AgentActionStatus.Confirmed ||
                           (action.Status == AgentActionStatus.Succeeded && action.ResultCode == 201)),
                cancellationToken);

    public async Task<bool> SetActionResultAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        bool succeeded,
        int resultCode,
        CancellationToken cancellationToken = default)
    {
        var targetStatus = outcomeUnknown
            ? AgentActionStatus.OutcomeUnknown
            : succeeded
                ? AgentActionStatus.Succeeded
                : AgentActionStatus.Failed;
        var updated = await context.PendingAgentActions
            .Where(action =>
                action.Id == actionId &&
                action.EmployeeId == employeeId &&
                action.SessionSid == sid &&
                action.Status == AgentActionStatus.Executing)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(action => action.Status, targetStatus)
                    .SetProperty(action => action.ResultCode, resultCode)
                    .SetProperty(action => action.LeaveRequestId, leaveRequestId),
                cancellationToken);
        return updated == 1;
    }
}
