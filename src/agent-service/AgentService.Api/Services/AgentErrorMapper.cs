using System.Net;

namespace AgentService.Api.Services;

internal static class AgentErrorMapper
{
    public static AgentChatLoopException MapMcpUnavailable() =>
        new("mcp_unavailable", "Các công cụ nghiệp vụ hiện không khả dụng.", StatusCodes.Status503ServiceUnavailable);

    public static AgentChatLoopException MapMcpTimeout() =>
        new("mcp_timeout", "Kết nối tới công cụ nghiệp vụ phản hồi quá thời gian.", StatusCodes.Status504GatewayTimeout);

    internal static string MapDownstreamErrorCode(HttpStatusCode statusCode, string? problemCode = null)
    {
        if (statusCode == HttpStatusCode.Unauthorized)
            return "unauthorized";
        if (statusCode == HttpStatusCode.Forbidden)
            return "forbidden";

        var code = problemCode?.Trim().ToLowerInvariant();
        if (statusCode == HttpStatusCode.UnprocessableEntity &&
            (code is "business_rule" or "no_policy_for_year"))
            return code;
        if (statusCode == HttpStatusCode.Conflict && code == "leave_request_overlap")
            return code;

        return (int)statusCode switch
        {
            401 => "unauthorized",
            403 => "forbidden",
            404 => "not_found",
            408 => "downstream_timeout",
            409 => "conflict",
            422 => "invalid_leave_request",
            429 => "downstream_rate_limited",
            >= 500 and <= 599 => "downstream_upstream_error",
            _ => "downstream_error"
        };
    }

    internal static string GetToolErrorMessage(string? code) => code switch
    {
        "unauthorized" => "Phiên đăng nhập không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.",
        "forbidden" => "Hệ thống từ chối thao tác này vì tài khoản của bạn không có quyền thực hiện. Vui lòng liên hệ HR nếu cần.",
        "employee_summary_scope_required" => "Thống kê nhân sự yêu cầu quyền employees.read phạm vi Team hoặc All. Manager có thể xem phạm vi nhóm; HR/Auditor có thể xem toàn hệ thống. Hãy liên hệ HR để kiểm tra quyền tài khoản nếu bạn cần chức năng này.",
        "business_rule" => "Số ngày bạn xin vượt số dư còn lại.",
        "no_policy_for_year" => "Chưa có chính sách nghỉ cho năm này.",
        "invalid_leave_request" => "Yêu cầu nghỉ chưa hợp lệ. Vui lòng kiểm tra loại nghỉ, ngày nghỉ và lý do.",
        "invalid_request" or "invalid_start_date" or "invalid_end_date" => "Thông tin ngày nghỉ hoặc lý do chưa hợp lệ. Vui lòng kiểm tra lại.",
        "missing_reason" => "Bạn vui lòng cho biết lý do nghỉ cụ thể. Chưa tạo đề xuất nghỉ.",
        "invalid_date_range" => "Khoảng ngày nghỉ chưa hợp lệ. Vui lòng kiểm tra ngày bắt đầu và ngày kết thúc.",
        "invalid_working_day_count" => "Số ngày làm việc cần nghỉ chưa hợp lệ.",
        "no_working_days_in_range" => "Khoảng ngày đã chọn chỉ gồm cuối tuần hoặc ngày nghỉ theo lịch HR, không có ngày làm việc để tạo đơn. Vui lòng chọn lại khoảng ngày.",
        "leave_type_not_found" => "Không tìm thấy loại nghỉ phù hợp. Vui lòng chọn một loại nghỉ trong danh mục.",
        "ambiguous_leave_type" => "Có nhiều loại nghỉ phù hợp. Vui lòng chọn chính xác một loại nghỉ.",
        "not_found" => "Không tìm thấy dữ liệu được yêu cầu.",
        "leave_request_overlap" => "Khoảng ngày bạn chọn trùng với một đơn nghỉ đang chờ duyệt hoặc đã được duyệt. Vui lòng kiểm tra lịch nghỉ và chọn khoảng ngày khác.",
        "conflict" => "Dữ liệu đã thay đổi hoặc yêu cầu xung đột với một thao tác khác. Vui lòng thử kiểm tra lại.",
        "duplicate_proposal_attempt" => "Thông tin nghỉ này đã được kiểm tra. Vui lòng thay đổi thông tin trước khi gửi lại.",
        "tool_not_found" => "Công cụ xử lý yêu cầu hiện không khả dụng.",
        "invalid_tool_arguments" => "Thông tin gửi đến công cụ chưa hợp lệ. Vui lòng kiểm tra lại.",
        "downstream_timeout" or "timeout" or "mcp_timeout" => "Dịch vụ xử lý yêu cầu phản hồi quá thời gian. Vui lòng thử lại.",
        "downstream_rate_limited" or "rate_limited" => "Dịch vụ đang nhận quá nhiều yêu cầu. Vui lòng thử lại sau.",
        "downstream_upstream_error" or "upstream_error" or "downstream_unavailable" or "mcp_unavailable" =>
            "Dịch vụ xử lý yêu cầu đang tạm thời gặp sự cố. Vui lòng thử lại sau.",
        "invalid_response" => "Dịch vụ trả về dữ liệu không hợp lệ. Vui lòng thử lại.",
        "no_pending_leave_requests" => "Hiện không có đơn nghỉ nào đang chờ bạn duyệt trong phạm vi quyền.",
        "leave_request_not_pending" => "Đơn nghỉ này không còn ở trạng thái chờ duyệt nên không thể hủy.",
        "invalid_leave_request_id" => "Chưa xác định được đơn nghỉ cần hủy. Vui lòng chọn lại đơn cần hủy.",
        "invalid_note" => "Ghi chú hủy đơn không được vượt quá 1000 ký tự.",
        _ => "Không thể xử lý yêu cầu nghỉ phép lúc này. Vui lòng thử lại hoặc liên hệ HR để được hỗ trợ."
    };

