using System.Text.Json;
using AgentService.Application;
using Microsoft.Extensions.AI;

namespace AgentService.Api.Services;

public sealed class AgentChatLoop(
    IChatClient chatClient,
    IAgentMcpSessionFactory mcpSessionFactory,
    AgentHostOptions options,
    ILogger<AgentChatLoop> logger)
{
    private const string SystemPrompt =
        "Bạn là trợ lý nhân sự nội bộ, trả lời bằng tiếng Việt. " +
        "Chỉ dùng dữ liệu trả về từ công cụ để khẳng định số dư hoặc trạng thái đơn. " +
        "Khi cần tạo đơn nghỉ, chỉ gọi propose_create_leave_request; công cụ này tạo đề xuất chờ xác nhận, không tạo đơn. " +
        "Không nói đơn đã được tạo trước khi người dùng xác nhận. Leave Service sẽ kiểm tra lại toàn bộ nghiệp vụ khi thực thi.";

    public async Task<AgentChatResponse> RunAsync(
        AgentChatRequest request,
        string authorization,
        CancellationToken cancellationToken)
    {
        IAgentMcpSession toolsSession;
        try
        {
            toolsSession = await mcpSessionFactory.CreateAsync(authorization, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(exception, "The MCP tool server is unavailable.");
            throw new AgentChatLoopException(
                "mcp_unavailable",
                "Các công cụ nghiệp vụ hiện không khả dụng.",
                StatusCodes.Status503ServiceUnavailable);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(exception, "Connecting to the MCP tool server timed out.");
            throw new AgentChatLoopException(
                "mcp_timeout",
                "Kết nối tới công cụ nghiệp vụ phản hồi quá thời gian.",
                StatusCodes.Status504GatewayTimeout);
        }

        await using var toolsSessionScope = toolsSession;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, SystemPrompt)
        };
        messages.AddRange(request.Messages.Select(message =>
            new ChatMessage(
                string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? ChatRole.Assistant
                    : ChatRole.User,
                message.Content)));

        var chatOptions = new ChatOptions
        {
            Tools = toolsSession.Tools.Cast<AITool>().ToList(),
            MaxOutputTokens = 800
        };

        for (var iteration = 1; iteration <= options.MaxIterations; iteration++)
        {
            var response = await chatClient.GetResponseAsync(messages, chatOptions, cancellationToken);
            if (response.FinishReason == ChatFinishReason.Length)
            {
                throw new AgentChatLoopException(
                    "response_too_long",
                    "Phản hồi của mô hình vượt giới hạn. Vui lòng rút gọn yêu cầu.");
            }

            messages.AddRange(response.Messages);
            var functionCalls = response.Messages
                .SelectMany(message => message.Contents)
                .OfType<FunctionCallContent>()
                .Where(call => !call.InformationalOnly)
                .ToArray();

            if (functionCalls.Length == 0)
            {
                if (string.IsNullOrWhiteSpace(response.Text))
                {
                    throw new AgentChatLoopException(
                        "empty_response",
                        "Trợ lý không tạo được câu trả lời. Vui lòng thử lại.");
                }

                return new AgentChatResponse("completed", response.Text);
            }

            for (var callIndex = 0; callIndex < functionCalls.Length; callIndex++)
            {
                var call = functionCalls[callIndex];
                var tool = toolsSession.Tools.FirstOrDefault(item =>
                    string.Equals(item.Name, call.Name, StringComparison.Ordinal));
                object? toolResult;
                var pendingAction = (AgentPendingActionCard?)null;

                logger.LogInformation(
                    "Agent iteration {Iteration} requested tool {ToolName} with parameter keys {ParameterKeys}.",
                    iteration,
                    call.Name,
                    call.Arguments?.Keys ?? []);

                if (tool is null)
                {
                    toolResult = ToolError("tool_not_found", "Công cụ được yêu cầu không tồn tại.");
                }
                else if (call.Exception is not null)
                {
                    toolResult = ToolError("invalid_tool_arguments", "Tham số công cụ không hợp lệ.");
                }
                else if (call.Arguments is null)
                {
                    toolResult = ToolError("invalid_tool_arguments", "Tham số công cụ không hợp lệ.");
                }
                else
                {
                    var arguments = new AIFunctionArguments();
                    foreach (var argument in call.Arguments)
                    {
                        arguments.Add(argument.Key, argument.Value);
                    }

                    var startedAt = DateTimeOffset.UtcNow;
                    toolResult = await tool.InvokeAsync(arguments, cancellationToken);
                    var resultText = ToResultText(toolResult);
                    pendingAction = TryReadPendingAction(resultText);
                    logger.LogInformation(
                        "Agent tool {ToolName} completed in {DurationMs} ms.",
                        call.Name,
                        (DateTimeOffset.UtcNow - startedAt).TotalMilliseconds);
                }

                messages.Add(new ChatMessage(
                    ChatRole.Tool,
                    [new FunctionResultContent(call.CallId, toolResult)]));

                if (pendingAction is not null)
                {
                    for (var remainingIndex = callIndex + 1;
                         remainingIndex < functionCalls.Length;
                         remainingIndex++)
                    {
                        var remainingCall = functionCalls[remainingIndex];
                        messages.Add(new ChatMessage(
                            ChatRole.Tool,
                            [new FunctionResultContent(
                                remainingCall.CallId,
                                ToolError(
                                    "not_executed",
                                    "Không thực thi thêm công cụ vì đề xuất đang chờ xác nhận người dùng."))]));
                    }

                    return new AgentChatResponse(
                        "awaiting_confirmation",
                        "Đề xuất đã sẵn sàng. Vui lòng xem lại và xác nhận trước khi tạo đơn.",
                        pendingAction);
                }
            }
        }

        throw new AgentChatLoopException(
            "iteration_limit",
            "Trợ lý đã đạt giới hạn xử lý. Vui lòng chia nhỏ yêu cầu.");
    }

    private static string ToResultText(object? result) => result switch
    {
        string text => text,
        JsonElement element when element.ValueKind == JsonValueKind.String => element.GetString() ?? string.Empty,
        JsonElement element => element.GetRawText(),
        _ => JsonSerializer.Serialize(result)
    };

    private static AgentPendingActionCard? TryReadPendingAction(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var status) ||
                status.GetString() != "awaiting_confirmation" ||
                !root.TryGetProperty("id", out var idElement) ||
                !idElement.TryGetGuid(out var id) ||
                !root.TryGetProperty("summary", out var summary) ||
                !root.TryGetProperty("expiresAtUtc", out var expiresAt) ||
                !expiresAt.TryGetDateTime(out var expiry) ||
                !root.TryGetProperty("actionStatus", out var actionStatus))
            {
                return null;
            }

            return new AgentPendingActionCard(
                id,
                summary.GetString() ?? string.Empty,
                expiry,
                actionStatus.GetString() ?? "Pending");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ToolError(string code, string message) =>
        JsonSerializer.Serialize(new { status = "error", code, message });
}

public sealed class AgentChatLoopException(
    string code,
    string message,
    int statusCode = StatusCodes.Status422UnprocessableEntity) : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}
