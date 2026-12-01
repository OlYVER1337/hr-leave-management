namespace AgentService.Application;

public sealed record AgentChatRequest(IReadOnlyList<AgentChatMessage> Messages);

public sealed record AgentChatMessage(string Role, string Content);

public sealed record AgentChatResponse(
    string Status,
    string Text,
    AgentPendingActionCard? PendingAction = null,
    AgentChatActionOutcome? ActionOutcome = null);

public sealed record AgentPendingActionCard(
    Guid Id,
    string Summary,
    DateTime ExpiresAtUtc,
    string Status);

public sealed record AgentChatActionOutcome(Guid ActionId, string Status);

public sealed record AgentExecuteResponse(Guid ActionId, Guid? LeaveRequestId, string Status);

public static class AgentChatRequestValidator
{
    public static bool TryValidate(AgentChatRequest? request, out string error)
    {
        if (request?.Messages is not { Count: > 0 and <= 20 } messages)
        {
            error = "Gửi từ 1 đến 20 tin nhắn hội thoại.";
            return false;
        }

        if (!string.Equals(messages[^1].Role, "user", StringComparison.OrdinalIgnoreCase))
        {
            error = "Tin nhắn cuối cùng phải do người dùng gửi.";
            return false;
        }

        foreach (var message in messages)
        {
            if (message is null ||
                (!string.Equals(message.Role, "user", StringComparison.OrdinalIgnoreCase) &&
                 !string.Equals(message.Role, "assistant", StringComparison.OrdinalIgnoreCase)) ||
                string.IsNullOrWhiteSpace(message.Content) ||
                message.Content.Length > 2000)
            {
                error = "Mỗi tin nhắn chỉ được có vai trò user/assistant và nội dung từ 1 đến 2000 ký tự.";
                return false;
            }
        }

        error = string.Empty;
        return true;
    }
}
