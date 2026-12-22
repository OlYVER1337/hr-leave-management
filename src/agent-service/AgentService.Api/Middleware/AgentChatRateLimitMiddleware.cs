using System.Globalization;
using System.Security.Claims;
using AgentService.Api.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace AgentService.Api.Middleware;

public sealed class AgentChatRateLimitMiddleware(
    RequestDelegate next,
    IAgentChatRateLimitStore store)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (!HttpMethods.IsPost(context.Request.Method) ||
            !string.Equals(context.Request.Path, "/api/v1/agent/chat", StringComparison.OrdinalIgnoreCase))
        {
            await next(context);
            return;
        }

        var employeeId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        var partitionKey = !string.IsNullOrWhiteSpace(employeeId)
            ? $"employee:{employeeId}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";

        var result = await store.TryAcquireAsync(partitionKey, context.RequestAborted);
        if (result.IsAllowed)
        {
            await next(context);
            return;
        }

        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers["Retry-After"] =
            result.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-RateLimit-Limit"] = RedisAgentChatRateLimitStore.RequestLimit.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers["X-RateLimit-Remaining"] = "0";
        context.Response.Headers["X-RateLimit-Reset"] =
            result.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
        await context.Response.WriteAsJsonAsync(
            new ProblemDetails
            {
                Status = StatusCodes.Status429TooManyRequests,
                Title = "Quá nhiều yêu cầu",
                Detail = "Bạn đã gửi quá nhiều tin nhắn. Vui lòng thử lại sau ít phút."
            },
            options: null,
            contentType: "application/problem+json",
            cancellationToken: context.RequestAborted);
    }
}
