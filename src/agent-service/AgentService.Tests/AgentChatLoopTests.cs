using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace AgentService.Tests;

public sealed class AgentChatLoopTests
{
    [Fact]
    public async Task RunAsync_UsesLeaveRequestOrchestratorWithoutCallingModelOrMcp()
    {
        var expected = new AgentChatResponse(
            "completed",
            "Để tạo đề xuất nghỉ phép, vui lòng bổ sung: ngày bắt đầu.");
        var orchestrator = new Mock<IAgentLeaveRequestOrchestrator>();
        orchestrator
            .Setup(service => service.TryHandleAsync(
                It.IsAny<AgentChatRequest>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);
        var chatClient = new Mock<IChatClient>();
        var factory = new FakeMcpSessionFactory();
        var loop = CreateLoop(
            chatClient.Object,
            factory,
            new AgentHostOptions(),
            leaveRequestOrchestrator: orchestrator.Object);

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tạo đơn nghỉ phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal(expected, result);
        Assert.Empty(chatClient.Invocations);
        Assert.Null(factory.Authorization);
    }

    [Fact]
    public async Task RunAsync_DoesNotExposeProposalToolToLanguageModel()
    {
        var proposal = AIFunctionFactory.Create(
            (string leaveTypeName, string startDate, string endDate, string reason) =>
                """{"status":"awaiting_confirmation"}""",
            "propose_create_leave_request");
        var balance = AIFunctionFactory.Create(
            (int? year) => """{"status":"no_data","year":2026}""",
            "get_my_balances");
        var chatClient = new Mock<IChatClient>();
        chatClient
            .Setup(client => client.GetResponseAsync(
                It.IsAny<IEnumerable<ChatMessage>>(),
                It.IsAny<ChatOptions>(),
                It.IsAny<CancellationToken>()))
            .Returns<IEnumerable<ChatMessage>, ChatOptions, CancellationToken>((_, options, _) =>
            {
                var tools = options.Tools!.OfType<AIFunction>().ToArray();
                Assert.DoesNotContain(tools, tool => tool.Name == "propose_create_leave_request");
                Assert.Contains(tools, tool => tool.Name == "get_my_balances");
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Xin chào.")));
            });
        var factory = new FakeMcpSessionFactory(proposal, balance);
        var loop = CreateLoop(chatClient.Object, factory, new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Xin chào")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Xin chào.", result.Text);
        Assert.Equal("Bearer agent-token", factory.Authorization);
    }

    [Fact]
    public async Task RunAsync_AddsOneToolResultForEachCallBeforeContinuing()
    {
        IReadOnlyList<ChatMessage>? secondTurnMessages = null;
        var leaveTypeTool = AIFunctionFactory.Create(
            (string name) => """{"status":"found","leaveType":"Nghỉ ốm"}""",
            "find_leave_type");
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
                        "find_leave_type",
                        new Dictionary<string, object?> { ["name"] = "nghỉ ốm" })));
                }

                secondTurnMessages = messages.ToArray();
                return Task.FromResult(new ChatResponse(
                    new ChatMessage(ChatRole.Assistant, "Nghỉ ốm là loại nghỉ phù hợp.")));
            });
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(leaveTypeTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Số dư của tôi?")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Nghỉ ốm là loại nghỉ phù hợp.", result.Text);
        var toolResults = Assert.Single(secondTurnMessages!
            .Where(message => message.Role == ChatRole.Tool)
            .SelectMany(message => message.Contents)
            .OfType<FunctionResultContent>());
        Assert.Equal("balance-call", toolResults.CallId);
        Assert.Equal(2, responseCount);
    }

    [Fact]
    public async Task RunAsync_FormatsBalanceResultsWithoutAnExtraModelTurn()
    {
        var balancePayload =
            """{"status":"ok","year":2026,"balances":[{"leaveType":"Nghỉ phép năm","year":2026,"entitled":12,"used":0,"pending":0,"available":12},{"leaveType":"Nghỉ ốm","year":2026,"entitled":10,"used":0,"pending":0,"available":10}]}""";
        var mcpResult = new
        {
            Content = new[] { new { Type = "text", Text = balancePayload } },
            StructuredContent = new { unexpected = "not the business result" },
            IsError = false
        };
        var balanceTool = AIFunctionFactory.Create(
            (int? year) => mcpResult,
            "get_my_balances");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "balance-call",
            "get_my_balances",
            new Dictionary<string, object?> { ["year"] = 2026 })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(balanceTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Kiểm tra số dư phép năm nay của tôi")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Contains("Năm 2026", result.Text);
        Assert.Contains("Nghỉ phép năm: còn 12 ngày", result.Text);
        Assert.Contains("Nghỉ ốm: còn 10 ngày", result.Text);
        Assert.DoesNotContain("Available", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_ReturnsToolErrorsWithoutAnotherModelTurn()
    {
        var toolErrorPayload =
            """{"status":"error","code":"invalid_request","message":"Ngày chưa hợp lệ."}""";
        var mcpResult = JsonSerializer.Serialize(new
        {
            content = new[] { new { type = "text", text = toolErrorPayload } },
            isError = false
        });
        var leaveTypeTool = AIFunctionFactory.Create(
            (string name) =>
                JsonDocument.Parse(mcpResult).RootElement.Clone(),
            "find_leave_type");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "leave-type-call",
            "find_leave_type",
            new Dictionary<string, object?> { ["name"] = "nghỉ ốm" })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(leaveTypeTool),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tìm loại nghỉ ốm")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("Ngày chưa hợp lệ.", result.Text);
        Assert.Single(chatClient.Invocations);
        Assert.Null(result.PendingAction);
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
                Assert.Contains("thứ sáu 2026-12-04", systemPrompt);
                Assert.DoesNotContain("get_my_balances", systemPrompt, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("propose_create_leave_request", systemPrompt, StringComparison.OrdinalIgnoreCase);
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
    public async Task RunAsync_ConfirmsThroughHrAndDoesNotCallTheModelWhenNoProposalExists()
    {
        var chatClient = new Mock<IChatClient>();
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Đề xuất đã sẵn sàng. Vui lòng xác nhận."),
                new AgentChatMessage("user", "xác nhận, tạo đi")
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Contains("Không có đề xuất", result.Text);
        Assert.DoesNotContain("đã được tạo thành công", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(chatClient.Invocations);
    }

    [Theory]
    [InlineData("Tôi chưa xác nhận, để xem lại.")]
    [InlineData("Xác nhận được không?")]
    [InlineData("Tôi không đồng ý xác nhận.")]
    public async Task RunAsync_DoesNotTreatQuestionsOrNegationsAsConfirmation(string userMessage)
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Mình sẽ chờ phản hồi của bạn.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest(
            [
                new AgentChatMessage("assistant", "Đề xuất đã sẵn sàng, bạn có thể xác nhận."),
                new AgentChatMessage("user", userMessage)
            ]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.Equal("completed", result.Status);
        Assert.Equal("Mình sẽ chờ phản hồi của bạn.", result.Text);
        Assert.Single(chatClient.Invocations);
    }

    [Fact]
    public async Task RunAsync_HidesInternalToolNamesFromAssistantText()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(ChatRole.Assistant, "Tôi sẽ gọi find_leave_type để tra cứu.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tìm loại nghỉ ốm")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.DoesNotContain("find_leave_type", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_DoesNotEchoInternalIdsOrClaimAChatCreatedLeaveRequest()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(
                ChatRole.Assistant,
                "Đơn nghỉ phép đã được tạo thành công. Mã đơn là af9d5aeb-328e-4773-857c-bb0f7f8453ef. Hết hạn UTC.")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tạo đơn nghỉ phép")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.DoesNotContain("af9d5aeb", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("UTC", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("chưa tạo đơn", result.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task RunAsync_HidesInternalJsonPayloads()
    {
        var chatClient = CreateChatClient(new ChatResponse(
            new ChatMessage(
                ChatRole.Assistant,
                """{"arguments":{"leaveTypeId":2,"startDate":"2026-12-02"}}""")));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(),
            new AgentHostOptions());

        var result = await loop.RunAsync(
            new AgentChatRequest([new AgentChatMessage("user", "Tạo đơn nghỉ")]),
            "Bearer agent-token",
            CancellationToken.None);

        Assert.DoesNotContain("leaveTypeId", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("2026-12-02", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunAsync_StopsAtConfiguredIterationLimit()
    {
        var leaveTypeTool = AIFunctionFactory.Create(
            (string name) => """{"status":"found","leaveType":"Nghỉ ốm"}""",
            "find_leave_type");
        var chatClient = CreateChatClient(new ChatResponse(CreateToolCall(
            "leave-type-call",
            "find_leave_type",
            new Dictionary<string, object?> { ["name"] = "nghỉ ốm" })));
        var loop = CreateLoop(
            chatClient.Object,
            new FakeMcpSessionFactory(leaveTypeTool),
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
        TimeProvider? timeProvider = null,
        AgentExecutionService? executionService = null,
        IAgentLeaveRequestOrchestrator? leaveRequestOrchestrator = null) =>
        new(
            chatClient,
            new FakeLeaveRequestOrchestrator(),
            sessionFactory,
            leaveRequestOrchestrator ?? new NoOpLeaveRequestOrchestrator(),
            executionService ?? new AgentExecutionService(
                new NotFoundHttpClientFactory(),
                NullLogger<AgentExecutionService>.Instance),
            options,
            timeProvider ?? TimeProvider.System,
            NullLogger<AgentChatLoop>.Instance);

    private sealed class NoOpLeaveRequestOrchestrator : IAgentLeaveRequestOrchestrator
    {
        public Task<AgentChatResponse?> TryHandleAsync(
            AgentChatRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult<AgentChatResponse?>(null);
    }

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

    private sealed class NotFoundHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new NotFoundHandler())
            {
                BaseAddress = new Uri("http://services.test")
            };
    }

    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
    }
}
