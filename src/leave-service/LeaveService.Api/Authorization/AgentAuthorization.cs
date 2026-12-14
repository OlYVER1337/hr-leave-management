using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LeaveService.Api.Authorization;

public static class AgentPolicies
{
    // Endpoints with only Agent access marker and no separate permission policy.
    public const string Accessible = "agent:accessible";

    // Prefix for a composed policy: Agent access marker + existing permission policy.
    public const string AccessiblePrefix = "agent:accessible:";
    public const string LeavesRead = AccessiblePrefix + LeavePermissionPolicies.LeavesRead;
    public const string LeavesReadSelfOrAll = AccessiblePrefix + LeavePermissionPolicies.LeavesReadSelfOrAll;
    public const string LeavesSummary = AccessiblePrefix + LeavePermissionPolicies.LeavesSummary;
    public const string LeavesCreate = AccessiblePrefix + LeavePermissionPolicies.LeavesCreate;
    public const string LeavesDecide = AccessiblePrefix + LeavePermissionPolicies.LeavesDecide;
    public const string LeavesCancel = AccessiblePrefix + LeavePermissionPolicies.LeavesCancel;
}

public sealed class AgentAccessiblePolicyProvider : IAuthorizationPolicyProvider
{
    private readonly DefaultAuthorizationPolicyProvider fallback;

    public AgentAccessiblePolicyProvider(IOptions<AuthorizationOptions> options)
    {
        fallback = new DefaultAuthorizationPolicyProvider(options);
    }

    public Task<AuthorizationPolicy> GetDefaultPolicyAsync() =>
        fallback.GetDefaultPolicyAsync();

    public Task<AuthorizationPolicy?> GetFallbackPolicyAsync() =>
        fallback.GetFallbackPolicyAsync();

    public async Task<AuthorizationPolicy?> GetPolicyAsync(string policyName)
    {
        if (!policyName.StartsWith(AgentPolicies.AccessiblePrefix, StringComparison.Ordinal))
            return await fallback.GetPolicyAsync(policyName);

        var wrappedPolicyName = policyName[AgentPolicies.AccessiblePrefix.Length..];
        return await fallback.GetPolicyAsync(wrappedPolicyName);
    }
}

public static class AgentAuthorizationExtensions
{
    public static IServiceCollection AddAgentAuthorization(this IServiceCollection services)
    {
        services.AddSingleton<IAuthorizationPolicyProvider, AgentAccessiblePolicyProvider>();
        services.AddAuthorization(options =>
            options.AddPolicy(AgentPolicies.Accessible, policy =>
                policy.RequireAuthenticatedUser()));
        return services;
    }
}
