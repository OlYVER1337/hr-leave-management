using System.Reflection;
using LeaveService.Api.Authorization;
using LeaveService.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace LeaveService.Tests;

public sealed class AgentAccessiblePolicyTests
{
    [Fact]
    public async Task ComposedPolicyResolvesToExistingLeavePermissionPolicy()
    {
        var services = new ServiceCollection();
        services.AddLeavePermissionAuthorization();
        services.AddAgentAuthorization();

        using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await policyProvider.GetPolicyAsync(AgentPolicies.LeavesRead);

        Assert.NotNull(policy);
        Assert.Contains(policy!.Requirements, requirement =>
            requirement is LeavePermissionRequirement permission &&
            permission.PermissionCode == "leaves.read");
    }

    [Theory]
    [InlineData(nameof(LeaveRequestsController.GetVisible), AgentPolicies.LeavesRead)]
    [InlineData(nameof(LeaveRequestsController.GetCalendar), AgentPolicies.LeavesRead)]
    [InlineData(nameof(LeaveRequestsController.CheckWindow), AgentPolicies.LeavesRead)]
    [InlineData(nameof(LeaveRequestsController.GetById), AgentPolicies.LeavesRead)]
    [InlineData(nameof(LeaveRequestsController.GetMine), AgentPolicies.LeavesReadSelfOrAll)]
    [InlineData(nameof(LeaveRequestsController.Validate), AgentPolicies.LeavesCreate)]
    [InlineData(nameof(LeaveRequestsController.Create), AgentPolicies.LeavesCreate)]
    [InlineData(nameof(LeaveRequestsController.GetPendingApproval), AgentPolicies.LeavesDecide)]
    [InlineData(nameof(LeaveRequestsController.GetSummary), AgentPolicies.LeavesSummary)]
    [InlineData(nameof(LeaveRequestsController.Decide), AgentPolicies.LeavesDecide)]
    [InlineData(nameof(LeaveRequestsController.Cancel), AgentPolicies.LeavesCancel)]
    public void LeaveRequestActionUsesExactlyOneComposedPolicy(string actionName, string expectedPolicy)
    {
        AssertSinglePolicy(typeof(LeaveRequestsController), actionName, expectedPolicy);
    }

    [Fact]
    public void BalanceReadActionUsesExactlyOneComposedPolicy()
    {
        AssertSinglePolicy(
            typeof(LeaveBalancesController),
            nameof(LeaveBalancesController.GetMine),
            AgentPolicies.LeavesReadSelfOrAll);
    }

    [Fact]
    public void BalanceSynchronizationIsNotMarkedAsAgentAccessible()
    {
        var method = typeof(LeaveBalancesController).GetMethod(nameof(LeaveBalancesController.SynchronizeMine));
        Assert.NotNull(method);

        Assert.DoesNotContain(
            method!.GetCustomAttributes<AuthorizeAttribute>(inherit: false),
            attribute => attribute.Policy == AgentPolicies.Accessible ||
                         attribute.Policy?.StartsWith(AgentPolicies.AccessiblePrefix, StringComparison.Ordinal) == true);
    }

    private static void AssertSinglePolicy(Type controllerType, string actionName, string expectedPolicy)
    {
        var method = controllerType.GetMethod(actionName);
        Assert.NotNull(method);

        var policies = method!.GetCustomAttributes<AuthorizeAttribute>(inherit: false)
            .Where(attribute => !string.IsNullOrWhiteSpace(attribute.Policy))
            .ToArray();

        Assert.Single(policies);
        Assert.Equal(expectedPolicy, policies[0].Policy);
    }
}
