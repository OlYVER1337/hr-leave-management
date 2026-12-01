using System.ComponentModel.DataAnnotations;

namespace HrService.Application.Dtos;

public sealed record AgentSessionResponse(
    string AgentToken,
    Guid Sid,
    DateTime ExpiresAtUtc);

public sealed class CreatePendingLeaveActionRequest
{
    [Range(1, int.MaxValue)]
    public int LeaveTypeId { get; init; }

    public DateOnly StartDate { get; init; }

    public DateOnly EndDate { get; init; }

    [Required]
    [StringLength(1000, MinimumLength = 1)]
    public string Reason { get; init; } = string.Empty;
}

public sealed record PendingAgentActionResponse(
    Guid Id,
    string ActionType,
    string Summary,
    string Status,
    DateTime ExpiresAtUtc);

public sealed record ConfirmedAgentActionResponse(
    Guid Id,
    string ActionType,
    string Payload);

public sealed record AgentActionResultRequest(
    bool Succeeded,
    [Range(100, 599)] int ResultCode);
