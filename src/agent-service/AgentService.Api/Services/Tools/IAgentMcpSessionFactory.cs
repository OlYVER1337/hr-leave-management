using Microsoft.Extensions.AI;

namespace AgentService.Api.Services;

public interface IAgentMcpSessionFactory
{
    Task<IAgentMcpSession> CreateAsync(string authorization, CancellationToken cancellationToken);
}

public interface IAgentMcpSession : IAsyncDisposable
{
    IReadOnlyList<AIFunction> Tools { get; }
}
