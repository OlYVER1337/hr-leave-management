namespace AgentService.Api.Services;

internal static class AgentErrorMapper
{
    public static AgentChatLoopException MapMcpUnavailable() =>
        new(
            "mcp_unavailable",
            "Các công cụ nghiệp vụ hiện không khả dụng.",
            StatusCodes.Status503ServiceUnavailable);

    public static AgentChatLoopException MapMcpTimeout() =>
        new(
            "mcp_timeout",
            "Kết nối tới công cụ nghiệp vụ phản hồi quá thời gian.",
            StatusCodes.Status504GatewayTimeout);
}

public sealed class AgentChatLoopException(
    string code,
    string message,
    int statusCode = StatusCodes.Status422UnprocessableEntity) : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
}
