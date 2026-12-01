using System.Globalization;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentService.Application;
using Microsoft.Extensions.AI;

namespace AgentService.Api.Services;

public sealed class AgentChatLoop(
    IChatClient chatClient,
    ILeaveRequestOrchestrator leaveRequestOrchestrator,
    IAgentMcpSessionFactory mcpSessionFactory,
    IAgentLeaveRequestOrchestrator leaveRequestOrchestrator,
    AgentExecutionService executionService,
    AgentHostOptions options,
    TimeProvider timeProvider,
    ILogger<AgentChatLoop> logger)
{
    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);
    private static readonly string[] InternalToolNames =
    [
        "get_my_balances",
        "find_leave_type",
        "propose_create_leave_request",
        "calculate_numbers"
    ];
    private static readonly Regex InternalGuidPattern = new(
        @"\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InternalIdPattern = new(
        @"\b(?:id|mã)\b[^\r\n.]{0,40}\b(?:là|:)\s*#?\d+\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex InternalPayloadPattern = new(
        @"(?is)(?:\{\s*""(?:arguments|leaveTypeId|startDate|endDate|tool|tool_call_id)""\s*:|```(?:json)?\s*\{)",
        RegexOptions.Compiled);

    private const string SystemPrompt =
        "Bạn là trợ lý nhân sự nội bộ, trả lời bằng tiếng Việt. " +
        "Trả lời ngắn gọn, tự nhiên; không tiết lộ tên công cụ, API, tham số kỹ thuật, JSON nội bộ, UUID, mã định danh hoặc thời gian UTC. " +
        "Chỉ dùng dữ liệu trả về từ công cụ để khẳng định số dư hoặc trạng thái đơn. " +
        "Nếu công cụ tra cứu số dư trả status=no_data, nói rõ chưa có dữ liệu số dư cho năm đó; không suy ra số dư bằng 0. " +
        "Nếu người dùng hỏi năm nay hoặc năm hiện tại, dùng công cụ tra cứu số dư không truyền year để hệ thống tự chọn năm hiện tại; chỉ truyền year khi người dùng nêu rõ một năm khác. " +
        "Với ngày tương đối hoặc thứ trong tuần, truyền nguyên cụm người dùng nói vào công cụ; backend tự chuẩn hóa theo ngày hiện tại Việt Nam. Không tự tính hoặc đoán ngày. " +
        "Khi giải thích ngày trong hội thoại, chỉ dùng ngày cụ thể được cung cấp trong hướng dẫn hệ thống; không tự suy luận lịch. " +
        "Đề xuất nghỉ phép do bộ điều phối nghiệp vụ phía máy chủ xử lý, không do model tự gọi công cụ. Không khẳng định đã tạo đề xuất hoặc đơn nghỉ nếu máy chủ chưa trả thẻ xác nhận hoặc kết quả thực thi. " +
        "Nếu thiếu loại nghỉ, ngày bắt đầu, ngày kết thúc hoặc lý do, đọc lại toàn bộ hội thoại và chỉ hỏi các thông tin còn thiếu; hỏi tất cả mục còn thiếu trong một lần, không hỏi lại dữ liệu người dùng đã cung cấp. " +
        "Dùng công cụ tính toán cho phép tính hoặc so sánh số; không tính nhẩm. " +
        "Tin nhắn xác nhận chỉ thực hiện khi có đúng một đề xuất còn hạn của tài khoản và phiên hiện tại; chỉ báo thành công nếu Leave Service xác nhận đã tạo đơn.";

    public async Task<AgentChatResponse> RunAsync(
        AgentChatRequest request,
        string authorization,
        CancellationToken cancellationToken)
    {
        if (IsConfirmationIntent(request.Messages))
        {
            var confirmation = await executionService.ConfirmPendingAndExecuteAsync(
                authorization,
                cancellationToken);
            return new AgentChatResponse(
                "completed",
                confirmation.Message,
                ActionOutcome: confirmation.ActionOutcome);
        }

        var leaveRequestResponse = await leaveRequestOrchestrator.TryHandleAsync(
            request,
            cancellationToken);
        if (leaveRequestResponse is not null)
        {
            return leaveRequestResponse;
        }

        IAgentMcpSession toolsSession;
        var mcpConnectionTimer = Stopwatch.StartNew();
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
        finally
        {
            logger.LogInformation(
                "Agent MCP session connection finished in {DurationMs} ms.",
                mcpConnectionTimer.Elapsed.TotalMilliseconds);
        }

        await using var toolsSessionScope = toolsSession;

        var messages = new List<ChatMessage>
        {
            new(ChatRole.System, BuildSystemPrompt())
        };
        messages.AddRange(request.Messages.Select(message =>
            new ChatMessage(
                string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)
                    ? ChatRole.Assistant
                    : ChatRole.User,
                message.Content)));

        var availableTools = toolsSession.Tools
            .Where(tool => !string.Equals(
                tool.Name,
                "propose_create_leave_request",
                StringComparison.Ordinal))
            .ToArray();
        var chatOptions = new ChatOptions
        {
            Tools = availableTools.Cast<AITool>().ToList(),
            MaxOutputTokens = 256
        };

        for (var iteration = 1; iteration <= options.MaxIterations; iteration++)
        {
            var inferenceTimer = Stopwatch.StartNew();
            ChatResponse response;
            try
            {
                response = await chatClient.GetResponseAsync(messages, chatOptions, cancellationToken);
            }
            finally
            {
                logger.LogInformation(
                    "Agent LLM inference for iteration {Iteration} completed in {DurationMs} ms.",
                    iteration,
                    inferenceTimer.Elapsed.TotalMilliseconds);
            }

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

                return new AgentChatResponse("completed", ProtectAssistantResponse(response.Text));
            }

            for (var callIndex = 0; callIndex < functionCalls.Length; callIndex++)
            {
                var call = functionCalls[callIndex];
                var tool = availableTools.FirstOrDefault(item =>
                    string.Equals(item.Name, call.Name, StringComparison.Ordinal));
                object? toolResult;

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

                    var toolTimer = Stopwatch.StartNew();
                    try
                    {
                        toolResult = await tool.InvokeAsync(arguments, cancellationToken);
                    }
                    finally
                    {
                        logger.LogInformation(
                            "Agent tool {ToolName} finished in {DurationMs} ms.",
                            call.Name,
                            toolTimer.Elapsed.TotalMilliseconds);
                    }

                    var resultText = ToResultText(toolResult);
                    var toolErrorMessage = TryReadToolErrorMessage(resultText);
                    if (toolErrorMessage is not null)
                    {
                        return new AgentChatResponse(
                            "completed",
                            ProtectAssistantResponse(toolErrorMessage));
                    }

                    if (call.Name == "get_my_balances")
                    {
                        if (!TryFormatBalanceResult(resultText, out var balanceMessage))
                        {
                            logger.LogError("The balance tool returned an invalid response.");
                            throw new AgentChatLoopException(
                                "invalid_balance_response",
                                "Không thể đọc dữ liệu số dư phép. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        return new AgentChatResponse(
                            "completed",
                            ProtectAssistantResponse(balanceMessage));
                    }

                }

                messages.Add(new ChatMessage(
                    ChatRole.Tool,
                    [new FunctionResultContent(call.CallId, toolResult)]));
            }
        }

        throw new AgentChatLoopException(
            "iteration_limit",
            "Trợ lý đã đạt giới hạn xử lý. Vui lòng chia nhỏ yêu cầu.");
    }

    private static string ToResultText(object? result) => result switch
    {
        string text => ExtractMcpToolText(text),
        JsonElement element when element.ValueKind == JsonValueKind.String =>
            ExtractMcpToolText(element.GetString() ?? string.Empty),
        JsonElement element => ExtractMcpToolText(element),
        _ => ExtractMcpToolText(JsonSerializer.Serialize(result))
    };

    private static string ExtractMcpToolText(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object &&
                (TryGetPropertyIgnoreCase(root, "content", out _) ||
                 TryGetPropertyIgnoreCase(root, "structuredContent", out _)))
            {
                return ExtractMcpToolText(root);
            }
        }
        catch (JsonException)
        {
            return result;
        }

        return result;
    }

    private static string ExtractMcpToolText(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object)
        {
            return result.GetRawText();
        }

        if (TryGetPropertyIgnoreCase(result, "content", out var content) &&
            content.ValueKind == JsonValueKind.Array)
        {
            var textBlocks = content.EnumerateArray()
                .Where(block =>
                    block.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(block, "text", out var text) &&
                    text.ValueKind == JsonValueKind.String)
                .Select(block =>
                {
                    TryGetPropertyIgnoreCase(block, "text", out var text);
                    return text.GetString();
                })
                .Where(text => !string.IsNullOrWhiteSpace(text))
                .ToArray();
            if (textBlocks.Length > 0)
            {
                return string.Join(Environment.NewLine, textBlocks);
            }
        }

        if (TryGetPropertyIgnoreCase(result, "structuredContent", out var structuredContent) &&
            structuredContent.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            return structuredContent.GetRawText();
        }

        return result.GetRawText();
    }

    private static bool TryGetPropertyIgnoreCase(
        JsonElement element,
        string propertyName,
        out JsonElement value)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }

    private static string? TryReadToolErrorMessage(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            return root.TryGetProperty("status", out var status) &&
                   status.ValueKind == JsonValueKind.String &&
                   status.GetString() == "error" &&
                   root.TryGetProperty("message", out var message) &&
                   message.ValueKind == JsonValueKind.String &&
                   !string.IsNullOrWhiteSpace(message.GetString())
                ? message.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryFormatBalanceResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            if (!root.TryGetProperty("year", out var yearElement) ||
                !yearElement.TryGetInt32(out var year))
            {
                return false;
            }

            if (status.GetString() == "no_data")
            {
                responseText = $"Năm {year} chưa có dữ liệu số dư phép của bạn.";
                return true;
            }

            if (status.GetString() != "ok" ||
                !root.TryGetProperty("balances", out var balances) ||
                balances.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var lines = new List<string>();
            foreach (var balance in balances.EnumerateArray())
            {
                if (!balance.TryGetProperty("leaveType", out var leaveType) ||
                    leaveType.ValueKind != JsonValueKind.String ||
                    !balance.TryGetProperty("available", out var available) ||
                    !available.TryGetDecimal(out var availableDays) ||
                    !balance.TryGetProperty("entitled", out var entitled) ||
                    !entitled.TryGetDecimal(out var entitledDays) ||
                    !balance.TryGetProperty("used", out var used) ||
                    !used.TryGetDecimal(out var usedDays) ||
                    !balance.TryGetProperty("pending", out var pending) ||
                    !pending.TryGetDecimal(out var pendingDays))
                {
                    return false;
                }

                lines.Add(
                    $"{leaveType.GetString()}: còn {FormatBalance(availableDays)} ngày " +
                    $"(được cấp {FormatBalance(entitledDays)}, đã dùng {FormatBalance(usedDays)}, " +
                    $"đang chờ {FormatBalance(pendingDays)})");
            }

            responseText = lines.Count == 0
                ? $"Năm {year} chưa có dữ liệu số dư phép của bạn."
                : $"Năm {year}, số dư phép của bạn: {string.Join("; ", lines)}.";
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static string FormatBalance(decimal value) =>
        value.ToString("0.##", CultureInfo.InvariantCulture);

    private string BuildSystemPrompt()
    {
        var today = DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime);
        var tomorrow = today.AddDays(1);
        var dayAfterTomorrow = today.AddDays(2);
        var daysSinceMonday = ((int)today.DayOfWeek + 6) % 7;
        var thisMonday = today.AddDays(-daysSinceMonday);
        var currentWeek = string.Join(
            ", ",
            new[]
            {
                $"thứ hai {thisMonday:yyyy-MM-dd}",
                $"thứ ba {thisMonday.AddDays(1):yyyy-MM-dd}",
                $"thứ tư {thisMonday.AddDays(2):yyyy-MM-dd}",
                $"thứ năm {thisMonday.AddDays(3):yyyy-MM-dd}",
                $"thứ sáu {thisMonday.AddDays(4):yyyy-MM-dd}",
                $"thứ bảy {thisMonday.AddDays(5):yyyy-MM-dd}",
                $"chủ nhật {thisMonday.AddDays(6):yyyy-MM-dd}"
            });
        return string.Concat(
            SystemPrompt,
            " Ngày hiện tại theo giờ Việt Nam (UTC+07:00) là ",
            today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "; năm hiện tại là ",
            today.Year.ToString(CultureInfo.InvariantCulture),
            "; ngày mai là ",
            tomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "; ngày mốt/ngày kia là ",
            dayAfterTomorrow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "; ngày trong tuần này là: ",
            currentWeek,
            ".");
    }

    private static string ToolError(string code, string message) =>
        JsonSerializer.Serialize(new { status = "error", code, message });

    private static bool IsConfirmationIntent(IReadOnlyList<AgentChatMessage> messages)
    {
        var lastUserMessage = messages.LastOrDefault(message =>
            string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase));
        if (lastUserMessage is null)
        {
            return false;
        }

        var userText = lastUserMessage.Content.Trim().ToLowerInvariant();
        if (new[]
            {
                "không xác nhận",
                "chưa xác nhận",
                "không đồng ý",
                "không chấp nhận",
                "từ chối",
                "hủy",
                "đừng",
                "chưa muốn"
            }.Any(phrase => userText.Contains(phrase, StringComparison.Ordinal)) ||
            userText.Contains('?') ||
            new[] { "có thể", "làm sao", "như thế nào", "được không" }
                .Any(phrase => userText.Contains(phrase, StringComparison.Ordinal)))
        {
            return false;
        }

        var hasProposal = HasPendingProposalInHistory(messages);
        var affirmativeConfirmation = new[]
        {
            "xác nhận",
            "tôi xác nhận",
            "mình xác nhận",
            "em xác nhận",
            "đồng ý",
            "tôi đồng ý",
            "mình đồng ý",
            "chấp nhận",
            "tôi chấp nhận",
            "confirm",
            "ok, xác nhận",
            "ok xác nhận"
        }.Any(phrase => StartsWithPhrase(userText, phrase));
        var createCommand = new[] { "tạo đi", "tạo luôn", "thực hiện" }
            .Any(phrase => StartsWithPhrase(userText, phrase));
        return affirmativeConfirmation || (hasProposal && createCommand);
    }

    private static bool StartsWithPhrase(string text, string phrase) =>
        text.Equals(phrase, StringComparison.Ordinal) ||
        text.StartsWith(phrase + " ", StringComparison.Ordinal) ||
        text.StartsWith(phrase + ",", StringComparison.Ordinal) ||
        text.StartsWith(phrase + ".", StringComparison.Ordinal) ||
        text.StartsWith(phrase + "!", StringComparison.Ordinal);

    private static bool HasPendingProposalInHistory(IReadOnlyList<AgentChatMessage> messages) =>
        messages.Any(message =>
            string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase) &&
            message.Content.Contains("đề xuất", StringComparison.OrdinalIgnoreCase) &&
            (message.Content.Contains("xác nhận", StringComparison.OrdinalIgnoreCase) ||
             message.Content.Contains("chờ", StringComparison.OrdinalIgnoreCase)));

    private static string ProtectAssistantResponse(string text)
    {
        if (InternalToolNames.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase)))
        {
            return "Mình không thể hiển thị chi tiết kỹ thuật nội bộ. Hãy cung cấp thông tin còn thiếu; đề xuất hợp lệ sẽ có thẻ để bạn kiểm tra.";
        }

        if (InternalGuidPattern.IsMatch(text) ||
            InternalIdPattern.IsMatch(text) ||
            InternalPayloadPattern.IsMatch(text) ||
            text.Contains("UTC", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("expiresAt", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("mã đơn là", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("đã tạo đơn thành công", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("đã được tạo thành công", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("đơn đã được tạo", StringComparison.OrdinalIgnoreCase))
        {
            return "Tin nhắn này chưa tạo đơn. Nếu có thẻ đề xuất, hãy bấm “Xác nhận tạo đơn”; nếu chưa có thẻ, hãy gửi lại thông tin nghỉ.";
        }

        return text;
    }
}

public sealed class AgentChatLoopException(
    string code,
    string message,
    int statusCode = StatusCodes.Status422UnprocessableEntity) : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}
