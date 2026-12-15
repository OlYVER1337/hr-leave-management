using System.Text.Json.Serialization;

namespace AgentService.Application;

[JsonConverter(typeof(JsonStringEnumConverter<AgentLeaveStatus>))]
public enum AgentLeaveStatus
{
    Pending,
    Approved,
    Rejected,
    Cancelled
}

[JsonConverter(typeof(JsonStringEnumConverter<AgentLeaveTypeCode>))]
public enum AgentLeaveTypeCode
{
    ANNUAL,
    SICK,
    UNPAID
}

[JsonConverter(typeof(JsonStringEnumConverter<AgentLeaveDecision>))]
public enum AgentLeaveDecision
{
    approve,
    reject
}

[JsonConverter(typeof(JsonStringEnumConverter<AgentEmployeeRole>))]
public enum AgentEmployeeRole
{
    HR,
    Manager,
    Employee
}
