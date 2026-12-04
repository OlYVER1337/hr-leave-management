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

    [Required]
    [StringLength(100, MinimumLength = 1)]
    public string LeaveTypeName { get; init; } = string.Empty;

    public DateOnly StartDate { get; init; }

    public DateOnly EndDate { get; init; }

    [Range(typeof(decimal), "0.01", "366")]
    public decimal WorkingDays { get; init; }

    [Required]
    [StringLength(1000, MinimumLength = 1)]
    public string Reason { get; init; } = string.Empty;
}

public sealed class CreatePendingLeaveCancellationActionRequest
{
    [Required]
    public Guid LeaveRequestId { get; init; }

    [Required]
    [StringLength(500, MinimumLength = 1)]
    public string Summary { get; init; } = string.Empty;

    [StringLength(1000)]
    public string? Note { get; init; }
}

public sealed class CreatePendingLeaveDecisionActionRequest
{
    [Required]
    public Guid LeaveRequestId { get; init; }

    [Required]
    [RegularExpression("^(approve|reject)$", ErrorMessage = "Decision must be approve or reject.")]
    public string Decision { get; init; } = string.Empty;

    [Required]
    [StringLength(500, MinimumLength = 1)]
    public string Summary { get; init; } = string.Empty;

    [StringLength(1000)]
    public string? Note { get; init; }
}

public sealed record PendingAgentActionResponse(
    Guid Id,
    string ActionType,
    string Summary,
    string Status,
    DateTime ExpiresAtUtc);

public sealed record AgentActionIdempotencyResponse(
    Guid Id,
    string ActionType,
    string Payload);

public sealed record AgentActionExecutionClaimResponse(
     Guid Id,
    string ActionType,
    string Payload,
    string Status,
    Guid? LeaveRequestId);

public sealed record AgentActionResultRequest(
    bool Succeeded,
    [Range(100, 599)] int ResultCode,
    bool OutcomeUnknown = false,
    Guid? LeaveRequestId = null);
