using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using AgentService.Application;
using Microsoft.AspNetCore.Mvc;

namespace AgentService.Api.Services;

public sealed class AgentExecutionService(
    IHttpClientFactory httpClientFactory,
    ILogger<AgentExecutionService> logger)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<AgentChatActionExecution> ConfirmPendingAndExecuteAsync(
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            "/api/v1/agent-actions/confirm-pending",
            authorization);
        var (confirmation, statusCode, error) =
            await SendHrJsonAsync<PendingAgentActionConfirmation>(request, cancellationToken);
        if (confirmation is null)
        {
            var message = statusCode switch
            {
                HttpStatusCode.NotFound =>
                    "Không có đề xuất đơn nghỉ nào đang chờ xác nhận trong phiên này. Chưa tạo đơn.",
                HttpStatusCode.Conflict =>
                    "Có nhiều đề xuất đang chờ xác nhận. Hãy xác nhận từng đề xuất bằng nút trên thẻ; chưa tạo đơn nào.",
                HttpStatusCode.Gone =>
                    "Đề xuất đã hết hạn. Hãy tạo đề xuất mới nếu bạn vẫn muốn nghỉ.",
                _ => error ?? "Không thể xác nhận đề xuất. Chưa tạo đơn."
            };
            return new AgentChatActionExecution(message, null);
        }

        var execution = await ExecuteAsync(
            confirmation.Id,
            authorization,
            cancellationToken);
        if (execution.Response is { Status: "succeeded" })
        {
            return new AgentChatActionExecution(
                "Đơn nghỉ của bạn đã được tạo thành công.",
                new AgentChatActionOutcome(confirmation.Id, "succeeded"));
        }

        var outcomeStatus = execution.ErrorCode is "leave_result_unknown" or "action_result_unavailable"
            ? "unknown"
            : "failed";
        return new AgentChatActionExecution(
            execution.Message ?? "Không thể hoàn tất đề xuất. Chưa xác nhận được kết quả tạo đơn.",
            new AgentChatActionOutcome(confirmation.Id, outcomeStatus));
    }

    public async Task<AgentExecutionResult> ExecuteAsync(
        Guid actionId,
        string authorization,
        CancellationToken cancellationToken)
    {
        using var confirmedRequest = CreateRequest(
            HttpMethod.Get,
            $"/api/v1/agent-actions/{actionId}/confirmed",
            authorization);
        var (action, confirmedStatus, confirmedError) =
            await SendHrJsonAsync<ConfirmedAgentAction>(confirmedRequest, cancellationToken);
        var isReplay = false;

        if (action is null && confirmedStatus == HttpStatusCode.Conflict)
        {
            using var replayRequest = CreateRequest(
                HttpMethod.Get,
                $"/api/v1/agent-actions/{actionId}/idempotency",
                authorization);
            (action, _, confirmedError) = await SendHrJsonAsync<ConfirmedAgentAction>(
                replayRequest,
                cancellationToken);
            isReplay = action is not null;
        }

        if (action is null)
        {
            return AgentExecutionResult.Failure(
                (int)(confirmedStatus ?? HttpStatusCode.ServiceUnavailable),
                "action_not_executable",
                confirmedError ?? "Đề xuất chưa được xác nhận hoặc không còn khả dụng.");
        }

        if (!string.Equals(action.ActionType, "LEAVE_CREATE", StringComparison.Ordinal))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status409Conflict,
                "unsupported_action",
                "Loại đề xuất này chưa được hỗ trợ thực thi.");
        }

        ConfirmedLeavePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ConfirmedLeavePayload>(action.Payload, JsonOptions);
        }
        catch (JsonException exception)
        {
            logger.LogError(exception, "Confirmed agent action {ActionId} has invalid payload.", actionId);
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "invalid_action_payload",
                "Không thể xác minh nội dung đề xuất.");
        }

        if (payload is null ||
            payload.LeaveTypeId <= 0 ||
            payload.EndDate < payload.StartDate ||
            string.IsNullOrWhiteSpace(payload.Reason))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "invalid_action_payload",
                "Nội dung đề xuất không hợp lệ.");
        }

        var sendResult = await SendLeaveRequestAsync(
            actionId,
            authorization,
            payload,
            cancellationToken);
        if (sendResult.Response is null)
        {
            return AgentExecutionResult.Failure(
                sendResult.FailureStatusCode,
                "leave_result_unknown",
                "Chưa xác định được Leave Service đã tạo đơn hay chưa. Đề xuất vẫn được giữ để đối soát an toàn bằng cùng idempotency key.");
        }

        using (var leaveResponse = sendResult.Response)
        {
            var resultCode = (int)leaveResponse.StatusCode;
            var succeeded = leaveResponse.StatusCode == HttpStatusCode.Created;
            if (!succeeded && !IsDefinitiveLeaveRejection(leaveResponse.StatusCode))
            {
                return AgentExecutionResult.Failure(
                    StatusForUnknownOutcome(leaveResponse.StatusCode),
                    "leave_result_unknown",
                    "Leave Service chưa trả kết quả cuối cùng. Đề xuất vẫn được giữ để đối soát an toàn bằng cùng idempotency key.");
            }

            var leaveRequestId = succeeded
                ? await ReadLeaveRequestIdAsync(leaveResponse, cancellationToken)
                : null;

            if (!isReplay)
            {
                var recorded = await RecordResultAsync(
                    actionId,
                    authorization,
                    succeeded,
                    resultCode,
                    cancellationToken);
                if (!recorded)
                {
                    return AgentExecutionResult.Failure(
                        StatusCodes.Status503ServiceUnavailable,
                        "action_result_unavailable",
                        "Đơn có thể đã được xử lý nhưng chưa ghi nhận được kết quả. Có thể thử lại an toàn.");
                }
            }

            if (!succeeded)
            {
                return AgentExecutionResult.Failure(
                    resultCode >= StatusCodes.Status400BadRequest
                        ? resultCode
                        : StatusCodes.Status502BadGateway,
                    "leave_request_rejected",
                    MessageForStatus(leaveResponse.StatusCode));
            }

            return AgentExecutionResult.Success(
                new AgentExecuteResponse(actionId, leaveRequestId, "succeeded"));
        }
    }

    private async Task<LeaveRequestSendResult> SendLeaveRequestAsync(
        Guid actionId,
        string authorization,
        ConfirmedLeavePayload payload,
        CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient(AgentHttpClients.Leave);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var request = CreateRequest(
                HttpMethod.Post,
                "/api/v1/leave-requests",
                authorization,
                new CreateLeaveRequest(
                    payload.LeaveTypeId,
                    payload.StartDate,
                    payload.EndDate,
                    payload.Reason));
            request.Headers.Add("Idempotency-Key", actionId.ToString());

            try
            {
                var response = await client.SendAsync(request, cancellationToken);
                if (attempt == 1 && IsRetryableLeaveResponse(response.StatusCode))
                {
                    logger.LogWarning(
                        "Leave Service returned {StatusCode} for action {ActionId}; retrying with the same idempotency key.",
                        (int)response.StatusCode,
                        actionId);
                    response.Dispose();
                    continue;
                }

                return new LeaveRequestSendResult(response, StatusForUnknownOutcome(response.StatusCode));
            }
            catch (HttpRequestException exception)
            {
                logger.LogWarning(
                    exception,
                    "Leave Service request failed for action {ActionId} on attempt {Attempt}.",
                    actionId,
                    attempt);
                if (attempt == 2)
                    return new LeaveRequestSendResult(null, StatusCodes.Status503ServiceUnavailable);
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(
                    exception,
                    "Leave Service request timed out for action {ActionId} on attempt {Attempt}.",
                    actionId,
                    attempt);
                if (attempt == 2)
                    return new LeaveRequestSendResult(null, StatusCodes.Status504GatewayTimeout);
            }
        }

        throw new InvalidOperationException("Leave request retry loop completed without a result.");
    }

    private static bool IsRetryableLeaveResponse(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout || (int)statusCode >= 500;

    private static bool IsDefinitiveLeaveRejection(HttpStatusCode statusCode) =>
        (int)statusCode is >= 400 and < 500 &&
        statusCode != HttpStatusCode.RequestTimeout &&
        (int)statusCode != 429;

    private static int StatusForUnknownOutcome(HttpStatusCode statusCode) =>
        statusCode == HttpStatusCode.RequestTimeout
            ? StatusCodes.Status504GatewayTimeout
            : StatusCodes.Status502BadGateway;

    private async Task<bool> RecordResultAsync(
        Guid actionId,
        string authorization,
        bool succeeded,
        int resultCode,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            $"/api/v1/agent-actions/{actionId}/result",
            authorization,
            new AgentActionResultRequest(succeeded, resultCode));
        try
        {
            using var response = await httpClientFactory
                .CreateClient(AgentHttpClients.Hr)
                .SendAsync(request, cancellationToken);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "HR could not record the result for action {ActionId}.", actionId);
            return false;
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "HR result update timed out for action {ActionId}.", actionId);
            return false;
        }
    }

    private async Task<(T? Value, HttpStatusCode? Status, string? Error)> SendHrJsonAsync<T>(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
        where T : class
    {
        try
        {
            using var response = await httpClientFactory
                .CreateClient(AgentHttpClients.Hr)
                .SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return (null, response.StatusCode, MessageForStatus(response.StatusCode));
            }

            var value = await response.Content.ReadFromJsonAsync<T>(JsonOptions, cancellationToken);
            return (value, response.StatusCode, value is null ? "HR trả về dữ liệu không hợp lệ." : null);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "HR is unavailable while processing action.");
            return (null, HttpStatusCode.ServiceUnavailable, "HR hiện không khả dụng.");
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "HR timed out while processing action.");
            return (null, HttpStatusCode.GatewayTimeout, "HR phản hồi quá thời gian.");
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "HR returned invalid action data.");
            return (null, HttpStatusCode.BadGateway, "HR trả về dữ liệu không hợp lệ.");
        }
    }

    private static async Task<Guid?> ReadLeaveRequestIdAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            using var document = await JsonDocument.ParseAsync(
                await response.Content.ReadAsStreamAsync(cancellationToken),
                cancellationToken: cancellationToken);
            return document.RootElement.TryGetProperty("id", out var idElement) &&
                   idElement.TryGetGuid(out var id)
                ? id
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string authorization,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path)
        {
            Headers = { Authorization = AuthenticationHeaderValue.Parse(authorization) }
        };
        if (body is not null)
        {
            request.Content = JsonContent.Create(body, options: JsonOptions);
        }

        return request;
    }

    private static string MessageForStatus(HttpStatusCode statusCode) =>
        statusCode switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                "Phiên agent không còn quyền thực hiện yêu cầu.",
            HttpStatusCode.Conflict => "Đơn bị trùng lịch hoặc đề xuất đã được sử dụng.",
            HttpStatusCode.UnprocessableEntity or HttpStatusCode.BadRequest =>
                "Đề xuất không đáp ứng quy tắc nghiệp vụ của Leave Service.",
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout =>
                "Leave Service hiện không khả dụng.",
            _ => "Leave Service từ chối yêu cầu."
        };

    private sealed record ConfirmedAgentAction(Guid Id, string ActionType, string Payload);

    private sealed record PendingAgentActionConfirmation(Guid Id);

    private sealed record ConfirmedLeavePayload(
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        string Reason);

    private sealed record CreateLeaveRequest(
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        string Reason);

    private sealed record AgentActionResultRequest(bool Succeeded, int ResultCode);

    private sealed record LeaveRequestSendResult(
        HttpResponseMessage? Response,
        int FailureStatusCode);
}

public sealed record AgentChatActionExecution(
    string Message,
    AgentChatActionOutcome? ActionOutcome);

public sealed record AgentExecutionResult(
    int StatusCode,
    string? ErrorCode,
    string? Message,
    AgentExecuteResponse? Response)
{
    public static AgentExecutionResult Success(AgentExecuteResponse response) =>
        new(StatusCodes.Status200OK, null, null, response);

    public static AgentExecutionResult Failure(int statusCode, string errorCode, string message) =>
        new(statusCode, errorCode, message, null);
}
