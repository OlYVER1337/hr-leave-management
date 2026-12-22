using System.ComponentModel;
using System.Reflection;
using AgentService.Api.Services;
using AgentService.Application;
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
    public void GetEmployeeSummary_ExposesOptionalDepartmentRoleAndStatusFilters()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetEmployeeSummary));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("departmentName", parameters[0].Name);
        Assert.Equal("role", parameters[1].Name);
        Assert.Equal("isActive", parameters[2].Name);
        Assert.All(parameters.Take(4), parameter => Assert.True(parameter.IsOptional));
        Assert.Equal("groupByDepartment", parameters[3].Name);
        Assert.Equal(typeof(bool), parameters[3].ParameterType);
        Assert.Equal(typeof(CancellationToken), parameters[4].ParameterType);
        Assert.True(parameters[4].IsOptional);
        Assert.Equal(typeof(AgentEmployeeRole?), parameters[1].ParameterType);
    }

    [Fact]
    public void ListManagedEmployees_ExposesLimitAndActiveFilter()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.ListManagedEmployees));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("limit", parameters[0].Name);
        Assert.Equal(10, parameters[0].DefaultValue);
        Assert.Equal(typeof(int), parameters[0].ParameterType);
        Assert.Equal("isActive", parameters[1].Name);
        Assert.Equal(typeof(bool?), parameters[1].ParameterType);
        Assert.Equal("page", parameters[4].Name);
        Assert.Equal(1, parameters[4].DefaultValue);
    }

    [Fact]
    public void GetLeaveRequestSummary_ExposesOptionalDateRangeFilters()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetLeaveRequestSummary));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("fromDate", parameters[0].Name);
        Assert.Equal("toDate", parameters[1].Name);
        Assert.True(parameters[0].IsOptional);
        Assert.True(parameters[1].IsOptional);
        Assert.Equal("status", parameters[2].Name);
        Assert.True(parameters[2].IsOptional);
        Assert.Equal(typeof(CancellationToken), parameters[3].ParameterType);
        Assert.Equal(typeof(AgentLeaveStatus?), parameters[2].ParameterType);
    }

    [Fact]
    public void GetPendingLeaveApprovals_UsesOptionalLimit()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetPendingLeaveApprovals));
        Assert.NotNull(method);
        Assert.Equal("limit", method!.GetParameters()[0].Name);
        Assert.True(method.GetParameters()[0].IsOptional);
    }

    [Fact]
    public void ProposeApproveLatestLeaveRequest_RequiresNoBusinessArguments()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.ProposeApproveLatestLeaveRequest));
        Assert.NotNull(method);
        var parameter = Assert.Single(method!.GetParameters());
        Assert.Equal(typeof(CancellationToken), parameter.ParameterType);
        Assert.True(parameter.IsOptional);
    }

    [Fact]
    public void ProposeLeaveDecision_RequiresRequestAndDecision()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.ProposeLeaveDecision));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("leaveRequestId", parameters[0].Name);
        Assert.Equal("decision", parameters[1].Name);
        Assert.Equal(typeof(AgentLeaveDecision), parameters[1].ParameterType);
    }

    [Fact]
    public void GetHrHolidays_RequiresDateRange()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetHrHolidays));
        Assert.NotNull(method);
        Assert.Equal("fromDate", method!.GetParameters()[0].Name);
        Assert.Equal("toDate", method.GetParameters()[1].Name);
    }

    [Fact]
    public void GetLeavePolicies_UsesOptionalYear()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetLeavePolicies));
        Assert.NotNull(method);
        Assert.Equal("year", method!.GetParameters()[0].Name);
        Assert.True(method.GetParameters()[0].IsOptional);
    }

    [Fact]
    public void GetMyLeaveCalendar_RequiresDateRange()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetMyLeaveCalendar));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("fromDate", parameters[0].Name);
        Assert.Equal("toDate", parameters[1].Name);
    }

    [Fact]
    public void SearchEmployeeLeaveRequests_RequiresOneFilterAndCapsDefaultResults()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.SearchEmployeeLeaveRequests));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("employeeQuery", parameters[0].Name);
        Assert.Equal("status", parameters[1].Name);
        Assert.Equal("leaveTypeCode", parameters[2].Name);
        Assert.Equal("fromDate", parameters[3].Name);
        Assert.Equal("toDate", parameters[4].Name);
        Assert.Equal("limit", parameters[5].Name);
        Assert.Equal(10, parameters[5].DefaultValue);
        Assert.Equal("recent", parameters[6].Name);
        Assert.Equal(false, parameters[6].DefaultValue);
        Assert.Equal(typeof(bool), parameters[6].ParameterType);
        Assert.Equal(typeof(CancellationToken), parameters[7].ParameterType);
        Assert.All(parameters.Skip(1).Take(6), parameter => Assert.True(parameter.IsOptional));
        Assert.Equal(typeof(AgentLeaveTypeCode?), parameters[2].ParameterType);
        Assert.Equal(typeof(AgentLeaveStatus?), parameters[1].ParameterType);
        Assert.Equal(typeof(string), parameters[3].ParameterType);
        Assert.Equal(typeof(string), parameters[4].ParameterType);
        var description = method.GetCustomAttribute<DescriptionAttribute>()?.Description;
        Assert.NotNull(description);
        Assert.True(description!.Contains("recent=true", StringComparison.Ordinal));
        Assert.True(description.Contains("hỏi người dùng", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void GetLeaveRequestDetails_RequiresLeaveRequestId()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetLeaveRequestDetails));
        Assert.NotNull(method);
        var parameters = method!.GetParameters();
        Assert.Equal("leaveRequestId", parameters[0].Name);
        Assert.Equal(typeof(string), parameters[0].ParameterType);
    }

    [Fact]
    public void GetMyLeaveRequests_UsesOptionalStatusAndLimit()
    {
        var method = typeof(LeaveAgentTools).GetMethod(nameof(LeaveAgentTools.GetMyLeaveRequests));
        Assert.NotNull(method);

        var parameters = method!.GetParameters();
        Assert.Equal("status", parameters[0].Name);
        Assert.Equal(typeof(AgentLeaveStatus?), parameters[0].ParameterType);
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
        Assert.Equal(typeof(AgentLeaveTypeCode), method.GetParameters()[0].ParameterType);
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
    public void ExposesOnlyApprovedLeaveTools()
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
                "get_employee_summary",
                "get_hr_holidays",
                "get_leave_policies",
                "get_leave_request_details",
                "get_leave_request_summary",
                "get_my_balances",
                "get_my_leave_calendar",
                "get_my_leave_requests",
                "get_pending_leave_approvals",
                "list_managed_employees",
                "propose_approve_latest_leave_request",
                "propose_cancel_leave_request",
                "propose_create_leave_request",
                "propose_leave_decision",
                "search_employee_information",
                "search_employee_leave_requests"
            },
            toolNames);
        Assert.Equal(18, toolNames.Length);
        Assert.DoesNotContain("find_leave_type", toolNames);
        Assert.DoesNotContain("calculate_numbers", toolNames);
    }
}
