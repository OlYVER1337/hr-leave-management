using System.Net.Http.Headers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using AgentService.Application;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

namespace AgentService.Api.Services;

public sealed class McpAgentSessionFactory(
    Uri endpoint,
    IHttpClientFactory httpClientFactory,
    IMemoryCache cache,
    ILoggerFactory loggerFactory) : IAgentMcpSessionFactory
{
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> sessionLocks = new();

    public async Task<IAgentMcpSession> CreateAsync(
        string authorization,
        CancellationToken cancellationToken)
    {
        if (!AuthenticationHeaderValue.TryParse(authorization, out var authorizationHeader) ||
            !string.Equals(authorizationHeader.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A bearer agent token is required.");
        }

        var cacheKey = CreateCacheKey(authorization);
        if (cache.TryGetValue(cacheKey, out CachedMcpSession? cachedSession) &&
            cachedSession is not null)
        {
            return new McpAgentSessionLease(cachedSession);
        }

        var sessionLock = sessionLocks.GetOrAdd(cacheKey, _ => new SemaphoreSlim(1, 1));
        await sessionLock.WaitAsync(cancellationToken);
        try
        {
            if (cache.TryGetValue(cacheKey, out cachedSession) &&
                cachedSession is not null)
            {
                return new McpAgentSessionLease(cachedSession);
            }

            return await CreateAndCacheSessionAsync(
                cacheKey,
                authorizationHeader,
                cancellationToken);
        }
        finally
        {
            sessionLock.Release();
            sessionLocks.TryRemove(cacheKey, out _);
        }
    }

    private async Task<IAgentMcpSession> CreateAndCacheSessionAsync(
        string cacheKey,
        AuthenticationHeaderValue authorizationHeader,
        CancellationToken cancellationToken)
    {
        var httpClient = httpClientFactory.CreateClient(AgentHttpClients.Mcp);
        httpClient.DefaultRequestHeaders.Authorization = authorizationHeader;

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = endpoint,
                TransportMode = HttpTransportMode.StreamableHttp,
                EnableStandaloneGetStream = false,
                OwnsSession = false,
                Name = "Agent MCP tools"
            },
            httpClient,
            loggerFactory,
            ownsHttpClient: false);

        McpClient? client = null;
        try
        {
            client = await McpClient.CreateAsync(
                transport,
                loggerFactory: loggerFactory,
                cancellationToken: cancellationToken);
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            var session = new CachedMcpSession(
                client,
                transport,
                tools.Cast<AIFunction>().ToArray());

            using var entry = cache.CreateEntry(cacheKey);
            entry.AbsoluteExpirationRelativeToNow = CacheLifetime;
            entry.Value = session;
            entry.RegisterPostEvictionCallback(static (_, value, _, _) =>
            {
                if (value is CachedMcpSession evictedSession)
                    _ = evictedSession.DisposeAsync();
            });

            return new McpAgentSessionLease(session);
        }
        catch
        {
            try
            {
                if (client is not null)
                {
                    await client.DisposeAsync();
                }
            }
            finally
            {
                await transport.DisposeAsync();
            }
            throw;
        }
    }

    internal static string CreateCacheKey(string authorization)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(authorization));
        return $"mcp-agent-session:{Convert.ToHexString(digest).ToLowerInvariant()}";
    }

    private sealed class CachedMcpSession(
        McpClient client,
        HttpClientTransport transport,
        IReadOnlyList<AIFunction> tools) : IAgentMcpSession
    {
        public IReadOnlyList<AIFunction> Tools { get; } = tools;

        public async ValueTask DisposeAsync()
        {
            try
            {
                await client.DisposeAsync();
            }
            finally
            {
                await transport.DisposeAsync();
            }
        }
    }

    private sealed class McpAgentSessionLease(CachedMcpSession session) : IAgentMcpSession
    {
        public IReadOnlyList<AIFunction> Tools { get; } = session.Tools;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
