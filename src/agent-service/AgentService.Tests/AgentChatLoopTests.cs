using System.Collections.Generic;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentService.Tests;

public sealed class AgentChatLoopTests
{
    [Fact]
    public async Task RunAsync_StopsAfterProposalAwaitsConfirmation()
    {
        var pendingId = Guid.NewGuid();
        var proposal = AIFunctionFactory.Create(
            (int leaveTypeId, string startDate, string endDate, string reason) =>
                $$"""{"status":"awaiting_confirmation","id":"{{pendingId}}","summary":"Tạo đơn nghỉ","expiresAtUtc":"2026-12-01T10:00:00Z","actionStatus":"Pending"}""",
            "propose_create_leave_request");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, _, _) =>
            {
                Assert.DoesNotContain(
                    "agent-token",
                    string.Join(" ", messages.Select(message => message.Text)));
                return Task.FromResult(new ChatResponse(CreateToolCall(
                    "propose-1",
                    "propose_create_leave_request",
                    new Dictionary<string, object?>
                    {
                        ["leaveTypeId"] = 1,
                        ["startDate"] = "2026-12-03",
                        ["endDate"] = "2026-12-04",
                        ["reason"] = "Nghỉ phép"
                    })));
            });
        var factory = new FakeMcpSessionFactory(proposal);
        var loop = CreateLoop(chatClient.Object, factory, new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Xin nghỉ phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("awaiting_confirmation", result.Status);
        Assert.Equal(pendingId, result.PendingAction?.Id);
        Assert.Equal(1, chatClient.Invocations.Count(item => item.Method.Name == nameof(IChatClient.GetResponseAsync)));
        Assert.Equal("Bearer agent-token", factory.Authorization);
    }

    [Fact]
    public async Task RunAsync_AddsOneToolResultForEachCallBeforeContinuing()
    {
        IReadOnlyList<ChatMessage>? secondTurnMessages = null;
        var balanceTool = AIFunctionFactory.Create(
            (int year) => """{"status":"ok","balances":[]}""",
            "get_my_balances");
        var chatClient = new Mock<IChatClient>();
        var responseCount = 0;
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, _, _) =>
            {
                responseCount++;
                if (responseCount == 1)
                {
                    return Task.FromResult(new ChatResponse(CreateToolCall(
                        "balance-call",
                        "get_my_balances",
                        new Dictionary<string, object?> { ["year"] = 2026 })));
                }

                secondTurnMessages = messages.ToArray();
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Không có số dư.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Số dư của tôi?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Không có số dư.", result.Text);
        var toolResults = Assert.Single(secondTurnMessages!
            .Where(message => message.Role == ChatRole.Tool)
            .SelectMany(message => message.Contents)
            .OfType<FunctionResultContent>());
        Assert.Equal("balance-call", toolResults.CallId);
        Assert.Equal(2, responseCount);
    }

    [Fact]
    public async Task RunAsync_ProvidesCurrentVietnameseDateAndRelativeDatesToModel()
    {
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((messages, _, _) =>
            {
                var systemPrompt = Assert.Single(messages, message => message.Role == ChatRole.System).Text;
                Assert.Contains("2026-12-01", systemPrompt);
                Assert.Contains("năm hiện tại là 2026", systemPrompt);
                Assert.Contains("ngày mai là 2026-12-02", systemPrompt);
                Assert.Contains("ngày mốt/ngày kia là 2026-12-03", systemPrompt);
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Tôi sẽ dùng ngày hiện tại đã cung cấp.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions(),
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Ngày mai là ngày nào?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
    }

    [Fact]
    public async Task RunAsync_StopsAtConfiguredIterationLimit()
    {
        var balanceTool = AIFunctionFactory.Create(
            (int year) => """{"status":"ok","balances":[]}""",
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions { MaxIterations = 1 });

        var exception = await Assert.ThrowsAsync<AgentChatLoopException>(() =>
            loop.RunAsync(
                new AgentChatRequest([new AgentChatMessage("user", "Số dư của tôi?")]),
                "Bearer agent-token",
                CancellationToken.None));

        Assert.Equal("iteration_limit", exception.Code);
        Assert.Single(
            chatClient.Invocations,
            item => item.Method.Name == nameof(IChatClient.GetResponseAsync));
    }

    private static AgentChatLoop CreateLoop(
        IChatClient chatClient,
        IAgentMcpSessionFactory sessionFactory,
        AgentHostOptions options,
        TimeProvider? timeProvider = null) =>
        new(
            chatClient,
            new FakeLeaveRequestOrchestrator(),
            sessionFactory,
            options,
            timeProvider ?? TimeProvider.System,
            NullLogger<AgentChatLoop>.Instance);

    private static Mock<IChatClient> CreateChatClient(ChatResponse response)
    {
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(response);
        return chatClient;
    }

    private static ChatMessage CreateToolCall(
        string callId,
        string name,
        IDictionary<string, object?> arguments) =>
        new(
            ChatRole.Assistant,
            [new FunctionCallContent(callId, name, arguments)]);

    private sealed class FakeLeaveRequestOrchestrator(AgentChatResponse? response = null) : ILeaveRequestOrchestrator
    {
        public Task<AgentChatResponse?> TryHandleAsync(
            IReadOnlyList<AgentChatMessage> messages,
            string authorization,
            CancellationToken cancellationToken) => Task.FromResult(response);
    }

    private sealed class FakeMcpSessionFactory(params AIFunction[] tools) : IAgentMcpSessionFactory
    {
        public string? Authorization { get; private set; }

        public Task<IAgentMcpSession> CreateAsync(
            string authorization,
            CancellationToken cancellationToken)
        {
            Authorization = authorization;
            return Task.FromResult<IAgentMcpSession>(new FakeMcpSession(tools));
        }
    }

    private sealed class FakeMcpSession(IReadOnlyList<AIFunction> tools) : IAgentMcpSession
    {
        public IReadOnlyList<AIFunction> Tools { get; } = tools;

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
