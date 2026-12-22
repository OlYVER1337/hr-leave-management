using StackExchange.Redis;

namespace AgentService.Api.RateLimiting;

public sealed class RedisAgentChatRateLimitStore(
    IConnectionMultiplexer redis,
    ILogger<RedisAgentChatRateLimitStore> logger) : IAgentChatRateLimitStore
{
    public const int RequestLimit = 12;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private readonly InMemoryAgentChatRateLimitStore fallback =
        new();

    private static readonly string Script = """
        local count = redis.call('INCR', KEYS[1])
        if count == 1 then
            redis.call('EXPIRE', KEYS[1], ARGV[1])
        end
        local ttl = redis.call('TTL', KEYS[1])
        if count <= tonumber(ARGV[2]) then
            return {1, ttl}
        end
        return {0, ttl}
        """;

    public async Task<AgentChatRateLimitResult> TryAcquireAsync(
        string partitionKey,
        CancellationToken cancellationToken)
    {
        try
        {
            var database = redis.GetDatabase();
            var key = $"agent:chat:rate:{partitionKey}";
            var result = (RedisResult[]?)await database.ScriptEvaluateAsync(
                Script,
                [key],
                [(int)Window.TotalSeconds, RequestLimit]);

            if (result is not { Length: 2 })
            {
                logger.LogWarning("Redis rate-limit script returned an unexpected payload.");
                return await fallback.TryAcquireAsync(
                    partitionKey,
                    cancellationToken);
            }

            var allowed = (long)result[0] == 1;
            var ttl = (long)result[1];
            var retryAfterSeconds = ttl > 0
                ? (int)ttl
                : (int)Window.TotalSeconds;
            return new AgentChatRateLimitResult(allowed, retryAfterSeconds);
        }
        catch (RedisException exception)
        {
            logger.LogWarning(
                exception,
                "Redis chat rate limiting is unavailable; using the in-memory fallback.");
            return await fallback.TryAcquireAsync(
                partitionKey,
                cancellationToken);
        }
        catch (TimeoutException exception)
        {
            logger.LogWarning(
                exception,
                "Redis chat rate limiting timed out; using the in-memory fallback.");
            return await fallback.TryAcquireAsync(
                partitionKey,
                cancellationToken);
        }
    }
}
