using HrService.Api.Authorization;
using Microsoft.AspNetCore.Authorization;

namespace HrService.Api.Middleware;

public sealed class AgentAudienceGateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.FindFirst("token_use")?.Value == "agent" &&
            !IsAgentEndpoint(context.GetEndpoint()))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                title = "Agent token is not allowed for this endpoint.",
                status = StatusCodes.Status403Forbidden
            }, context.RequestAborted);
            return;
        }

        await next(context);
    }

    private static bool IsAgentEndpoint(Endpoint? endpoint) =>
        endpoint?.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(data =>
            string.Equals(data.Policy, AgentPolicies.Accessible, StringComparison.Ordinal) ||
            data.Policy?.StartsWith(AgentPolicies.AccessiblePrefix, StringComparison.Ordinal) == true ||
            string.Equals(data.Policy, AgentPolicies.AgentSession, StringComparison.Ordinal) ||
            string.Equals(data.Policy, AgentPolicies.CreateLeave, StringComparison.Ordinal) ||
            string.Equals(data.Policy, AgentPolicies.CancelLeave, StringComparison.Ordinal) ||
            string.Equals(data.Policy, AgentPolicies.DecideLeave, StringComparison.Ordinal)) == true;
}
