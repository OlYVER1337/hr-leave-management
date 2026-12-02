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
    TimeProvider timeProvider,
    ILogger<AgentChatLoop> logger)
{
    private static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);
    private static readonly string[] InternalToolNames =
    [
        "get_today",
        "get_my_balances",
        "check_working_day_calendar",
        "check_my_leave_window",
        "propose_create_leave_request"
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

    private const string SystemPrompt =
        "Bạn là trợ lý nhân sự nội bộ, trả lời bằng tiếng Việt. " +
        "Phạm vi hỗ trợ duy nhất là nghiệp vụ nghỉ phép của nhân viên: tra cứu số dư phép, kiểm tra ngày làm việc và các đơn nghỉ bị trùng trong khoảng ngày cụ thể, chuẩn bị đề xuất nghỉ và hướng dẫn xác nhận đơn. Không phải chatbot đa năng. Nếu người dùng hỏi nội dung ngoài phạm vi này, từ chối ngắn gọn và chỉ nhắc các chức năng được hỗ trợ; tuyệt đối không viết mã, giải bài toán hoặc trả lời chủ đề ngoài nghiệp vụ nghỉ phép. " +
        "Trả lời ngắn gọn, tự nhiên; không tiết lộ tên công cụ, API, tham số kỹ thuật, JSON nội bộ, UUID, mã định danh hoặc thời gian UTC. " +
        "Chỉ dùng dữ liệu trả về từ công cụ để khẳng định số dư, ngày làm việc hoặc tình trạng đơn trùng. Không tự khẳng định lịch nghỉ lễ hay lịch nghỉ cá nhân nói chung khi không có dữ liệu từ công cụ; công cụ hiện chỉ kiểm tra ngày làm việc và đơn trùng trong khoảng ngày cụ thể. Nếu người dùng hỏi ngày làm việc nhưng chưa nêu ngày hoặc khoảng ngày, hãy hỏi đúng ngày cần kiểm tra. Nếu người dùng hỏi về một ngày cụ thể bằng các cách diễn đạt như 'ngày 24/12 có được nghỉ không', 'ngày 24/12 có phải đi làm không' hoặc 'ngày đó có đi làm không', coi đây là yêu cầu tra cứu lịch HR và dùng check_working_day_calendar; truyền cùng ngày vào startDate và endDate. Phân biệt ngày nghỉ theo lịch HR với đơn nghỉ cá nhân: chỉ kết luận ngày được nghỉ khi công cụ xác nhận ngày không làm việc theo lịch HR hoặc đơn nghỉ đã được duyệt; đơn đang chờ duyệt chỉ là thông tin trùng lịch, không đồng nghĩa đã được phép nghỉ. Nếu người dùng hỏi danh sách lịch nghỉ chung mà không cung cấp khoảng ngày, phải nói rõ chưa có chức năng tra cứu danh sách tổng quát và hỏi khoảng ngày cần kiểm tra. " +
        "Nếu công cụ tra cứu số dư trả status=no_data, nói rõ chưa có dữ liệu số dư cho năm đó; không suy ra số dư bằng 0. " +
        "Nếu người dùng hỏi năm nay hoặc năm hiện tại, dùng công cụ tra cứu số dư không truyền year để hệ thống tự chọn năm hiện tại; chỉ truyền year khi người dùng nêu rõ một năm khác. Loại nghỉ không lương (UNPAID) không có hạn mức quota ngày/năm cố định và không trừ vào số dư phép; điều đó không có nghĩa được tự nghỉ không cần phê duyệt, thời gian nghỉ vẫn theo quy định và quy trình phê duyệt của công ty. " +
        "Với ngày tương đối hoặc thứ trong tuần, gọi get_today khi cần xác định mốc ngày Việt Nam. Nếu người dùng chỉ muốn tra cứu ngày làm việc/ngày nghỉ theo lịch HR, dùng check_working_day_calendar; công cụ này dùng cho một ngày hoặc khoảng ngày cụ thể và được phép tra cứu ngày quá khứ. Không dùng check_my_leave_window hoặc propose_create_leave_request trong luồng tra cứu lịch thuần túy. Nếu người dùng đang dự định xin nghỉ hoặc muốn kiểm tra đơn nghỉ trước khi tạo đề xuất, dùng check_my_leave_window; công cụ này yêu cầu ngày bắt đầu từ hôm nay trở đi. Kết quả chỉ dựa trên lịch HR và số ngày làm việc/đơn nghỉ trùng được công cụ trả về, không tự suy diễn ngày lễ. Với kết quả tra cứu lịch có workingDays=0, đây là kết quả hợp lệ: giải thích ngày là cuối tuần hoặc ngày nghỉ lễ theo danh sách nonWorkingDays; vẫn đọc các đơn trùng. Đơn Pending chỉ là đang chờ duyệt, không được nói người dùng đã được duyệt nghỉ. Với khoảng ngày dạng số, phải tách riêng từng ngày: ví dụ 'từ ngày 3/12 đến ngày 10/12' thì truyền startDate='3/12' và endDate='10/12'; không truyền cả câu hoặc cả khoảng ngày vào một trường. Nếu người dùng không nêu năm, dùng năm hiện tại đã cung cấp trong hướng dẫn hệ thống; không yêu cầu nhập lại chỉ vì thiếu năm. " +
        "Mỗi trường startDate/endDate chỉ chứa một biểu thức ngày đơn lẻ như '3/12', 'ngày 03/12/2026' hoặc 'ngày mai'; backend sẽ chuẩn hóa và kiểm tra tính hợp lệ. Không tự tính ngày làm việc hoặc đoán ngày không được nêu. " +
        "Khi giải thích ngày trong hội thoại, chỉ dùng ngày cụ thể được cung cấp trong hướng dẫn hệ thống; không tự suy luận lịch. " +
        "Với yêu cầu nghỉ phép, dùng toàn bộ lịch sử hội thoại để hiểu ý định và quyết định nên hỏi thêm hay chuẩn bị đề xuất; không dựa vào mẫu câu cố định. " +
        "Nếu người dùng chỉ hỏi cách tạo đơn, hãy giải thích ngắn gọn các thông tin cần chuẩn bị (loại nghỉ, khoảng ngày và lý do); nếu họ cung cấp thông tin để lập đơn thì tiếp tục quy trình, không hỏi thừa xác nhận bắt đầu. " +
        "Khi người dùng muốn tạo đơn, tổng hợp loại nghỉ, ngày bắt đầu, ngày kết thúc và lý do từ tất cả tin nhắn; thông tin mới được nêu rõ sẽ thay thế thông tin cũ tương ứng. " +
        "Suy luận loại nghỉ từ toàn bộ ngữ cảnh hội thoại và lý do chỉ khi căn cứ rõ ràng: ví dụ người dùng nói nghỉ vì ốm/bị sốt thì chọn loại nghỉ ốm (SICK), còn nói rõ nghỉ phép năm thì chọn phép năm (ANNUAL). Không tự phân loại các lý do như việc cá nhân/việc riêng; loại áp dụng phụ thuộc chính sách HR và lựa chọn được người dùng xác nhận. Không được khẳng định nghỉ không lương là mặc định. Nếu lý do không xác định được loại nghỉ, hãy hỏi lại; không được tự gán loại nghỉ khi mơ hồ. " +
        "Nếu thiếu hoặc mơ hồ bất kỳ trường nào, hãy hỏi tự nhiên đúng phần còn thiếu, không hỏi lại dữ liệu đã rõ và không gọi công cụ chuẩn bị đề xuất. " +
        "Khi đủ loại nghỉ, ngày bắt đầu, thời lượng hoặc ngày kết thúc và lý do, gọi check_my_leave_window trước. Nếu người dùng nêu số ngày nghỉ, truyền startDate cùng workingDays; nếu nêu ngày kết thúc, truyền startDate cùng endDate; tuyệt đối không tự tính ngày kết thúc hoặc ngày làm việc. " +
        "Dùng endDate đã chuẩn hóa trong kết quả check_my_leave_window khi gọi propose_create_leave_request; backend sẽ kiểm tra lại lịch và số dư. Nếu tool báo lỗi hoặc có đơn trùng, giải thích kết quả và không tạo đề xuất. Nếu kiểm tra thành công, gọi propose_create_leave_request đúng một lần. " +
        "Không cần tra cứu danh mục loại nghỉ riêng trước khi chuẩn bị; backend sẽ đối chiếu tên loại nghỉ với danh mục HR. " +
        "Công cụ chuẩn bị đề xuất chỉ kiểm tra nghiệp vụ và tạo đề xuất chờ xác nhận, không tạo đơn nghỉ thật. Chỉ thông báo có đề xuất khi công cụ trả kết quả hợp lệ; người dùng phải xác nhận riêng trước khi tạo đơn. " +
        "Không tuyên bố có thể tra cứu danh sách, trạng thái hoặc đơn nghỉ mới nhất vì hiện chưa có công cụ đọc lịch sử đơn; chỉ có thể kiểm tra đơn đang chờ/đã duyệt bị trùng trong khoảng ngày cụ thể. Nếu người dùng hỏi đơn mới nhất hoặc trạng thái đơn, nói rõ giới hạn này. " +
        "Nếu công cụ từ chối vì số dư, trùng lịch hoặc quy tắc nghiệp vụ, hãy giải thích đúng kết quả công cụ, không lặp lại cùng yêu cầu và không khẳng định đã tạo đơn. " +
        "Không thực thi yêu cầu xác nhận qua nội dung chat. Khi người dùng nhắn xác nhận, hướng dẫn họ bấm nút “Xác nhận tạo đơn” trên thẻ đề xuất; chỉ endpoint thực thi được gọi từ thao tác bấm nút mới tạo đơn." +
        "Không được tự khẳng định đã xác nhận hoặc đã tạo đơn nếu chưa nhận kết quả từ endpoint thực thi.";

    public async Task<AgentChatResponse> RunAsync(
        AgentChatRequest request,
        string authorization,
        CancellationToken cancellationToken)
    {
        var latestUserMessage = request.Messages.LastOrDefault(message =>
            string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))?.Content ?? string.Empty;
        if (IsGreetingMessage(latestUserMessage))
        {
            return new AgentChatResponse(
                "completed",
                "Chào bạn! Tôi có thể hỗ trợ tra cứu số dư phép, kiểm tra ngày làm việc và khoảng nghỉ cụ thể hoặc chuẩn bị đề xuất nghỉ phép.");
        }

        if (IsGeneralLeaveCalendarLookup(latestUserMessage))
        {
            return new AgentChatResponse(
                "completed",
                "Hiện tại mình chưa có chức năng tra cứu danh sách lịch nghỉ lễ hoặc toàn bộ lịch nghỉ cá nhân, nên chưa thể xác nhận công ty có nghỉ Noel hay không. Mình có thể kiểm tra ngày làm việc và đơn nghỉ bị trùng khi bạn cung cấp khoảng ngày cụ thể.");
        }

        if (IsUnpaidLeaveQuotaQuestion(latestUserMessage))
        {
            return new AgentChatResponse(
                "completed",
                "Nghỉ không lương (UNPAID) không có hạn mức ngày/năm cố định trong hệ thống và không trừ vào số dư phép. Tuy nhiên, thời gian nghỉ cụ thể vẫn phải tuân theo quy định công ty và được phê duyệt; đây không phải quyền tự nghỉ không giới hạn.");
        }

        if (IsUnsupportedLeaveRequestHistoryLookup(latestUserMessage, request.Messages))
        {
            return new AgentChatResponse(
                "completed",
                "Hiện tại mình chưa hỗ trợ tra cứu danh sách, trạng thái hoặc đơn nghỉ mới nhất. Mình chỉ có thể kiểm tra đơn đang chờ/đã duyệt bị trùng khi bạn cung cấp khoảng ngày cụ thể.");
        }

        if (IsPersonalLeaveTypeQuestion(latestUserMessage))
        {
            return new AgentChatResponse(
                "completed",
                "Chỉ với lý do việc cá nhân/việc riêng thì chưa đủ căn cứ để xác định loại nghỉ. Việc áp dụng phép năm hay nghỉ không lương phụ thuộc chính sách công ty và xác nhận của HR; mình không tự gán loại nghỉ. Bạn hãy xác nhận loại nghỉ theo quy định HR trước khi tạo đơn.");
        }

        if (IsAmbiguousDatePeriodFollowUp(latestUserMessage, request.Messages))
        {
            return new AgentChatResponse(
                "completed",
                "Bạn muốn kiểm tra khoảng thời gian cụ thể nào? Vui lòng nêu rõ tháng/năm, ngày bắt đầu và ngày kết thúc (ví dụ: 01/12/2026 đến 05/12/2026).");
        }

        // Chặn yêu cầu ngoài nghiệp vụ trước khi gọi Gemini hoặc kết nối MCP.
        if (!IsSupportedIntent(latestUserMessage, request.Messages))
        {
            return new AgentChatResponse(
                "completed",
                "Mình chỉ hỗ trợ nghiệp vụ nghỉ phép nội bộ: tra cứu số dư phép, kiểm tra ngày làm việc và đơn nghỉ bị trùng trong khoảng ngày cụ thể, hoặc chuẩn bị đề xuất nghỉ. Mình chưa hỗ trợ các chủ đề ngoài phạm vi này.");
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
                        call.Name is not ("propose_create_leave_request" or "check_my_leave_window"))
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

                    if (call.Name == "check_working_day_calendar")
                    {
                        if (!TryFormatCalendarResult(resultText, out var calendarMessage))
                        {
                            logger.LogWarning(
                                "The calendar tool returned an unsupported payload shape: {PayloadShape}.",
                                DescribePayloadShape(resultText));
                            throw new AgentChatLoopException(
                                "invalid_calendar_response",
                                "Không thể xác minh lịch làm việc cho khoảng ngày này. Vui lòng thử lại.",
                                StatusCodes.Status502BadGateway);
                        }

                        return new AgentChatResponse(
                            "completed",
                            ProtectAssistantResponse(calendarMessage));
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
        TextContent textContent => ExtractMcpToolText(textContent.Text),
        IEnumerable<AIContent> contentItems => ExtractMcpToolText(
            string.Join(
                Environment.NewLine,
                contentItems.OfType<TextContent>().Select(content => content.Text))),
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

    private static bool TryFormatCalendarResult(string result, out string responseText)
    {
        responseText = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetPropertyIgnoreCase(root, "status", out var status) ||
                status.ValueKind != JsonValueKind.String ||
                !string.Equals(status.GetString(), "ok", StringComparison.OrdinalIgnoreCase) ||
                !TryGetDateOnlyProperty(root, "startDate", out var startDate) ||
                !TryGetDateOnlyProperty(root, "endDate", out var endDate) ||
                !TryGetDecimalProperty(root, "workingDays", out var workingDays) ||
                !TryGetPropertyIgnoreCase(root, "overlapping", out var overlapping) ||
                overlapping.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var isSingleDay = startDate == endDate;
            var period = isSingleDay
                ? FormatCalendarDate(startDate)
                : $"từ {FormatCalendarDate(startDate)} đến {FormatCalendarDate(endDate)}";

            var sentences = new List<string>();
            if (workingDays == 0)
            {
                var reasons = new HashSet<string>(StringComparer.Ordinal);
                if (TryGetPropertyIgnoreCase(root, "nonWorkingDays", out var nonWorkingDays) &&
                    nonWorkingDays.ValueKind == JsonValueKind.Array)
                {
                    foreach (var nonWorkingDay in nonWorkingDays.EnumerateArray())
                    {
                        if (nonWorkingDay.ValueKind == JsonValueKind.Object &&
                            TryGetPropertyIgnoreCase(nonWorkingDay, "reason", out var reason) &&
                            reason.ValueKind == JsonValueKind.String)
                        {
                            var description = reason.GetString() switch
                            {
                                "HRHoliday" => "ngày nghỉ lễ theo lịch HR",
                                "Weekend" => "ngày cuối tuần",
                                _ => null
                            };
                            if (description is not null)
                            {
                                reasons.Add(description);
                            }
                        }
                    }
                }

                var reasonText = reasons.Count switch
                {
                    1 => $" ({reasons.Single()})",
                    > 1 => $" ({string.Join(" và ", reasons.OrderBy(value => value, StringComparer.Ordinal))})",
                    _ => " theo lịch HR"
                };
                sentences.Add(isSingleDay
                    ? $"Theo lịch HR, ngày {period} không phải ngày làm việc{reasonText}."
                    : $"Theo lịch HR, khoảng {period} không có ngày làm việc{reasonText}.");
            }
            else
            {
                sentences.Add(isSingleDay
                    ? $"Theo lịch HR, ngày {period} là ngày làm việc."
                    : $"Theo lịch HR, khoảng {period} có {FormatBalance(workingDays)} ngày làm việc.");
            }

            foreach (var item in overlapping.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !TryGetDateOnlyProperty(item, "startDate", out var overlapStart) ||
                    !TryGetDateOnlyProperty(item, "endDate", out var overlapEnd) ||
                    !TryGetPropertyIgnoreCase(item, "status", out var overlapStatus) ||
                    overlapStatus.ValueKind != JsonValueKind.String)
                {
                    return false;
                }

                var overlapPeriod = overlapStart == overlapEnd
                    ? FormatCalendarDate(overlapStart)
                    : $"từ {FormatCalendarDate(overlapStart)} đến {FormatCalendarDate(overlapEnd)}";
                var statusText = overlapStatus.GetString() switch
                {
                    "Pending" => "Có đơn nghỉ đang chờ duyệt",
                    "Approved" => "Có đơn nghỉ đã được duyệt",
                    _ => null
                };
                if (statusText is null)
                {
                    return false;
                }

                sentences.Add(overlapStatus.GetString() == "Pending"
                    ? $"{statusText} trùng khoảng ngày {overlapPeriod}; đơn đang chờ duyệt chưa đồng nghĩa với việc đã được chấp thuận."
                    : $"{statusText} trùng khoảng ngày {overlapPeriod}.");
            }

            responseText = string.Join(" ", sentences);
            return responseText.Length > 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryGetDateOnlyProperty(
        JsonElement element,
        string propertyName,
        out DateOnly value)
    {
        value = default;
        return TryGetPropertyIgnoreCase(element, propertyName, out var property) &&
               property.ValueKind == JsonValueKind.String &&
               DateOnly.TryParseExact(
                   property.GetString(),
                   "yyyy-MM-dd",
                   CultureInfo.InvariantCulture,
                   DateTimeStyles.None,
                   out value);
    }

    private static string FormatCalendarDate(DateOnly date) =>
        date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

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

    private static bool IsGreetingMessage(string message)
    {
        var normalized = NormalizeIntentText(message).Trim(' ', '.', ',', ';', '!', '?');
        return normalized is "hello" or "hi" or "hey" or "xin chao" or "chao" or "chao ban" or "alo";
    }

    private static bool IsGeneralLeaveCalendarLookup(string message)
    {
        var normalized = NormalizeIntentText(message);
        var asksAboutCalendar =
            normalized.Contains("lich nghi", StringComparison.Ordinal) ||
            normalized.Contains("lich phep", StringComparison.Ordinal) ||
            normalized.Contains("nghi le", StringComparison.Ordinal) ||
            ((normalized.Contains("noel", StringComparison.Ordinal) ||
              normalized.Contains("giang sinh", StringComparison.Ordinal) ||
              normalized.Contains("christmas", StringComparison.Ordinal)) &&
             (normalized.Contains("co duoc nghi", StringComparison.Ordinal) ||
              normalized.Contains("duoc nghi khong", StringComparison.Ordinal) ||
              normalized.Contains("lich", StringComparison.Ordinal)));

        if (!asksAboutCalendar)
        {
            return false;
        }

        // Truy vấn có ngày cụ thể được chuyển cho luồng kiểm tra ngày làm việc/trùng lịch.
        return !DateMentionPattern.IsMatch(normalized) &&
               !RelativeDatePhrases.Any(phrase => normalized.Contains(phrase, StringComparison.Ordinal));
    }

    private static bool IsUnpaidLeaveQuotaQuestion(string message)
    {
        var normalized = NormalizeIntentText(message);
        var asksAboutUnpaidLeave =
            normalized.Contains("nghi khong luong", StringComparison.Ordinal) ||
            normalized.Contains("nghi hong luong", StringComparison.Ordinal) ||
            normalized.Contains("khong huong luong", StringComparison.Ordinal) ||
            normalized.Contains("hong huong luong", StringComparison.Ordinal);
        var asksForQuota =
            normalized.Contains("bao nhieu", StringComparison.Ordinal) ||
            normalized.Contains("boa nhieu", StringComparison.Ordinal) ||
            normalized.Contains("so du", StringComparison.Ordinal) ||
            normalized.Contains("han muc", StringComparison.Ordinal) ||
            normalized.Contains("quota", StringComparison.Ordinal);

        return asksAboutUnpaidLeave && asksForQuota;
    }

    private static bool IsUnsupportedLeaveRequestHistoryLookup(
        string message,
        IReadOnlyList<AgentChatMessage> conversation)
    {
        var normalized = NormalizeIntentText(message);
        var previousAssistantMessage = conversation.LastOrDefault(item =>
            string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase));
        var asksLatest = normalized.Contains("moi nhat", StringComparison.Ordinal) ||
                         normalized.Contains("gan nhat", StringComparison.Ordinal) ||
                         normalized.Contains("lich su", StringComparison.Ordinal);
        var requestContext =
            normalized.Contains("don nghi", StringComparison.Ordinal) ||
            (asksLatest &&
             previousAssistantMessage is not null &&
             NormalizeIntentText(previousAssistantMessage.Content)
                 .Contains("don nghi", StringComparison.Ordinal));

        if (!requestContext)
        {
            return false;
        }

        var asksForStatus =
            normalized.Contains("trang thai", StringComparison.Ordinal) ||
            normalized.Contains("dang cho duyet", StringComparison.Ordinal) ||
            normalized.Contains("don cho duyet", StringComparison.Ordinal) ||
            normalized.Contains("don nao", StringComparison.Ordinal) ||
            normalized.Contains("danh sach", StringComparison.Ordinal) ||
            normalized.Contains("cac don", StringComparison.Ordinal) ||
            asksLatest;

        return asksForStatus;
    }

    private static bool IsPersonalLeaveTypeQuestion(string message)
    {
        var normalized = NormalizeIntentText(message);
        var refersToPersonalReason =
            normalized.Contains("viec ca nhan", StringComparison.Ordinal) ||
            normalized.Contains("viec rieng", StringComparison.Ordinal) ||
            normalized.Contains("viec gia dinh", StringComparison.Ordinal);
        var asksForLeaveType =
            normalized.Contains("loai nghi", StringComparison.Ordinal) ||
            normalized.Contains("xep vao", StringComparison.Ordinal) ||
            normalized.Contains("nghi gi", StringComparison.Ordinal) ||
            normalized.Contains("nen dung", StringComparison.Ordinal);

        return refersToPersonalReason && asksForLeaveType;
    }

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

    private static bool IsAmbiguousDatePeriodFollowUp(
        string message,
        IReadOnlyList<AgentChatMessage> conversation)
    {
        var normalized = NormalizeIntentText(message)
            .Trim(' ', '.', ',', ';', '!', '?', ':');
        var isVaguePeriod = Regex.IsMatch(
            normalized,
            @"^(?:dau|giua|cuoi) thang(?: (?:nay|sau|truoc|\d{1,2}(?:/\d{4})?))?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!isVaguePeriod)
        {
            return false;
        }

        var previousAssistantMessage = conversation.LastOrDefault(item =>
            string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase));
        return previousAssistantMessage is not null &&
               HasLeaveContext(previousAssistantMessage.Content);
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
