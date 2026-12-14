using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace LeaveService.Api.Authorization;

public static class AgentPolicies
{
    public const string Accessible = "agent:accessible";
}

public static class AgentAuthorizationExtensions
{
    public static IServiceCollection AddAgentAuthorization(this IServiceCollection services)
    {
        services.AddAuthorization(options =>
            options.AddPolicy(AgentPolicies.Accessible, policy =>
                policy.RequireAuthenticatedUser()));
        return services;
    }
}
