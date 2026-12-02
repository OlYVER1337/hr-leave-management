using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AgentService.Application;
using Microsoft.Extensions.AI;

namespace AgentService.Api.Services;

public sealed class AgentChatLoop(
    IChatClient chatClient,
    IAgentMcpSessionFactory mcpSessionFactory,
    AgentDownstreamClient downstreamClient,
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
    private static readonly Regex BalanceIntentPattern = new(
        @"\b(?:so\s+du|con\s+bao\s+nhieu|bao\s+nhieu\s+ngay)\b|\b(?:ngay|phep|nghi|ngi)\b.{0,32}\b(?:du|con(?:\s+lai)?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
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
        "Với yêu cầu nghỉ phép, dùng toàn bộ lịch sử hội thoại để hiểu ý định và quyết định nên hỏi thêm hay chuẩn bị đề xuất; không dựa vào mẫu câu cố định. " +
        "Nếu người dùng chỉ hỏi cách tạo đơn, hãy giải thích ngắn gọn các thông tin cần chuẩn bị (loại nghỉ, khoảng ngày và lý do); nếu họ cung cấp thông tin để lập đơn thì tiếp tục quy trình, không hỏi thừa xác nhận bắt đầu. " +
        "Khi người dùng muốn tạo đơn, tổng hợp loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do từ tất cả tin nhắn; thông tin mới được nêu rõ sẽ thay thế thông tin cũ tương ứng. " +
        "Phải có loại nghỉ do người dùng chọn rõ ràng; tuyệt đối không suy ra loại nghỉ từ lý do (ví dụ lý do bị ốm không tự biến phép năm thành nghỉ ốm). " +
        "Nếu thiếu hoặc mơ hồ bất kỳ trường nào, hãy hỏi tự nhiên đúng phần còn thiếu, không hỏi lại dữ liệu đã rõ và không gọi công cụ chuẩn bị đề xuất. " +
        "Khi đủ cả bốn trường rõ ràng, gọi công cụ chuẩn bị đề xuất đúng một lần. Gửi cụm ngày người dùng nói (ví dụ ngày mai, 2/12, thứ sáu tuần này) để backend tự chuẩn hóa; không tự tính ngày hoặc ngày làm việc. " +
        "Không cần tra cứu danh mục loại nghỉ riêng trước khi chuẩn bị; backend sẽ đối chiếu tên loại nghỉ với danh mục HR. " +
        "Công cụ chuẩn bị đề xuất chỉ kiểm tra nghiệp vụ và tạo đề xuất chờ xác nhận, không tạo đơn nghỉ thật. Chỉ thông báo có đề xuất khi công cụ trả kết quả hợp lệ; người dùng phải xác nhận riêng trước khi tạo đơn. " +
        "Nếu công cụ từ chối vì số dư, trùng lịch hoặc quy tắc nghiệp vụ, hãy giải thích đúng kết quả công cụ, không lặp lại cùng yêu cầu và không khẳng định đã tạo đơn. " +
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

        var latestUserMessage = request.Messages.LastOrDefault(message =>
            string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;
        if (IsGreetingMessage(latestUserMessage))
        {
            return new AgentChatResponse(
                "completed",
                "Chào bạn! Tôi có thể hỗ trợ tra cứu số dư phép, kiểm tra đơn nghỉ hoặc chuẩn bị đơn nghỉ phép.");
        }

        if (TryGetBalanceIntent(
                latestUserMessage,
                out var requestedYear,
                out var requestedLeaveType))
        {
            var balanceSummary = await downstreamClient.GetMyBalancesSummaryAsync(
                requestedYear,
                cancellationToken,
                requestedLeaveType);
            return new AgentChatResponse("completed", ProtectAssistantResponse(balanceSummary));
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

        var availableTools = toolsSession.Tools.ToArray();
        var chatOptions = new ChatOptions
        {
            Tools = availableTools.Cast<AITool>().ToList(),
            MaxOutputTokens = 256
        };

        var attemptedProposalArguments = new HashSet<string>(StringComparer.Ordinal);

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
                else if (call.Name == "propose_create_leave_request" &&
                         !attemptedProposalArguments.Add(JsonSerializer.Serialize(
                             call.Arguments.OrderBy(argument => argument.Key, StringComparer.Ordinal)
                                 .ToDictionary(argument => argument.Key, argument => argument.Value))))
                {
                    toolResult = ToolError(
                        "duplicate_proposal_attempt",
                        "Thông tin này đã được kiểm tra. Hãy giải thích kết quả trước đó hoặc yêu cầu người dùng thay đổi thông tin; không gọi lại cùng đề xuất.");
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
                    if (call.Name == "propose_create_leave_request")
                    {
                        if (TryReadPendingAction(resultText, out var pendingAction))
                        {
                            return new AgentChatResponse(
                                "awaiting_confirmation",
                                "Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                                pendingAction);
                        }

                        if (TryReadToolErrorMessage(resultText) is null)
                        {
                            logger.LogError("The proposal tool returned an invalid response.");
                            throw new AgentChatLoopException(
                                "invalid_proposal_response",
                                "Không thể xác minh kết quả chuẩn bị đơn nghỉ. Chưa tạo đơn.",
                                StatusCodes.Status502BadGateway);
                        }
                    }

                    var toolErrorMessage = TryReadToolErrorMessage(resultText);
                    if (toolErrorMessage is not null &&
                        call.Name != "propose_create_leave_request")
                    {
                        return new AgentChatResponse(
                            "completed",
                            ProtectAssistantResponse(toolErrorMessage));
                    }

                    if (call.Name == "get_my_balances")
                    {
                        var hasStructuredBalance = TryFormatBalanceResult(resultText, out var balanceMessage);
                        if (!hasStructuredBalance &&
                            !TryGetPlainToolText(resultText, out balanceMessage))
                        {
                            logger.LogWarning(
                                "The balance tool returned an unsupported payload shape: {PayloadShape}.",
                                DescribePayloadShape(resultText));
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
            return ExtractMcpToolText(document.RootElement);
        }
        catch (JsonException)
        {
            // Một số adapter trả JSON đã được encode thành chuỗi JSON.
            return result;
        }
    }

    private static string ExtractMcpToolText(JsonElement result)
    {
        if (result.ValueKind == JsonValueKind.String)
        {
            var text = result.GetString();
            return string.IsNullOrWhiteSpace(text)
                ? result.GetRawText()
                : ExtractMcpToolText(text);
        }

        if (result.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in result.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    TryGetPropertyIgnoreCase(item, "text", out var textBlock) &&
                    textBlock.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(textBlock.GetString()))
                {
                    return ExtractMcpToolText(textBlock.GetString()!);
                }
            }

            return result.GetRawText();
        }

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
                return ExtractMcpToolText(string.Join(Environment.NewLine, textBlocks));
            }
        }

        foreach (var propertyName in new[] { "structuredContent", "result", "data", "payload", "output" })
        {
            if (TryGetPropertyIgnoreCase(result, propertyName, out var nested) &&
                nested.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
            {
                return ExtractMcpToolText(nested);
            }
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

    private static bool TryReadPendingAction(
        string result,
        out AgentPendingActionCard? pendingAction)
    {
        pendingAction = null;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                status.GetString() != "awaiting_confirmation" ||
                !root.TryGetProperty("id", out var idElement) ||
                !idElement.TryGetGuid(out var id) ||
                !root.TryGetProperty("summary", out var summaryElement) ||
                summaryElement.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("expiresAtUtc", out var expiryElement) ||
                !expiryElement.TryGetDateTime(out var expiry) ||
                !root.TryGetProperty("actionStatus", out var actionStatusElement) ||
                actionStatusElement.ValueKind != JsonValueKind.String)
            {
                return false;
            }

            pendingAction = new AgentPendingActionCard(
                id,
                summaryElement.GetString() ?? string.Empty,
                expiry,
                actionStatusElement.GetString() ?? "Pending");
            return !string.IsNullOrWhiteSpace(pendingAction.Summary);
        }
        catch (JsonException)
        {
            return false;
        }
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

    private static bool TryGetPlainToolText(string result, out string text)
    {
        text = result.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        // Không bao giờ hiển thị JSON thô hoặc payload kỹ thuật như câu trả lời cho người dùng.
        try
        {
            using var document = JsonDocument.Parse(text);
            return false;
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static bool TryFormatBalanceResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !TryGetInt32Property(root, "year", out var year))
            {
                return false;
            }

            if (string.Equals(status.GetString(), "no_data", StringComparison.OrdinalIgnoreCase))
            {
                responseText = $"Năm {year} chưa có dữ liệu số dư phép của bạn.";
                return true;
            }

            if (!string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetPropertyIgnoreCase(root, "balances", out var balances) ||
                balances.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var lines = new List<string>();
            foreach (var balance in balances.EnumerateArray())
            {
                if (balance.ValueKind != JsonValueKind.Object ||
                    !TryGetLeaveTypeName(balance, out var leaveTypeName) ||
                    !TryGetDecimalProperty(balance, "available", out var availableDays) ||
                    !TryGetDecimalProperty(balance, "entitled", out var entitledDays) ||
                    !TryGetDecimalProperty(balance, "used", out var usedDays) ||
                    !TryGetDecimalProperty(balance, "pending", out var pendingDays))
                {
                    return false;
                }

                lines.Add(
                    $"{leaveTypeName}: còn {FormatBalance(availableDays)} ngày " +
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

    private static bool TryGetLeaveTypeName(JsonElement balance, out string name)
    {
        foreach (var propertyName in new[] { "leaveType", "leaveTypeName", "typeName" })
        {
            if (!TryGetPropertyIgnoreCase(balance, propertyName, out var value))
            {
                continue;
            }

            if (value.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(value.GetString()))
            {
                name = value.GetString()!.Trim();
                return true;
            }

            if (value.ValueKind == JsonValueKind.Object &&
                (TryGetPropertyIgnoreCase(value, "name", out var nestedName) ||
                 TryGetPropertyIgnoreCase(value, "displayName", out nestedName)) &&
                nestedName.ValueKind == JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(nestedName.GetString()))
            {
                name = nestedName.GetString()!.Trim();
                return true;
            }
        }

        name = string.Empty;
        return false;
    }

    private static bool TryGetDecimalProperty(JsonElement element, string propertyName, out decimal value)
    {
        value = default;
        if (!TryGetPropertyIgnoreCase(element, propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetDecimal(out value);
        }

        return property.ValueKind == JsonValueKind.String &&
               decimal.TryParse(
                   property.GetString(),
                   NumberStyles.Number,
                   CultureInfo.InvariantCulture,
                   out value);
    }

    private static bool TryGetInt32Property(JsonElement element, string propertyName, out int value)
    {
        value = default;
        if (!TryGetPropertyIgnoreCase(element, propertyName, out var property))
        {
            return false;
        }

        if (property.ValueKind == JsonValueKind.Number)
        {
            return property.TryGetInt32(out value);
        }

        return property.ValueKind == JsonValueKind.String &&
               int.TryParse(property.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static string DescribePayloadShape(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            var rootFields = root.ValueKind == JsonValueKind.Object
                ? string.Join(",", root.EnumerateObject().Select(property => property.Name).Take(20))
                : root.ValueKind.ToString();
            var balanceFields = string.Empty;
            if (root.ValueKind == JsonValueKind.Object &&
                TryGetPropertyIgnoreCase(root, "balances", out var balances) &&
                balances.ValueKind == JsonValueKind.Array &&
                balances.GetArrayLength() > 0 &&
                balances[0].ValueKind == JsonValueKind.Object)
            {
                balanceFields = string.Join(",", balances[0].EnumerateObject().Select(property => property.Name).Take(20));
            }

            return $"root=[{rootFields}]; balance=[{balanceFields}]";
        }
        catch (JsonException)
        {
            return $"non-json length={result.Length}";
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

    private static bool IsGreetingMessage(string message)
    {
        var normalized = NormalizeIntentText(message).Trim(' ', '.', ',', ';', '!', '?');
        return normalized is "hello" or "hi" or "hey" or "xin chao" or "chao" or "chao ban" or "alo";
    }

    private static bool TryGetBalanceIntent(
        string message,
        out int? year,
        out string? leaveTypeName)
    {
        year = null;
        leaveTypeName = null;
        var normalized = NormalizeIntentText(message);
        if (!BalanceIntentPattern.IsMatch(normalized))
        {
            return false;
        }

        var yearMatch = Regex.Match(
            normalized,
            @"\b(?:nam|year)\s+(?<year>20\d{2})\b",
            RegexOptions.CultureInvariant);
        if (!yearMatch.Success)
        {
            yearMatch = Regex.Match(normalized, @"\b(?<year>20\d{2})\b", RegexOptions.CultureInvariant);
        }

        if (yearMatch.Success &&
            int.TryParse(
                yearMatch.Groups["year"].Value,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out var parsedYear) &&
            parsedYear is >= 2000 and <= 2100)
        {
            year = parsedYear;
        }

        leaveTypeName = GetBalanceLeaveTypeFilter(normalized);
        return true;
    }

    private static string? GetBalanceLeaveTypeFilter(string normalizedMessage)
    {
        if (Regex.IsMatch(
                normalizedMessage,
                @"\b(?:nghi\s+om|om\s+dau|nghi\s+benh|sick\s+leave)\b",
                RegexOptions.CultureInvariant))
        {
            return "Nghỉ ốm";
        }

        if (Regex.IsMatch(
                normalizedMessage,
                @"\b(?:nghi\s+khong\s+luong|khong\s+huong\s+luong|unpaid\s+leave)\b",
                RegexOptions.CultureInvariant))
        {
            return "Nghỉ không lương";
        }

        if (Regex.IsMatch(
                normalizedMessage,
                @"\b(?:nghi\s+phep\s+nam|phep\s+nam|phep\s+thuong\s+nien|annual\s+leave)\b",
                RegexOptions.CultureInvariant))
        {
            return "Nghỉ phép năm";
        }

        return null;
    }

    private static string NormalizeIntentText(string value)
    {
        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var withoutDiacritics = new string(decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray());
        return withoutDiacritics
            .Normalize(NormalizationForm.FormC)
            .Replace('đ', 'd');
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
            return "Mình có thể hỗ trợ tra cứu số dư phép, kiểm tra đơn nghỉ hoặc chuẩn bị đơn nghỉ phép. Bạn cần hỗ trợ nội dung nào?";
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
