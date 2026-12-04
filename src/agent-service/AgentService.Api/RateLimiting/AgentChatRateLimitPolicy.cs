using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace AgentService.Api.RateLimiting;

public static class AgentChatRateLimitPolicy
{
    public const string PolicyName = "agent-chat";
    private static readonly TimeSpan ReplenishmentPeriod = TimeSpan.FromMinutes(1);

    public static TokenBucketRateLimiterOptions CreateOptions() => new()
    {
        TokenLimit = 12,
        TokensPerPeriod = 12,
        ReplenishmentPeriod = ReplenishmentPeriod,
        AutoReplenishment = true,
        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        QueueLimit = 0
    };

    public static string GetPartitionKey(HttpContext context)
    {
        var employeeId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue("sub");
        return !string.IsNullOrWhiteSpace(employeeId)
            ? $"employee:{employeeId}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }

    public static RateLimitPartition<string> CreatePartition(HttpContext context) =>
        RateLimitPartition.GetTokenBucketLimiter(
            GetPartitionKey(context),
            _ => CreateOptions());

    public static void Configure(RateLimiterOptions options)
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
        options.OnRejected = async (context, cancellationToken) =>
        {
            var response = context.HttpContext.Response;
            response.StatusCode = StatusCodes.Status429TooManyRequests;
            var retryAfterSeconds = context.Lease.TryGetMetadata(
                MetadataName.RetryAfter,
                out var retryAfter)
                ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                : 60;
            response.Headers["Retry-After"] = retryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await response.WriteAsJsonAsync(
                new ProblemDetails
                {
                    Status = StatusCodes.Status429TooManyRequests,
                    Title = "Quá nhiều yêu cầu",
                    Detail = "Bạn đã gửi quá nhiều tin nhắn. Vui lòng thử lại sau ít phút."
                },
                options: null,
                contentType: "application/problem+json",
                cancellationToken: cancellationToken);
        };

        options.AddPolicy(PolicyName, CreatePartition);
    }
}
