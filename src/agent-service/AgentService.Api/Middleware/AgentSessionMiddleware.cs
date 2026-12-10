using System.Net;
using System.Net.Http.Headers;
using AgentService.Application;
using Microsoft.AspNetCore.Mvc;

namespace AgentService.Api.Middleware;

public sealed class AgentSessionMiddleware(
    RequestDelegate next,
    IHttpClientFactory httpClientFactory,
    ILogger<AgentSessionMiddleware> logger)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            await next(context);
            return;
        }

        if (context.User.FindFirst("token_use")?.Value != "agent" ||
            !AuthenticationHeaderValue.TryParse(
                context.Request.Headers.Authorization.ToString(),
                out var authorization))
        {
            await WriteProblemAsync(context, StatusCodes.Status401Unauthorized, "Agent token is required.");
            return;
        }

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/agent-sessions/current");
            request.Headers.Authorization = authorization;
            using var response = await httpClientFactory
                .CreateClient(AgentHttpClients.Hr)
                .SendAsync(request, context.RequestAborted);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                await WriteProblemAsync(
                    context,
                    StatusCodes.Status401Unauthorized,
                    "Agent session is expired, revoked, or no longer authorized.");
                return;
            }

            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "HR agent-session validation returned HTTP {StatusCode}.",
                    (int)response.StatusCode);
                await WriteProblemAsync(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "Agent authorization is temporarily unavailable.");
                return;
            }
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "HR agent-session validation is unavailable.");
            await WriteProblemAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "Agent authorization is temporarily unavailable.");
            return;
        }
        catch (TaskCanceledException exception) when (!context.RequestAborted.IsCancellationRequested)
        {
            logger.LogWarning(exception, "HR agent-session validation timed out.");
            await WriteProblemAsync(
                context,
                StatusCodes.Status503ServiceUnavailable,
                "Agent authorization is temporarily unavailable.");
            return;
        }

        await next(context);
    }

    private static Task WriteProblemAsync(HttpContext context, int statusCode, string detail)
    {
        context.Response.StatusCode = statusCode;
        return context.Response.WriteAsJsonAsync(new ProblemDetails
        {
            Status = statusCode,
            Title = statusCode switch
            {
                StatusCodes.Status401Unauthorized => "Unauthorized",
                StatusCodes.Status403Forbidden => "Forbidden",
                _ => "Dependency unavailable"
            },
            Detail = detail
        }, context.RequestAborted);
    }
}
