using System.Net;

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

    internal static bool IsTransient(Exception exception)
    {
        foreach (var item in EnumerateExceptions(exception))
        {
            if (item is TimeoutException or TaskCanceledException)
            {
                return true;
            }

            if (item is not HttpRequestException httpException)
            {
                continue;
            }

            if (httpException.StatusCode is null)
            {
                // Lỗi kết nối không nhận được HTTP response, ví dụ socket/network failure.
                return true;
            }

            var statusCode = (int)httpException.StatusCode.Value;
            if (statusCode is 408 or 429 or >= 500 and <= 599)
            {
                return true;
            }
        }

        return false;
    }

    internal static string GetFailureCode(Exception exception) =>
        Classify(exception).Code;

    internal static AgentChatLoopException MapProviderFailure(
        Exception exception,
        ILogger logger)
    {
        var failure = Classify(exception);
        var referenceId = Guid.NewGuid().ToString("N")[..12];
        var upstreamStatusCode = FindHttpStatusCode(exception);

        logger.LogError(
            "Agent provider failure referenceId={ReferenceId}, errorCode={ErrorCode}, exceptionType={ExceptionType}, upstreamStatusCode={UpstreamStatusCode}.",
            referenceId,
            failure.Code,
            exception.GetType().Name,
            upstreamStatusCode);

        return new AgentChatLoopException(
            failure.Code,
            failure.Message(referenceId),
            failure.StatusCode,
            referenceId);
    }

    private static FailureClassification Classify(Exception exception)
    {
        var chain = EnumerateExceptions(exception).ToArray();

        if (chain.Any(item => item is TimeoutException or TaskCanceledException))
        {
            return FailureClassification.Timeout;
        }

        var httpException = chain.OfType<HttpRequestException>().FirstOrDefault();
        if (httpException is null)
        {
            return FailureClassification.InternalError;
        }

        if (httpException.StatusCode is null)
        {
            return FailureClassification.UpstreamError;
        }

        var statusCode = (int)httpException.StatusCode.Value;
        return statusCode switch
        {
            408 => FailureClassification.Timeout,
            429 => FailureClassification.RateLimited,
            >= 500 and <= 599 => FailureClassification.UpstreamError,
            _ => FailureClassification.InternalError
        };
    }

    private static int? FindHttpStatusCode(Exception exception) =>
        EnumerateExceptions(exception)
            .OfType<HttpRequestException>()
            .Select(item => item.StatusCode is null ? null : (int?)item.StatusCode.Value)
            .FirstOrDefault(value => value.HasValue);

    private static IEnumerable<Exception> EnumerateExceptions(Exception exception)
    {
        yield return exception;

        if (exception is AggregateException aggregateException)
        {
            foreach (var innerException in aggregateException.Flatten().InnerExceptions)
            {
                foreach (var nestedException in EnumerateExceptions(innerException))
                {
                    yield return nestedException;
                }
            }

            yield break;
        }

        if (exception.InnerException is not null)
        {
            foreach (var nestedException in EnumerateExceptions(exception.InnerException))
            {
                yield return nestedException;
            }
        }
    }

    private sealed record FailureClassification(
        string Code,
        int StatusCode,
        Func<string, string> Message)
    {
        internal static readonly FailureClassification RateLimited = new(
            "rate_limited",
            StatusCodes.Status429TooManyRequests,
            _ => "Dịch vụ đang nhận quá nhiều yêu cầu. Vui lòng thử lại sau.");

        internal static readonly FailureClassification UpstreamError = new(
            "upstream_error",
            StatusCodes.Status502BadGateway,
            _ => "Dịch vụ xử lý yêu cầu đang tạm thời gặp sự cố. Vui lòng thử lại sau.");

        internal static readonly FailureClassification Timeout = new(
            "timeout",
            StatusCodes.Status504GatewayTimeout,
            _ => "Yêu cầu xử lý đã quá thời gian. Vui lòng thử lại.");

        internal static readonly FailureClassification InternalError = new(
            "internal_error",
            StatusCodes.Status500InternalServerError,
            referenceId => $"Đã xảy ra lỗi nội bộ khi xử lý yêu cầu. Mã tham chiếu: {referenceId}.");
    }
}

public sealed class AgentChatLoopException(
    string code,
    string message,
    int statusCode = StatusCodes.Status422UnprocessableEntity,
    string? referenceId = null) : Exception(message)
{
    public string Code { get; } = code;
    public int StatusCode { get; } = statusCode;
    public string? ReferenceId { get; } = referenceId;
}
