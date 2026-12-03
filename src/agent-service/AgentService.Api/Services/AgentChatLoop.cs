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
    AgentHostOptions options,
    AgentPromptBuilder promptBuilder,
    ILogger<AgentChatLoop> logger)
{
    private static readonly string[] SupportedIntentPhrases =
    [
        "so du phep",
        "kiem tra so du",
        "ngay lam viec",
        "tra ngay lam viec",
        "kiem tra ngay lam viec",
        "du lieu quyen loi",
        "quyen loi cua toi",
        "phep nam",
        "phep con",
        "co con phep",
        "nghi phep",
        "nghri phep", // Lỗi gõ phổ biến của "nghỉ phép".
        "nghi om",
        "nghi khong luong",
        "xin nghi",
        "xin nghi",
        "muon nghi",
        "xin nghi phep",
        "muon nghi phep",
        "tao don nghi",
        "muon tao don nghi",
        "don nghi",
        "lich nghi",
        "lich phep",
        "khoang nghi",
        "ngay nghi",
        "de xuat nghi",
        "loai nghi",
        "phep con lai",
        "ngay phep con lai",
        "bao nhieu ngay phep",
        "nghi bao nhieu ngay",
        "kiem tra don nghi",
        "trang thai don nghi",
        "don cho duyet",
        "don dang cho duyet",
        "don da duoc duyet",
        "tu choi don nghi",
        "huy don nghi",
        "nghi tu ngay",
        "quy dinh nghi phep",
        "chinh sach nghi phep",
        "ho tro nhung chuc nang",
        "chuc nang nao",
        "ban ho tro gi",
        "ban co the ho tro gi",
        "ban ho tro nhung gi",
        "chuc nang ho tro"
    ];
    private static readonly string[] LeaveContextPhrases =
    [
        "nghi phep",
        "nghi om",
        "don nghi",
        "so du phep",
        "lich nghi",
        "lich phep",
        "khoang nghi",
        "de xuat",
        "loai nghi",
        "ngay nghi",
        "ngay lam viec"
    ];
    private static readonly Regex DateFollowUpPattern = new(
        @"^(?:(?:(?:tu|den|toi)\s*)?(?:ngay\s*)?\d{1,2}[/-]\d{1,2}(?:[/-]\d{2,4})?(?:\s*(?:den|toi|va|-)\s*(?:ngay\s*)?\d{1,2}[/-]\d{1,2}(?:[/-]\d{2,4})?)?|(?:hom nay|ngay mai|ngay kia|ngay mot)(?:\s*(?:den|toi)\s*(?:hom nay|ngay mai|ngay kia|ngay mot))?)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DurationFollowUpPattern = new(
        @"^\d{1,2}\s*(?:ngay(?: lam viec)?|buoi|tuan)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DateMentionPattern = new(
        @"\b\d{1,2}[/-]\d{1,2}(?:[/-]\d{2,4})?\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly string[] RelativeDatePhrases =
    [
        "hom nay",
        "ngay mai",
        "ngay kia",
        "ngay mot"
    ];

    public async Task<AgentChatResponse> RunAsync(
        AgentChatRequest request,
        string authorization,
        CancellationToken cancellationToken)
    {
        var latestUserMessage = request.Messages.LastOrDefault(message =>
            string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;

        // Chỉ dùng bộ nhận diện intent legacy để đo độ bao phủ bằng log.
        // Kết quả này không chặn request, không chọn tool và không thay thế quyết định của LLM.
        var matchedLegacyIntent = IsSupportedIntent(latestUserMessage, request.Messages);
        logger.LogInformation(
            "Agent intent coverage diagnostic: legacyPhraseMatch={LegacyPhraseMatch}, messageLength={MessageLength}.",
            matchedLegacyIntent,
            latestUserMessage.Length);

        IAgentMcpSession toolsSession;
        var mcpConnectionTimer = Stopwatch.StartNew();
        try
        {
            toolsSession = await mcpSessionFactory.CreateAsync(authorization, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            logger.LogError(
                "The MCP tool server is unavailable; exceptionType={ExceptionType}.",
                exception.GetType().Name);
            throw AgentErrorMapper.MapMcpUnavailable();
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(
                "Connecting to the MCP tool server timed out; exceptionType={ExceptionType}.",
                exception.GetType().Name);
            throw AgentErrorMapper.MapMcpTimeout();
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
            new(ChatRole.System, promptBuilder.BuildSystemPrompt())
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
            MaxOutputTokens = 256,
            Temperature = options.Temperature
        };

        var attemptedProposalArguments = new HashSet<string>(StringComparer.Ordinal);

        for (var iteration = 1; iteration <= options.MaxIterations; iteration++)
        {
            var inferenceTimer = Stopwatch.StartNew();
            ChatResponse response;
            try
            {
                response = await AgentRetryPolicy.ExecuteAsync(
                    token => chatClient.GetResponseAsync(messages, chatOptions, token),
                    "LLM inference",
                    retryAllowed: true,
                    cancellationToken,
                    logger);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (AgentChatLoopException)
            {
                throw;
            }
            catch (Exception exception)
            {
                throw AgentErrorMapper.MapProviderFailure(exception, logger);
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

                return new AgentChatResponse("completed", AgentResponseProtector.Protect(response.Text));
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
                    toolResult = AgentToolResultParser.ToolError("tool_not_found", "Công cụ được yêu cầu không tồn tại.");
                }
                else if (call.Exception is not null)
                {
                    toolResult = AgentToolResultParser.ToolError("invalid_tool_arguments", "Tham số công cụ không hợp lệ.");
                }
                else if (call.Arguments is null)
                {
                    toolResult = AgentToolResultParser.ToolError("invalid_tool_arguments", "Tham số công cụ không hợp lệ.");
                }
                else if (call.Name == "propose_create_leave_request" &&
                         !attemptedProposalArguments.Add(JsonSerializer.Serialize(
                             call.Arguments.OrderBy(argument => argument.Key, StringComparer.Ordinal)
                                 .ToDictionary(argument => argument.Key, argument => argument.Value))))
                {
                    toolResult = AgentToolResultParser.ToolError(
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
                        toolResult = await AgentRetryPolicy.ExecuteAsync(
                            async token =>
                            {
                                var result = await tool.InvokeAsync(arguments, token);
                                if (IsReadOnlyTool(call.Name))
                                {
                                    var resultText = AgentToolResultParser.ToResultText(result);
                                    if (AgentToolResultParser.TryReadToolError(resultText, out var toolErrorCode, out _) &&
                                        AgentErrorMapper.TryCreateTransientToolException(toolErrorCode, out var transientException))
                                    {
                                        throw transientException;
                                    }
                                }

                                return result;
                            },
                            $"MCP tool {call.Name}",
                            retryAllowed: IsReadOnlyTool(call.Name),
                            cancellationToken,
                            logger);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (AgentChatLoopException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        throw AgentErrorMapper.MapProviderFailure(exception, logger);
                    }
                    finally
                    {
                        logger.LogInformation(
                            "Agent tool {ToolName} finished in {DurationMs} ms.",
                            call.Name,
                            toolTimer.Elapsed.TotalMilliseconds);
                    }

                    var resultText = AgentToolResultParser.ToResultText(toolResult);
                    if (call.Name == "propose_create_leave_request")
                    {
                        if (AgentToolResultParser.TryReadPendingAction(resultText, out var pendingAction))
                        {
                            return new AgentChatResponse(
                                "awaiting_confirmation",
                                "Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                                pendingAction);
                        }

                        if (AgentToolResultParser.TryReadToolErrorMessage(resultText) is null)
                        {
                            logger.LogError("The proposal tool returned an invalid response.");
                            throw new AgentChatLoopException(
                                "invalid_proposal_response",
                                "Không thể xác minh kết quả chuẩn bị đơn nghỉ. Chưa tạo đơn.",
                                StatusCodes.Status502BadGateway);
                        }
                    }

                    var toolErrorMessage = AgentToolResultParser.TryReadToolErrorMessage(resultText);
                    if (toolErrorMessage is not null &&
                        call.Name is not ("propose_create_leave_request" or "check_my_leave_window"))
                    {
                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(toolErrorMessage));
                    }

                    if (call.Name == "get_my_balances")
                    {
                        var hasStructuredBalance = AgentToolResultParser.TryFormatBalanceResult(resultText, out var balanceMessage);
                        if (!hasStructuredBalance &&
                            !AgentToolResultParser.TryGetPlainToolText(resultText, out balanceMessage))
                        {
                            logger.LogWarning(
                                "The balance tool returned an unsupported payload shape: {PayloadShape}.",
                                AgentToolResultParser.DescribePayloadShape(resultText));
                            throw new AgentChatLoopException(
                                "invalid_balance_response",
                                "Không thể đọc dữ liệu số dư phép. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(balanceMessage));
                    }

                    if (call.Name == "check_working_day_calendar")
                    {
                        if (!AgentToolResultParser.TryFormatCalendarResult(resultText, out var calendarMessage))
                        {
                            logger.LogWarning(
                                "The calendar tool returned an unsupported payload shape: {PayloadShape}.",
                                AgentToolResultParser.DescribePayloadShape(resultText));
                            throw new AgentChatLoopException(
                                "invalid_calendar_response",
                                "Không thể xác minh lịch làm việc cho khoảng ngày này. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(calendarMessage));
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

    private static bool IsReadOnlyTool(string toolName) =>
        toolName is
            "get_today" or
            "get_my_balances" or
            "check_working_day_calendar" or
            "check_my_leave_window";

    private static bool IsSupportedIntent(
        string message,
        IReadOnlyList<AgentChatMessage> conversation)
    {
        var normalized = NormalizeIntentText(message)
            .Trim(' ', '.', ',', ';', '!', '?', ':');
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return false;
        }

        var hasSpecificDate = DateMentionPattern.IsMatch(normalized) ||
                              RelativeDatePhrases.Any(phrase =>
                                  normalized.Contains(phrase, StringComparison.Ordinal));
        var asksSpecificWorkdayStatus =
            normalized.Contains("duoc nghi", StringComparison.Ordinal) ||
            normalized.Contains("co nghi khong", StringComparison.Ordinal) ||
            normalized.Contains("phai di lam", StringComparison.Ordinal) ||
            normalized.Contains("di lam khong", StringComparison.Ordinal) ||
            normalized.Contains("ngay di lam", StringComparison.Ordinal) ||
            normalized.Contains("lam viec khong", StringComparison.Ordinal);
        var isSpecificWorkdayOrHolidayQuestion = hasSpecificDate &&
            (normalized.Contains("ngay lam viec", StringComparison.Ordinal) ||
             normalized.Contains("noel", StringComparison.Ordinal) ||
             normalized.Contains("giang sinh", StringComparison.Ordinal) ||
             normalized.Contains("nghi le", StringComparison.Ordinal) ||
             normalized.Contains("lich nghi", StringComparison.Ordinal) ||
             normalized.Contains("lich phep", StringComparison.Ordinal) ||
             asksSpecificWorkdayStatus);
        if (isSpecificWorkdayOrHolidayQuestion)
        {
            return true;
        }

        if (SupportedIntentPhrases.Any(phrase =>
                normalized.Contains(phrase, StringComparison.Ordinal)))
        {
            return true;
        }

        var previousAssistantMessage = conversation.LastOrDefault(item =>
            string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase));
        if (previousAssistantMessage is null ||
            !HasLeaveContext(previousAssistantMessage.Content))
        {
            return false;
        }

        return IsContextualLeaveFollowUp(normalized);
    }

    private static bool HasLeaveContext(string assistantMessage)
    {
        var normalized = NormalizeIntentText(assistantMessage);
        return LeaveContextPhrases.Any(phrase =>
                   normalized.Contains(phrase, StringComparison.Ordinal)) ||
               normalized.Contains("khoang ngay", StringComparison.Ordinal) ||
               normalized.Contains("ngay cu the can kiem tra", StringComparison.Ordinal) ||
               normalized.Contains("ngay hoac khoang ngay", StringComparison.Ordinal) ||
               normalized.Contains("khoang thoi gian nao", StringComparison.Ordinal) ||
               (normalized.Contains("ngay bat dau", StringComparison.Ordinal) &&
                normalized.Contains("ngay ket thuc", StringComparison.Ordinal) &&
                (normalized.Contains("nghi", StringComparison.Ordinal) ||
                 normalized.Contains("tao don", StringComparison.Ordinal) ||
                 normalized.Contains("thoi luong", StringComparison.Ordinal)));
    }

    private static bool IsContextualLeaveFollowUp(string normalized)
    {
        if (normalized.Length > 100)
        {
            return false;
        }

        if (normalized is "tao lai" or "tao lai don" or
            "dong y" or "khong dong y" or "chua xac nhan" or
            "co" or "khong" or "ok" or "oke" or "duoc" or "roi" or
            "tiep tuc" or "bo sung" or "bi om" or "bi sot" or
            "don cua toi the nao" or "don sao roi" or "don nay" or
            "don truoc" or "ket qua don" or "don bi tu choi roi" or
            "don bi tu choi" or "don da bi tu choi")
        {
            return true;
        }

        // Câu hỏi/phủ định về xác nhận vẫn thuộc luồng nghỉ phép,
        // nhưng chỉ được cho qua bộ lọc phạm vi; không được xem là xác nhận thực thi.
        if (normalized.StartsWith("toi chua xac nhan", StringComparison.Ordinal) ||
            normalized.StartsWith("toi khong dong y xac nhan", StringComparison.Ordinal) ||
            normalized.StartsWith("xac nhan duoc khong", StringComparison.Ordinal) ||
            normalized.StartsWith("de xem lai", StringComparison.Ordinal) ||
            normalized.StartsWith("de toi xem lai", StringComparison.Ordinal) ||
            normalized.StartsWith("toi muon xem lai", StringComparison.Ordinal) ||
            normalized.StartsWith("xac nhan", StringComparison.Ordinal) ||
            normalized.StartsWith("ly do", StringComparison.Ordinal) ||
            normalized.StartsWith("vi bi om", StringComparison.Ordinal) ||
            normalized.StartsWith("vi bi sot", StringComparison.Ordinal))
        {
            return true;
        }

        return DateFollowUpPattern.IsMatch(normalized) ||
               DurationFollowUpPattern.IsMatch(normalized);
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

}
