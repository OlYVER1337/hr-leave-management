using System.Diagnostics;
using System.Text.Json;
using AgentService.Application;
using Microsoft.Extensions.AI;
using Google.GenAI.Types;

namespace AgentService.Api.Services;

public sealed class AgentChatLoop(
    IChatClient chatClient,
    IAgentMcpSessionFactory mcpSessionFactory,
    AgentHostOptions options,
    AgentPromptBuilder promptBuilder,
    ILogger<AgentChatLoop> logger)
{
    public async Task<AgentChatResponse> RunAsync(
        AgentChatRequest request,
        string authorization,
        CancellationToken cancellationToken)
    {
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
            Temperature = options.Temperature,
            RawRepresentationFactory = _ => new GenerateContentConfig
            {
                // Agent xử lý giới hạn độ dài; không để SDK tự phát sinh request tiếp theo ngoài vòng lặp.
                AutomaticContinuation = false
            }
        };

        var attemptedToolCalls = new HashSet<string>(StringComparer.Ordinal);
        var toolCallCount = 0;
        var maxIterations = options.EffectiveMaxIterations;
        var maxToolCalls = options.EffectiveMaxToolCalls;

        logger.LogInformation(
            "Agent orchestration limits: maxIterations={MaxIterations}, maxToolCalls={MaxToolCalls}.",
            maxIterations,
            maxToolCalls);

        for (var iteration = 1; iteration <= maxIterations; iteration++)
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

            logger.LogInformation(
                "Agent LLM usage: model={ModelId}, inputMessages={InputMessageCount}, inputCharacters={InputCharacters}, inputTokens={InputTokens}, outputTokens={OutputTokens}, reasoningTokens={ReasoningTokens}, cachedInputTokens={CachedInputTokens}, totalTokens={TotalTokens}.",
                response.ModelId,
                messages.Count,
                messages.Sum(message => message.Text.Length),
                response.Usage?.InputTokenCount,
                response.Usage?.OutputTokenCount,
                response.Usage?.ReasoningTokenCount,
                response.Usage?.CachedInputTokenCount,
                response.Usage?.TotalTokenCount);

            if (response.FinishReason == ChatFinishReason.Length ||
                response.RawRepresentation is GenerateContentResponse rawResponse &&
                rawResponse.Candidates?.Any(candidate => candidate.FinishReason == FinishReason.Continuation) == true)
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
                var normalizedArguments = call.Arguments is null
                    ? null
                    : AgentToolArgumentNormalizer.Normalize(
                        call.Name,
                        call.Arguments,
                        request.Messages.Select(message => (message.Role, message.Content)),
                        promptBuilder.GetCurrentDate());
                var tool = availableTools.FirstOrDefault(item =>
                    string.Equals(item.Name, call.Name, StringComparison.Ordinal));
                object? toolResult;

                logger.LogInformation(
                    "Agent iteration {Iteration} requested tool {ToolName} with parameter keys {ParameterKeys}.",
                    iteration,
                    call.Name,
                    call.Arguments?.Keys ?? []);

                toolCallCount++;
                var toolCallSignature = normalizedArguments is null
                    ? null
                    : CreateToolCallSignature(call.Name, normalizedArguments);

                if (toolCallCount > maxToolCalls)
                {
                    toolResult = AgentToolResultParser.ToolError(
                        "tool_call_limit",
                        "Đã đạt giới hạn số lần tra cứu trong yêu cầu này. Hãy tổng hợp dữ liệu đã có và nêu rõ phần chưa thể xác minh.");
                }
                else if (tool is null)
                {
                    toolResult = AgentToolResultParser.ToolError("tool_not_found", "Công cụ được yêu cầu không tồn tại.");
                }
                else if (call.Arguments is null || call.Exception is not null)
                {
                    toolResult = AgentToolResultParser.ToolError("invalid_tool_arguments", "Tham số công cụ không hợp lệ.");
                }
                else if (call.Name == "propose_create_leave_request" &&
                         AgentToolArgumentNormalizer.HasUnsubstantiatedGenericReason(
                             normalizedArguments!,
                             request.Messages.Select(message => (message.Role, message.Content))))
                {
                    // Do not send this guard as a tool result back to Gemini:
                    // a model may repeat the same invalid call until the iteration limit.
                    // Return a deterministic clarification directly to the user.
                    logger.LogInformation(
                        "Blocked leave proposal because the reason was missing or unsupported by recent user messages.");
                    return new AgentChatResponse(
                        "completed",
                        AgentResponseProtector.Protect(
                            "Bạn vui lòng cho biết lý do nghỉ cụ thể. Chưa tạo đề xuất."));
                }
                else if (toolCallSignature is not null && !attemptedToolCalls.Add(toolCallSignature))
                {
                    var isProposal = GetPendingActionType(call.Name) is not null;
                    toolResult = AgentToolResultParser.ToolError(
                        isProposal ? "duplicate_proposal_attempt" : "duplicate_tool_call",
                        isProposal
                            ? "Đề xuất này đã được kiểm tra. Hãy giải thích kết quả trước đó hoặc yêu cầu người dùng thay đổi thông tin; không gọi lại cùng đề xuất."
                            : "Công cụ này đã được gọi với cùng tham số trong yêu cầu hiện tại. Hãy sử dụng kết quả đã có, không lặp lại lời gọi.");
                }
                else
                {
                    var arguments = new AIFunctionArguments();
                    foreach (var argument in normalizedArguments!)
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
                    var expectedActionType = GetPendingActionType(call.Name);
                    if (expectedActionType is not null &&
                        AgentToolResultParser.TryReadPendingAction(resultText, expectedActionType, out var pendingAction) &&
                        pendingAction is not null)
                    {
                        var confirmationMessage = pendingAction.ActionType switch
                        {
                            "LEAVE_CANCEL" => "Đề xuất hủy đơn nghỉ đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                            "LEAVE_DECISION" when pendingAction.Decision == "approve" => "Đề xuất duyệt đơn nghỉ đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                            "LEAVE_DECISION" when pendingAction.Decision == "reject" => "Đề xuất từ chối đơn nghỉ đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác.",
                            _ => "Đề xuất nghỉ phép đã được chuẩn bị. Vui lòng kiểm tra thẻ bên dưới và xác nhận nếu thông tin chính xác."
                        };
                        return new AgentChatResponse(
                            "awaiting_confirmation",
                            confirmationMessage,
                            pendingAction);
                    }

                    if (call.Name == "get_employee_summary")
                    {
                        if (AgentToolResultParser.TryReadToolError(
                            resultText, out var employeeSummaryErrorCode, out _))
                        {
                            logger.LogWarning(
                                "Employee summary tool returned a mapped error: errorCode={ErrorCode}.",
                                employeeSummaryErrorCode);
                            if (functionCalls.Length == 1)
                            {
                                return new AgentChatResponse(
                                    "completed",
                                    AgentResponseProtector.Protect(
                                        AgentErrorMapper.GetToolErrorMessage(employeeSummaryErrorCode)));
                            }
                        }
                        else
                        {
                            if (!AgentToolResultParser.TryFormatEmployeeSummaryResult(resultText, out var employeeSummaryMessage))
                            {
                                logger.LogWarning(
                                    "The employee summary tool returned an unsupported payload shape: {PayloadShape}.",
                                    AgentToolResultParser.DescribePayloadShape(resultText));
                                throw new AgentChatLoopException(
                                    "invalid_employee_summary_response",
                                    "Không thể đọc thống kê nhân sự. Vui lòng thử lại.",
                                    StatusCodes.Status502BadGateway);
                            }

                            if (functionCalls.Length == 1)
                            {
                                return new AgentChatResponse(
                                    "completed",
                                    AgentResponseProtector.Protect(employeeSummaryMessage));
                            }
                        }
                    }

                    if (functionCalls.Length == 1 &&
                        call.Name == "search_employee_information" &&
                        AgentToolResultParser.TryFormatEmployeeInformationResult(resultText, out var employeeInformationMessage))
                    {
                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(employeeInformationMessage));
                    }

                    if (functionCalls.Length == 1 &&
                        call.Name == "search_employee_leave_requests" &&
                        AgentToolResultParser.TryFormatAmbiguousEmployeeResult(resultText, out var employeeSelectionMessage))
                    {
                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(employeeSelectionMessage));
                    }

                    if (functionCalls.Length == 1 &&
                        call.Name == "search_employee_leave_requests" &&
                        AgentToolResultParser.TryFormatEmployeeLeaveRequestsResult(resultText, out var employeeLeaveRequestsMessage))
                    {
                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(employeeLeaveRequestsMessage));
                    }

                    if (AgentToolResultParser.TryReadToolError(resultText, out var toolErrorCode, out _))
                    {
                        logger.LogWarning(
                            "Agent tool returned mapped error: tool={ToolName}, errorCode={ErrorCode}.",
                            call.Name,
                            toolErrorCode);
                        if (functionCalls.Length == 1)
                        {
                            return new AgentChatResponse(
                                "completed",
                                AgentResponseProtector.Protect(AgentErrorMapper.GetToolErrorMessage(toolErrorCode)));
                        }
                    }

                    if (call.Name == "get_leave_request_summary")
                    {
                        if (!AgentToolResultParser.TryFormatLeaveRequestSummaryResult(resultText, out var leaveSummaryMessage))
                        {
                            logger.LogWarning(
                                "The leave request summary tool returned an unsupported payload shape: {PayloadShape}.",
                                AgentToolResultParser.DescribePayloadShape(resultText));
                            throw new AgentChatLoopException(
                                "invalid_leave_summary_response",
                                "Không thể đọc thống kê đơn nghỉ trong phạm vi quyền hiện tại. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        if (functionCalls.Length == 1)
                        {
                            return new AgentChatResponse(
                                "completed",
                                AgentResponseProtector.Protect(leaveSummaryMessage));
                        }
                    }

                    if (functionCalls.Length == 1 &&
                        call.Name == "propose_create_leave_request" &&
                        AgentToolResultParser.TryFormatOverlappingLeaveWindow(resultText, out var overlapMessage))
                    {
                        return new AgentChatResponse(
                            "completed",
                            AgentResponseProtector.Protect(overlapMessage));
                    }

                    if (call.Name is "propose_create_leave_request" or "propose_cancel_leave_request" or "propose_leave_decision" or "propose_approve_latest_leave_request")
                    {
                        logger.LogError("The leave action proposal tool returned an invalid response.");
                        throw new AgentChatLoopException(
                            "invalid_proposal_response",
                            "Không thể xác minh kết quả chuẩn bị đơn nghỉ. Chưa tạo đơn.",
                            StatusCodes.Status502BadGateway);
                    }

                    if (call.Name == "get_my_balances")
                    {
                        if (!AgentToolResultParser.TryGetPlainToolText(resultText, out var balanceMessage))
                        {
                            logger.LogWarning(
                                "The balance tool returned an unsupported payload shape: {PayloadShape}.",
                                AgentToolResultParser.DescribePayloadShape(resultText));
                            throw new AgentChatLoopException(
                                "invalid_balance_response",
                                "Không thể đọc dữ liệu số dư phép. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        if (functionCalls.Length == 1)
                        {
                            return new AgentChatResponse(
                                "completed",
                                AgentResponseProtector.Protect(balanceMessage));
                        }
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

                        if (functionCalls.Length == 1)
                        {
                            return new AgentChatResponse(
                                "completed",
                                AgentResponseProtector.Protect(calendarMessage));
                        }
                    }

                    if (call.Name == "check_my_leave_window")
                    {
                        if (!AgentToolResultParser.TryFormatLeaveWindowResult(resultText, out var leaveWindowMessage))
                        {
                            logger.LogWarning(
                                "The leave-window tool returned an unsupported payload shape: {PayloadShape}",
                                AgentToolResultParser.DescribePayloadShape(resultText));
                            throw new AgentChatLoopException(
                                "invalid_leave_window_response",
                                "Không thể xác minh lịch nghỉ trong khoảng ngày này. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        if (functionCalls.Length == 1)
                        {
                            return new AgentChatResponse(
                                "completed",
                                AgentResponseProtector.Protect(leaveWindowMessage));
                        }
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

    private static string CreateToolCallSignature(
        string toolName,
        IEnumerable<KeyValuePair<string, object?>> arguments)
    {
        var orderedArguments = arguments
            .OrderBy(argument => argument.Key, StringComparer.Ordinal)
            .ToDictionary(argument => argument.Key, argument => argument.Value);

        return JsonSerializer.Serialize(new
        {
            ToolName = toolName,
            Arguments = orderedArguments
        });
    }

    private static string? GetPendingActionType(string toolName) =>
        toolName switch
        {
            "propose_create_leave_request" => "LEAVE_CREATE",
            "propose_cancel_leave_request" => "LEAVE_CANCEL",
            "propose_leave_decision" or "propose_approve_latest_leave_request" => "LEAVE_DECISION",
            _ => null
        };

    private static bool IsReadOnlyTool(string toolName) =>
        toolName is
            "get_today" or
            "get_my_balances" or
            "get_employee_summary" or
            "get_leave_request_summary" or
            "get_my_leave_requests" or
            "search_employee_information" or
            "search_employee_leave_requests" or
            "get_leave_request_details" or
            "get_my_leave_calendar" or
            "get_hr_holidays" or
            "get_leave_policies" or
            "get_pending_leave_approvals" or
            "check_working_day_calendar" or
            "check_my_leave_window";

}
