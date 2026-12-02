using HrService.Domain.Entities;

namespace HrService.Application.Abstractions;

public enum ConfirmAgentActionResult
{
    Confirmed,
    Cancelled,
    Expired,
    NotFound,
    AlreadyUsed,
    AmbiguousPending
}

public interface IAgentRepository
{
    Task<Employee?> GetActiveEmployeeAsync(
        Guid employeeId,
        CancellationToken cancellationToken = default);

    Task<AgentSession?> GetValidSessionAsync(
        Guid sid,
        Guid employeeId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task AddSessionAsync(
        AgentSession session,
        AuthzAuditLog auditLog,
        CancellationToken cancellationToken = default);

    Task RevokeSessionsAsync(
        Guid employeeId,
        DateTime revokedAtUtc,
        CancellationToken cancellationToken = default);

    Task AddPendingActionAsync(
        PendingAgentAction action,
        CancellationToken cancellationToken = default);

    Task<ConfirmAgentActionResult> ConfirmPendingActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<(ConfirmAgentActionResult Result, Guid? ActionId)> ConfirmSinglePendingActionAsync(
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<ConfirmAgentActionResult> CancelPendingActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<PendingAgentAction?> ClaimActionExecutionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        DateTime utcNow,
        DateTime staleExecutionBeforeUtc,
        CancellationToken cancellationToken = default);

    Task<PendingAgentAction?> GetActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default);

    Task<PendingAgentAction?> GetConfirmedActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default);

    Task<PendingAgentAction?> GetReplayableActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default);

    Task<bool> SetActionResultAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        bool succeeded,
        bool outcomeUnknown,
        int resultCode,
        Guid? leaveRequestId,
        CancellationToken cancellationToken = default);
}
