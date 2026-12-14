using System.Security.Claims;
using HrService.Application.Dtos;
using HrService.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Options;
using System.IdentityModel.Tokens.Jwt;

namespace HrService.Api.Authorization;

public static class AgentAuthenticationDefaults
{
    public const string HumanScheme = "HumanBearer";
    public const string Scheme = "AgentBearer";

    public static string SelectScheme(HttpContext context)
    {
        var value = context.Request.Headers.Authorization.ToString();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return HumanScheme;

        var token = value["Bearer ".Length..].Trim();
        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(token))
            return HumanScheme;

        try
        {
            return handler.ReadJwtToken(token).Audiences.Contains("agent", StringComparer.Ordinal)
                ? Scheme
                : HumanScheme;
        }
        catch (Exception exception) when (
            exception is ArgumentException or SecurityTokenException)
        {
            return HumanScheme;
        }
    }
}

public static class AgentPolicies
{
    public const string Accessible = "agent:accessible";
    public const string AccessiblePrefix = "agent:accessible:";
    public const string AccessibleEmployeesRead = AccessiblePrefix + PermissionPolicies.EmployeesRead;
    public const string AgentSession = "agent:session";
    public const string CreateLeave = "agent:leave-create";
    public const string CancelLeave = "agent:leave-cancel";
    public const string DecideLeave = "agent:leave-decide";
}

public sealed class AgentSessionRequirement : IAuthorizationRequirement;

public sealed class AgentSessionAuthorizationHandler(
    AgentSessionService agentSessionService)
    : AuthorizationHandler<AgentSessionRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AgentSessionRequirement requirement)
    {
        if (context.User.FindFirstValue("token_use") != "agent")
        {
            context.Succeed(requirement);
            return;
        }

        var employeeIdValue = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        var sidValue = context.User.FindFirstValue("sid");
        if (!Guid.TryParse(employeeIdValue, out var employeeId) ||
            !Guid.TryParse(sidValue, out var sid) ||
            sid == Guid.Empty)
        {
            return;
        }

        var cancellationToken = (context.Resource as HttpContext)?.RequestAborted
            ?? CancellationToken.None;
        var current = await agentSessionService.IsCurrentAsync(
            employeeId,
            sid,
            AuthorizationClaimReader.Read(context.User),
            cancellationToken);
        if (current)
            context.Succeed(requirement);
    }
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
        var wrappedPolicy = await fallback.GetPolicyAsync(wrappedPolicyName);
        if (wrappedPolicy is null)
            return null;

        var builder = new AuthorizationPolicyBuilder();
        builder.Combine(wrappedPolicy);
        builder.AddRequirements(new AgentSessionRequirement());
        return builder.Build();
    }
}

public static class AgentAuthorizationExtensions
{
    public static IServiceCollection AddAgentAuthorization(this IServiceCollection services)
    {
        services.AddScoped<IAuthorizationHandler, AgentSessionAuthorizationHandler>();
        services.AddSingleton<IAuthorizationPolicyProvider, AgentAccessiblePolicyProvider>();
        services.AddAuthorization(options =>
        {
            options.AddPolicy(AgentPolicies.Accessible, policy =>
                policy.RequireAuthenticatedUser()
                    .AddRequirements(new AgentSessionRequirement()));
            options.AddPolicy(AgentPolicies.AgentSession, policy =>
                policy.AddAuthenticationSchemes(AgentAuthenticationDefaults.Scheme)
                    .RequireAuthenticatedUser()
                    .AddRequirements(new AgentSessionRequirement()));
            options.AddPolicy(AgentPolicies.CreateLeave, policy =>
                policy.AddAuthenticationSchemes(AgentAuthenticationDefaults.Scheme)
                    .RequireAuthenticatedUser()
                    .AddRequirements(
                        new AgentSessionRequirement(),
                        new PermissionRequirement("leaves.create", "Self")));
            options.AddPolicy(AgentPolicies.CancelLeave, policy =>
                policy.AddAuthenticationSchemes(AgentAuthenticationDefaults.Scheme)
                    .RequireAuthenticatedUser()
                    .AddRequirements(
                        new AgentSessionRequirement(),
                        new PermissionRequirement("leaves.cancel", "Self")));
            options.AddPolicy(AgentPolicies.DecideLeave, policy =>
                policy.AddAuthenticationSchemes(AgentAuthenticationDefaults.Scheme)
                    .RequireAuthenticatedUser()
                    .AddRequirements(
                        new AgentSessionRequirement(),
                        new PermissionRequirement("leaves.decide", "Team", "All")));
        });
        return services;
    }
}
