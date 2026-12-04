using System.Reflection;
using AgentService.Api.Services;
using ModelContextProtocol.Server;
using Xunit;

namespace AgentService.Tests;

public sealed class LeaveAgentToolsTests
{
    [Fact]
    public void CheckMyLeaveWindow_RequiresOneOfWorkingDaysOrEndDate()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.CheckMyLeaveWindow));
        Assert.NotNull(method);

        var parameters = method!.GetParameters();
        Assert.Equal("startDate", parameters[0].Name);
        Assert.Equal("workingDays", parameters[1].Name);
        Assert.Equal(typeof(int?), parameters[1].ParameterType);
        Assert.True(parameters[1].IsOptional);
        Assert.Equal("endDate", parameters[2].Name);
        Assert.Equal(typeof(string), parameters[2].ParameterType);
        Assert.True(parameters[2].IsOptional);
    }

    [Fact]
    public void GetMyLeaveRequests_UsesOptionalStatusAndLimit()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetMyLeaveRequests));
        Assert.NotNull(method);

        var parameters = method!.GetParameters();
        Assert.Equal("status", parameters[0].Name);
        Assert.Equal(typeof(string), parameters[0].ParameterType);
        Assert.True(parameters[0].IsOptional);
        Assert.Equal("limit", parameters[1].Name);
        Assert.Equal(typeof(int), parameters[1].ParameterType);
        Assert.True(parameters[1].IsOptional);
    }

    [Fact]
    public void ProposeCancelLeaveRequest_UsesLeaveRequestIdAndOptionalNote()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.ProposeCancelLeaveRequest));
        Assert.NotNull(method);

        var parameters = method!.GetParameters();
        Assert.Equal("leaveRequestId", parameters[0].Name);
        Assert.Equal(typeof(string), parameters[0].ParameterType);
        Assert.Equal("note", parameters[1].Name);
        Assert.Equal(typeof(string), parameters[1].ParameterType);
        Assert.True(parameters[1].IsOptional);
    }

    [Fact]
    public void ProposeCreateLeaveRequest_UsesCanonicalLeaveTypeCodeParameter()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.ProposeCreateLeaveRequest));
        Assert.NotNull(method);
        Assert.Equal("leaveTypeCode", method!.GetParameters()[0].Name);
        Assert.Equal(typeof(string), method.GetParameters()[0].ParameterType);
    }

    [Fact]
    public void ProposeCreateLeaveRequestAcceptsWorkingDaysOrEndDate()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.ProposeCreateLeaveRequest));
        Assert.NotNull(method);

        var parameters = method!.GetParameters();
        Assert.Equal("leaveTypeCode", parameters[0].Name);
        Assert.Equal("startDate", parameters[1].Name);
        Assert.Equal("reason", parameters[2].Name);
        Assert.Equal("workingDays", parameters[3].Name);
        Assert.Equal(typeof(int?), parameters[3].ParameterType);
        Assert.True(parameters[3].IsOptional);
        Assert.Equal("endDate", parameters[4].Name);
        Assert.Equal(typeof(string), parameters[4].ParameterType);
        Assert.True(parameters[4].IsOptional);
    }

    [Fact]
    public void ExposesOnlyTheSevenApprovedLeaveTools()
    {
        var toolNames = typeof(LeaveAgentTools)
            .GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Select(method => method.GetCustomAttribute<McpServerToolAttribute>()?.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            new[]
            {
                "check_my_leave_window",
                "check_working_day_calendar",
                "get_my_balances",
                "get_my_leave_requests",
                "get_today",
                "propose_cancel_leave_request",
                "propose_create_leave_request"
            },
            toolNames);
        Assert.DoesNotContain("find_leave_type", toolNames);
        Assert.DoesNotContain("calculate_numbers", toolNames);
    }
}
