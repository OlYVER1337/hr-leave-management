using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Mvc;

namespace LeaveService.Api.Middleware;

public sealed class AgentAudienceGateMiddleware(
    RequestDelegate next,
    IHttpClientFactory httpClientFactory,
    ILogger<AgentAudienceGateMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.FindFirst("token_use")?.Value != "agent")
        {
            await next(context);
            return;
        }

        if (!IsAllowed(context.Request.Method, context.Request.Path))
        {
            await WriteProblemAsync(context, StatusCodes.Status403Forbidden, "Agent token is not allowed for this endpoint.");
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/agent-sessions/current");
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(
                context.Request.Headers.Authorization.ToString());
            using var response = await httpClientFactory
                .CreateClient("AgentSessionValidation")
                .SendAsync(request, context.RequestAborted);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                await WriteProblemAsync(context, (int)response.StatusCode, "The agent session is no longer valid.");
                return;
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "HR agent-session validation returned HTTP {StatusCode}.",
                    (int)response.StatusCode);
                await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "Agent authorization is temporarily unavailable.");
                return;
            }
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "HR agent-session validation is unavailable.");
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "Agent authorization is temporarily unavailable.");
            return;
        }
        catch (TaskCanceledException exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(exception, "HR agent-session validation timed out.");
            await WriteProblemAsync(context, StatusCodes.Status503ServiceUnavailable, "Agent authorization is temporarily unavailable.");
            return;
        }

        await next(context);
    }

    private static bool IsAllowed(string method, PathString path) =>
        (HttpMethods.IsGet(method) &&
         (path.Equals("/api/v1/leave-requests", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-requests/pending-approval", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-requests/summary", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-balances/mine", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-requests/mine", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-requests/calendar", StringComparison.OrdinalIgnoreCase) ||
          IsLeaveRequestDetailsPath(path))) ||
        (HttpMethods.IsPatch(method) && IsLeaveRequestDecisionPath(path)) ||
        (HttpMethods.IsPost(method) &&
         (path.Equals("/api/v1/leave-requests/check-window", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-requests/validate", StringComparison.OrdinalIgnoreCase) ||
          path.Equals("/api/v1/leave-requests", StringComparison.OrdinalIgnoreCase) ||
          IsLeaveRequestCancelPath(path)));

    private static bool IsLeaveRequestDecisionPath(PathString path)
    {
        if (!path.StartsWithSegments("/api/v1/leave-requests", out var remainder))
            return false;

        var segments = remainder.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is { Length: 2 } &&
               Guid.TryParse(segments[0], out var requestId) &&
               requestId != Guid.Empty &&
               string.Equals(segments[1], "decision", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLeaveRequestCancelPath(PathString path)
    {
        if (!path.StartsWithSegments("/api/v1/leave-requests", out var remainder))
            return false;

        var segments = remainder.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is { Length: 2 } &&
               Guid.TryParse(segments[0], out var requestId) &&
               requestId != Guid.Empty &&
               string.Equals(segments[1], "cancel", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLeaveRequestDetailsPath(PathString path)
    {
        if (!path.StartsWithSegments("/api/v1/leave-requests", out var remainder))
            return false;

        return Guid.TryParse(remainder.Value?.Trim('/'), out var requestId) &&
               requestId != Guid.Empty;
    }

    private static async Task WriteProblemAsync(HttpContext context, int statusCode, string detail)
    {
        context.Response.StatusCode = statusCode;
        await context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = statusCode,
            Title = statusCode == StatusCodes.Status403Forbidden
                ? "Forbidden"
                : statusCode == StatusCodes.Status503ServiceUnavailable
                    ? "Dependency unavailable"
                    : "Unauthorized",
            Detail = detail
        }, context.RequestAborted);
    }
}
