using System.Collections.Concurrent;
using System.Threading.RateLimiting;

namespace AgentService.Api.RateLimiting;

public sealed class InMemoryAgentChatRateLimitStore : IAgentChatRateLimitStore
{
    private readonly ConcurrentDictionary<string, PartitionedRateLimiter<HttpContext>> _limiters = new();

    public Task<AgentChatRateLimitResult> TryAcquireAsync(
        string partitionKey,
        CancellationToken cancellationToken)
    {
        var limiter = _limiters.GetOrAdd(
            partitionKey,
            _ => PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetTokenBucketLimiter(
                    partitionKey,
                    _ => AgentChatRateLimitPolicy.CreateOptions())));

        using var lease = limiter.AttemptAcquire(new DefaultHttpContext());
        if (lease.IsAcquired)
            return Task.FromResult(new AgentChatRateLimitResult(true, 60));

        var retryAfter = lease.TryGetMetadata(MetadataName.RetryAfter, out var duration)
            ? Math.Max(1, (int)Math.Ceiling(duration.TotalSeconds))
            : 60;
        return Task.FromResult(new AgentChatRateLimitResult(false, retryAfter));
    }
}
