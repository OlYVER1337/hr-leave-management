using System.Net.Http.Headers;
using Microsoft.Extensions.AI;
using ModelContextProtocol.Client;

namespace AgentService.Api.Services;

public sealed class McpAgentSessionFactory(
    Uri endpoint,
    ILoggerFactory loggerFactory) : IAgentMcpSessionFactory
{
    public async Task<IAgentMcpSession> CreateAsync(
        string authorization,
        CancellationToken cancellationToken)
    {
        if (!AuthenticationHeaderValue.TryParse(authorization, out var authorizationHeader) ||
            !string.Equals(authorizationHeader.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("A bearer agent token is required.");
        }

        var httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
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
            ownsHttpClient: true);

        McpClient? client = null;
        try
        {
            client = await McpClient.CreateAsync(
                transport,
                loggerFactory: loggerFactory,
                cancellationToken: cancellationToken);
            var tools = await client.ListToolsAsync(cancellationToken: cancellationToken);
            return new McpAgentSession(client, transport, tools.Cast<AIFunction>().ToArray());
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

    private sealed class McpAgentSession(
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
}
