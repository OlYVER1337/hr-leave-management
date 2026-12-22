namespace AgentService.Api.RateLimiting;

public interface IAgentChatRateLimitStore
{
    Task<AgentChatRateLimitResult> TryAcquireAsync(
        string partitionKey,
        CancellationToken cancellationToken);
}

public sealed record AgentChatRateLimitResult(
    bool IsAllowed,
    int RetryAfterSeconds);
