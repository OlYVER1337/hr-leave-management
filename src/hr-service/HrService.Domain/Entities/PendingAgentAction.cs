namespace HrService.Domain.Entities;

public sealed class PendingAgentAction
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid EmployeeId { get; set; }
    public Guid SessionSid { get; set; }
    public string ActionType { get; set; } = string.Empty;
    public string Payload { get; set; } = string.Empty;
    public string Summary { get; set; } = string.Empty;
    public AgentActionStatus Status { get; set; } = AgentActionStatus.Pending;
    public DateTime ExpiresAtUtc { get; set; }
    public DateTime? ConfirmedAtUtc { get; set; }
    public DateTime? ExecutionStartedAtUtc { get; set; }
    public Guid? LeaveRequestId { get; set; }
    public int? ResultCode { get; set; }
}

public enum AgentActionStatus
{
    Pending,
    Confirmed,
    Executing,
    OutcomeUnknown,
    Cancelled,
    Expired,
    Succeeded,
    Failed
}
