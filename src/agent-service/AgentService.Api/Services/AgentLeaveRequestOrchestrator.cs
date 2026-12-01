using System.Text.Json;
using System.Text.RegularExpressions;
using AgentService.Application;

namespace AgentService.Api.Services;

public interface IAgentLeaveRequestOrchestrator
{
    Task<AgentChatResponse?> TryHandleAsync(
        AgentChatRequest request,
        CancellationToken cancellationToken);
}

public sealed class AgentLeaveRequestOrchestrator(
    AgentDownstreamClient downstreamClient,
    ILogger<AgentLeaveRequestOrchestrator> logger) : IAgentLeaveRequestOrchestrator
{
    private static readonly Regex CreateIntentPattern = new(
        @"(?:\b(?:tạo|lập|làm)\s+(?:một\s+)?(?:đơn|phiếu)\s+nghỉ\b|\bhướng dẫn\b.{0,50}\b(?:tạo|lập|làm)\b.{0,30}\bnghỉ\b|\b(?:xin|đăng ký)\s+nghỉ\b|\bmuốn\s+nghỉ\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex NonCreationIntentPattern = new(
        @"(?:\bsố dư\b|\bcòn bao nhiêu\b|\bbao nhiêu ngày\b|\blịch sử đơn\b|\bdanh sách đơn\b|\btrạng thái đơn\b)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex CancelIntentPattern = new(
        @"^\s*(?:hủy|huỷ|thôi|bỏ qua|dừng|không tạo|không nghỉ|không muốn tạo|để xem lại|chưa muốn)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex LeaveTypePattern = new(
        @"(?:\bloại\s+nghỉ|\bnghỉ)\s+(?:là\s+)?(?<type>[\p{L}\p{M}\d][\p{L}\p{M}\d -]{0,50}?)(?=\s*(?:[,;.!?]|bắt\s+đầu\b|từ\b|đến\b|tới\b|ngày\b|vì\b|và\b|$))",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex DateExpressionPattern = new(
        @"\b\d{4}-\d{1,2}-\d{1,2}\b|\b\d{1,2}/\d{1,2}(?:/\d{4})?\b|(?:\bngày\s*)?\b(?:hôm\s+nay|mai|mốt|kia|today|tomorrow|day\s+after\s+tomorrow)\b|\b(?:hết|cuối)\s+tuần\s+này\b|\bthứ\s*(?:hai|ba|tư|năm|sáu|bảy|[2-7])(?:\s+tuần\s+(?:này|sau|tới))?\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex StartDateMarkerPattern = new(
        @"(?:(?:ngày\s*)?bắt\s+đầu\s*(?::|là)?\s*|(?:bắt\s+đầu\s*)?(?:từ|from)\s*(?:ngày\s*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex EndDateMarkerPattern = new(
        @"(?:(?:ngày\s*)?kết\s+thúc\s*(?::|là)?\s*|(?:cho\s+đến|đến|tới|through)\s*(?:ngày\s*)?)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ReasonMarkerPattern = new(
        @"(?:lý|lí|ly)\s*do\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex ReasonValuePattern = new(
        @"(?:lý|lí|ly)\s*do(?:\s+nghỉ)?\s*(?:là\s*)?(?<reason>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
    private static readonly Regex FieldPromptPattern = new(
        @"(?:loại nghỉ|loại nào|ngày bắt đầu|ngày kết thúc|ngày nào|lý\s*do|lí\s*do)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public async Task<AgentChatResponse?> TryHandleAsync(
        AgentChatRequest request,
        CancellationToken cancellationToken)
    {
        var latestUserIndex = -1;
        var lastCreateIntentIndex = -1;
        for (var index = 0; index < request.Messages.Count; index++)
        {
            var message = request.Messages[index];
            if (!string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            latestUserIndex = index;
            if (CreateIntentPattern.IsMatch(message.Content))
            {
                lastCreateIntentIndex = index;
            }
        }

        if (latestUserIndex < 0)
        {
            return null;
        }

        var latestUserMessage = request.Messages[latestUserIndex].Content;
        if (CancelIntentPattern.IsMatch(latestUserMessage))
        {
            return null;
        }

        if (NonCreationIntentPattern.IsMatch(latestUserMessage) &&
            !CreateIntentPattern.IsMatch(latestUserMessage))
        {
            return null;
        }

        var assistantPromptIndex = FindLatestFieldPromptIndex(request.Messages, latestUserIndex);
        var startIndex = lastCreateIntentIndex;
        if (startIndex < 0)
        {
            if (assistantPromptIndex < 0 && !HasLeaveRequestDetails([latestUserMessage]))
            {
                return null;
            }

            startIndex = assistantPromptIndex >= 0
                ? FindPriorRequestStartIndex(request.Messages, assistantPromptIndex)
                : latestUserIndex;
        }
        else if (!CreateIntentPattern.IsMatch(latestUserMessage) &&
                 !HasFieldAnswer(latestUserMessage) &&
                 assistantPromptIndex <= startIndex)
        {
            return null;
        }

        if (HasPendingProposal(request.Messages, startIndex, latestUserIndex))
        {
            return null;
        }

        var userMessages = request.Messages
            .Skip(startIndex)
            .Take(latestUserIndex - startIndex + 1)
            .Where(message =>
                string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase))
            .Select(message => message.Content)
            .ToArray();

        var hasAssistantPrompt = assistantPromptIndex >= startIndex;
        var leaveTypeName = ExtractLeaveTypeName(userMessages);
        var (startDate, endDate) = ExtractDates(userMessages);
        var reason = ExtractReason(userMessages, hasAssistantPrompt);
        var missingInformation = new List<string>();
        if (leaveTypeName is null)
        {
            missingInformation.Add("loại nghỉ (ví dụ: nghỉ phép năm)");
        }

        if (startDate is null)
        {
            missingInformation.Add("ngày bắt đầu");
        }

        if (endDate is null)
        {
            missingInformation.Add("ngày kết thúc");
        }

        if (reason is null)
        {
            missingInformation.Add("lý do nghỉ");
        }

        if (missingInformation.Count > 0)
        {
            return new AgentChatResponse(
                "completed",
                $"Để tạo đề xuất nghỉ phép, vui lòng bổ sung: {string.Join(", ", missingInformation)}.");
        }

        var result = await downstreamClient.ProposeCreateLeaveActionAsync(
            leaveTypeName!,
            startDate!,
            endDate!,
            reason!,
            cancellationToken);
        return ParseProposalResult(result);
    }

    private static int FindLatestFieldPromptIndex(
        IReadOnlyList<AgentChatMessage> messages,
        int beforeIndex)
    {
        for (var index = beforeIndex - 1; index >= 0; index--)
        {
            var message = messages[index];
            if (string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase) &&
                FieldPromptPattern.IsMatch(message.Content))
            {
                return index;
            }
        }

        return -1;
    }

    private static int FindPriorRequestStartIndex(
        IReadOnlyList<AgentChatMessage> messages,
        int promptIndex)
    {
        for (var index = promptIndex - 1; index >= 0; index--)
        {
            var message = messages[index];
            if (string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase) &&
                HasFieldAnswer(message.Content))
            {
                return index;
            }
        }

        return promptIndex;
    }

    private static bool HasLeaveRequestDetails(IReadOnlyList<string> messages)
    {
        var leaveType = ExtractLeaveTypeName(messages);
        return leaveType is not null && DateExpressionPattern.IsMatch(string.Join(" ", messages));
    }

    private static bool HasFieldAnswer(string message) =>
        DateExpressionPattern.IsMatch(message) ||
        ExtractLeaveTypeName([message]) is not null ||
        ReasonMarkerPattern.IsMatch(message);

    private static bool HasPendingProposal(
        IReadOnlyList<AgentChatMessage> messages,
        int startIndex,
        int latestUserIndex) =>
        messages
            .Skip(startIndex + 1)
            .Take(latestUserIndex - startIndex - 1)
            .Any(message =>
                string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase) &&
                message.Content.Contains("đề xuất", StringComparison.OrdinalIgnoreCase) &&
                message.Content.Contains("xác nhận", StringComparison.OrdinalIgnoreCase));

    private static string? ExtractLeaveTypeName(IEnumerable<string> messages)
    {
        string? leaveTypeName = null;
        foreach (var message in messages)
        {
            var reasonMarker = ReasonMarkerPattern.Match(message);
            var typeText = reasonMarker.Success
                ? message[..reasonMarker.Index]
                : message;
            var match = LeaveTypePattern.Match(typeText);
            if (!match.Success)
            {
                continue;
            }

            var type = Regex.Replace(match.Groups["type"].Value, @"\s+", " ").Trim();
            if (type.Equals("phép", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("nghỉ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            leaveTypeName = type.StartsWith("nghỉ ", StringComparison.OrdinalIgnoreCase)
                ? type
                : $"Nghỉ {type}";
        }

        return leaveTypeName;
    }

    private static (string? StartDate, string? EndDate) ExtractDates(IEnumerable<string> messages)
    {
        var expressions = new List<DateExpression>();
        foreach (var message in messages)
        {
            foreach (Match match in DateExpressionPattern.Matches(message))
            {
                var prefix = message[..match.Index];
                expressions.Add(new DateExpression(
                    match.Value.Trim(),
                    StartDateMarkerPattern.IsMatch(prefix),
                    EndDateMarkerPattern.IsMatch(prefix)));
            }
        }

        var startDate = expressions.LastOrDefault(expression => expression.IsStartDate)?.Value;
        var endDate = expressions.LastOrDefault(expression => expression.IsEndDate)?.Value;
        if (expressions.Count >= 2)
        {
            startDate ??= expressions[0].Value;
            endDate ??= expressions[^1].Value;
        }

        return (startDate, endDate);
    }

    private static string? ExtractReason(IEnumerable<string> messages, bool hasAssistantPrompt)
    {
        var userMessages = messages.ToArray();
        string? reason = null;
        foreach (var message in userMessages)
        {
            var match = ReasonValuePattern.Match(message);
            if (match.Success)
            {
                reason = TrimReason(match.Groups["reason"].Value);
            }
        }

        if (!string.IsNullOrWhiteSpace(reason) || !hasAssistantPrompt)
        {
            return reason;
        }

        for (var index = userMessages.Length - 1; index >= 0; index--)
        {
            var message = userMessages[index].Trim();
            if (message.Length == 0 ||
                DateExpressionPattern.IsMatch(message) ||
                ExtractLeaveTypeName([message]) is not null ||
                CreateIntentPattern.IsMatch(message) ||
                NonCreationIntentPattern.IsMatch(message))
            {
                continue;
            }

            return TrimReason(message);
        }

        return null;
    }

    private static string? TrimReason(string reason)
    {
        var trimmed = reason.Trim().TrimEnd('.', ',', ';', '!', '?');
        return string.IsNullOrWhiteSpace(trimmed) ? null : trimmed;
    }

    private AgentChatResponse ParseProposalResult(string result)
    {
        try
        {
            using var document = JsonDocument.Parse(result);
            var root = document.RootElement;
            if (!root.TryGetProperty("status", out var status) ||
                status.ValueKind != JsonValueKind.String)
            {
                throw InvalidProposalResult();
            }

            if (status.GetString() == "error")
            {
                return new AgentChatResponse(
                    "completed",
                    FormatBusinessError(root));
            }

            if (status.GetString() != "awaiting_confirmation" ||
                !root.TryGetProperty("id", out var idElement) ||
                !idElement.TryGetGuid(out var id) ||
                !root.TryGetProperty("summary", out var summary) ||
                summary.ValueKind != JsonValueKind.String ||
                !root.TryGetProperty("expiresAtUtc", out var expiresAt) ||
                !expiresAt.TryGetDateTime(out var expiry) ||
                !root.TryGetProperty("actionStatus", out var actionStatus) ||
                actionStatus.ValueKind != JsonValueKind.String)
            {
                throw InvalidProposalResult();
            }

            return new AgentChatResponse(
                "awaiting_confirmation",
                "Đề xuất đã sẵn sàng. Vui lòng kiểm tra thẻ và xác nhận trước khi tạo đơn.",
                new AgentPendingActionCard(
                    id,
                    summary.GetString() ?? string.Empty,
                    expiry,
                    actionStatus.GetString() ?? "Pending"));
        }
        catch (JsonException exception)
        {
            logger.LogError(exception, "The leave request orchestrator received invalid JSON.");
            throw InvalidProposalResult();
        }
    }

    private static string FormatBusinessError(JsonElement root)
    {
        if (root.TryGetProperty("code", out var code) &&
            code.ValueKind == JsonValueKind.String)
        {
            var choicesProperty = code.GetString() switch
            {
                "ambiguous_leave_type" => "matches",
                "leave_type_not_found" => "availableTypes",
                _ => null
            };
            if (choicesProperty is not null &&
                root.TryGetProperty(choicesProperty, out var choices) &&
                choices.ValueKind == JsonValueKind.Array)
            {
                var names = choices.EnumerateArray()
                    .Where(item => item.ValueKind == JsonValueKind.String)
                    .Select(item => item.GetString())
                    .Where(name => !string.IsNullOrWhiteSpace(name))
                    .ToArray();
                if (names.Length > 0)
                {
                    return $"Loại nghỉ chưa được xác định. Các lựa chọn hiện có: {string.Join(", ", names)}. Vui lòng chọn một loại.";
                }
            }
        }

        return root.TryGetProperty("message", out var message) &&
               message.ValueKind == JsonValueKind.String &&
               !string.IsNullOrWhiteSpace(message.GetString())
            ? message.GetString()!
            : "Không thể tạo đề xuất nghỉ phép. Vui lòng thử lại.";
    }

    private AgentChatLoopException InvalidProposalResult()
    {
        logger.LogError("The leave request orchestrator received an invalid proposal response.");
        return new AgentChatLoopException(
            "invalid_pending_action",
            "Không thể xác minh đề xuất nghỉ phép. Chưa tạo đơn.",
            StatusCodes.Status502BadGateway);
    }

    private sealed record DateExpression(string Value, bool IsStartDate, bool IsEndDate);
}
