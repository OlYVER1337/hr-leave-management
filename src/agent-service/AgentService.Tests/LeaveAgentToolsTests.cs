using System.Reflection;
using AgentService.Api.Services;
using ModelContextProtocol.Server;
using Xunit;

namespace AgentService.Tests;

public sealed class LeaveAgentToolsTests
{
    [Fact]
    public void ExposesOnlyTheFourApprovedLeaveTools()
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
                "get_my_balances",
                "get_today",
                "propose_create_leave_request"
            },
            toolNames);
        Assert.DoesNotContain("find_leave_type", toolNames);
        Assert.DoesNotContain("calculate_numbers", toolNames);
    }
}