    internal static bool TryGetTransientFailureCode(Exception exception, out string failureCode)
    {
        failureCode = Classify(GetExceptionChain(exception)).Code;
        return failureCode is "timeout" or "rate_limited" or "upstream_error";
    }

    internal static bool TryCreateTransientToolException(string toolErrorCode, out Exception exception)
    {
        exception = toolErrorCode switch
        {
            "downstream_rate_limited" => new HttpRequestException("Downstream tool was rate limited.", null, (HttpStatusCode)429),
            "downstream_upstream_error" => new HttpRequestException("Downstream service returned a server error.", null, HttpStatusCode.ServiceUnavailable),
            "downstream_unavailable" => new HttpRequestException("Downstream service is unavailable."),
            "downstream_timeout" => new TimeoutException("Downstream service timed out."),
            _ => null!
        };
        return exception is not null;
    }

    internal static AgentChatLoopException MapProviderFailure(Exception exception, ILogger logger)
    {
        var chain = GetExceptionChain(exception);
        var failure = Classify(chain);
        var referenceId = Guid.NewGuid().ToString("N")[..12];
        var upstreamStatusCode = FindHttpStatusCode(chain);
        logger.LogError(
            "Agent provider failure referenceId={ReferenceId}, errorCode={ErrorCode}, exceptionType={ExceptionType}, upstreamStatusCode={UpstreamStatusCode}.",
            referenceId, failure.Code, exception.GetType().Name, upstreamStatusCode);
        return new AgentChatLoopException(failure.Code, failure.Message(referenceId), failure.StatusCode, referenceId);
    }

    private static FailureClassification Classify(IReadOnlyCollection<Exception> chain)
    {
        if (chain.Any(item => item is TimeoutException or OperationCanceledException))
            return FailureClassification.Timeout;

        var statusCode = FindHttpStatusCode(chain);
        if (statusCode.HasValue)
        {
            return statusCode.Value switch
            {
                401 => FailureClassification.Unauthorized,
                403 => FailureClassification.Forbidden,
                408 => FailureClassification.Timeout,
                429 => FailureClassification.RateLimited,
                >= 500 and <= 599 => FailureClassification.UpstreamError,
                _ => FailureClassification.InternalError
            };
        }

        return chain.Any(item => item is HttpRequestException)
            ? FailureClassification.UpstreamError
            : FailureClassification.InternalError;
    }

    private static int? FindHttpStatusCode(IEnumerable<Exception> exceptions) =>
        exceptions.Select(item => item switch
        {
            Google.GenAI.ClientError error => (int?)error.StatusCode,
            Google.GenAI.ServerError error => (int?)error.StatusCode,
            HttpRequestException error when error.StatusCode.HasValue => (int?)error.StatusCode.Value,
            _ => null
        }).FirstOrDefault(value => value.HasValue);

    private static Exception[] GetExceptionChain(Exception exception) =>
        EnumerateExceptions(exception).ToArray();

    private static IEnumerable<Exception> EnumerateExceptions(Exception exception)
    {
        yield return exception;
        if (exception is AggregateException aggregate)
        {
            foreach (var inner in aggregate.Flatten().InnerExceptions)
                foreach (var nested in EnumerateExceptions(inner))
                    yield return nested;
            yield break;
        }
        if (exception.InnerException is not null)
            foreach (var nested in EnumerateExceptions(exception.InnerException))
                yield return nested;
    }

    private sealed record FailureClassification(string Code, int StatusCode, Func<string, string> Message)
    {
        internal static readonly FailureClassification Unauthorized = new(
            "unauthorized", StatusCodes.Status401Unauthorized,
            _ => "Phiên đăng nhập không hợp lệ hoặc đã hết hạn. Vui lòng đăng nhập lại.");
        internal static readonly FailureClassification Forbidden = new(
            "forbidden", StatusCodes.Status403Forbidden,
            _ => "Hệ thống từ chối thao tác này vì tài khoản của bạn không có quyền thực hiện. Vui lòng liên hệ HR nếu cần.");
        internal static readonly FailureClassification RateLimited = new(
            "rate_limited", StatusCodes.Status429TooManyRequests,
            _ => "Dịch vụ đang nhận quá nhiều yêu cầu. Vui lòng thử lại sau.");
        internal static readonly FailureClassification UpstreamError = new(
            "upstream_error", StatusCodes.Status502BadGateway,
            _ => "Dịch vụ xử lý yêu cầu đang tạm thời gặp sự cố. Vui lòng thử lại sau.");
        internal static readonly FailureClassification Timeout = new(
            "timeout", StatusCodes.Status504GatewayTimeout,
            _ => "Yêu cầu xử lý đã quá thời gian. Vui lòng thử lại.");
        internal static readonly FailureClassification InternalError = new(
            "internal_error", StatusCodes.Status500InternalServerError,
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
