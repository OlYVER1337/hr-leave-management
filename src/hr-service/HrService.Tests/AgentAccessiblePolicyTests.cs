using HrService.Api.Authorization;
using HrService.Api.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using Xunit;

namespace HrService.Tests;

public sealed class AgentAccessiblePolicyTests
{
    [Fact]
    public async Task ComposedPolicyContainsAgentSessionAndPermissionRequirements()
    {
        var services = new ServiceCollection();
        services.AddPermissionAuthorization();
        services.AddAgentAuthorization();

        using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await policyProvider.GetPolicyAsync(AgentPolicies.AccessibleEmployeesRead);

        Assert.NotNull(policy);
        Assert.Contains(policy!.Requirements, requirement => requirement is AgentSessionRequirement);
        Assert.Contains(policy.Requirements, requirement =>
            requirement is PermissionRequirement permission &&
            permission.PermissionCode == "employees.read");
    }

    [Theory]
    [InlineData(typeof(EmployeesController), nameof(EmployeesController.GetAll), AgentPolicies.AccessibleEmployeesRead)]
    [InlineData(typeof(EmployeesController), nameof(EmployeesController.GetDepartmentSummary), AgentPolicies.AccessibleEmployeesRead)]
    [InlineData(typeof(EmployeesController), nameof(EmployeesController.GetOverview), AgentPolicies.AccessibleEmployeesRead)]
    [InlineData(typeof(EmployeeLookupController), nameof(EmployeeLookupController.GetBatch), AgentPolicies.AccessibleEmployeesRead)]
    [InlineData(typeof(EmployeeLookupController), nameof(EmployeeLookupController.GetById), AgentPolicies.AccessibleEmployeesRead)]
    [InlineData(typeof(HolidaysController), nameof(HolidaysController.GetAll), AgentPolicies.Accessible)]
    [InlineData(typeof(LeaveCatalogController), nameof(LeaveCatalogController.Get), AgentPolicies.Accessible)]
    [InlineData(typeof(LeaveTypesController), nameof(LeaveTypesController.GetAll), AgentPolicies.Accessible)]
    [InlineData(typeof(LeaveTypesController), nameof(LeaveTypesController.GetById), AgentPolicies.Accessible)]
    [InlineData(typeof(LeavePoliciesController), nameof(LeavePoliciesController.GetAll), AgentPolicies.Accessible)]
    [InlineData(typeof(LeaveTeamScopeController), nameof(LeaveTeamScopeController.GetTeamEmployeeIds), AgentPolicies.Accessible)]
    public void AgentDownstreamActionUsesExactlyOneAgentAccessPolicy(
        Type controllerType,
        string actionName,
        string expectedPolicy)
    {
        var method = controllerType.GetMethod(actionName);
        Assert.NotNull(method);

        var policies = method!.GetCustomAttributes<AuthorizeAttribute>(inherit: false)
            .Where(attribute => !string.IsNullOrWhiteSpace(attribute.Policy))
            .ToArray();

        Assert.Single(policies);
        Assert.Equal(expectedPolicy, policies[0].Policy);
    }


    [Fact]
    public async Task AgentOnlyActionPolicyCombinesSessionAndOperationPermission()
    {
        var services = new ServiceCollection();
        services.AddPermissionAuthorization();
        services.AddAgentAuthorization();

        using var provider = services.BuildServiceProvider();
        var policyProvider = provider.GetRequiredService<IAuthorizationPolicyProvider>();
        var policy = await policyProvider.GetPolicyAsync(AgentPolicies.CreateLeave);

        Assert.NotNull(policy);
        Assert.Contains(policy!.Requirements, requirement => requirement is AgentSessionRequirement);
        Assert.Contains(policy.Requirements, requirement =>
            requirement is PermissionRequirement permission &&
            permission.PermissionCode == "leaves.create");
    }

    [Theory]
    [InlineData(nameof(PendingAgentActionsController.CreateLeave), AgentPolicies.CreateLeave)]
    [InlineData(nameof(PendingAgentActionsController.CreateCancelLeave), AgentPolicies.CancelLeave)]
    [InlineData(nameof(PendingAgentActionsController.CreateLeaveDecision), AgentPolicies.DecideLeave)]
    [InlineData(nameof(PendingAgentActionsController.Confirm), AgentPolicies.AgentSession)]
    [InlineData(nameof(PendingAgentActionsController.Cancel), AgentPolicies.AgentSession)]
    [InlineData(nameof(PendingAgentActionsController.ClaimExecution), AgentPolicies.AgentSession)]
    [InlineData(nameof(PendingAgentActionsController.GetExecutingActionForIdempotency), AgentPolicies.CreateLeave)]
    [InlineData(nameof(PendingAgentActionsController.SetResult), AgentPolicies.AgentSession)]
    public void PendingAgentActionEndpointUsesExactlyOneAgentPolicy(string actionName, string expectedPolicy)
    {
        var method = typeof(PendingAgentActionsController).GetMethod(actionName);
        Assert.NotNull(method);

        var policies = method!.GetCustomAttributes<AuthorizeAttribute>(inherit: false)
            .Where(attribute => !string.IsNullOrWhiteSpace(attribute.Policy))
            .ToArray();

        Assert.Single(policies);
        Assert.Equal(expectedPolicy, policies[0].Policy);
    }

    [Fact]
    public void AgentSessionValidationEndpointRemainsAgentOnly()
    {
        var method = typeof(AgentSessionsController).GetMethod(nameof(AgentSessionsController.ValidateCurrentSession));
        Assert.NotNull(method);

        var policies = method!.GetCustomAttributes<AuthorizeAttribute>(inherit: false).ToArray();
        Assert.Single(policies);
        Assert.Equal(AgentPolicies.AgentSession, policies[0].Policy);
    }
}
