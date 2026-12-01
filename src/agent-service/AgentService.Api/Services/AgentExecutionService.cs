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

        HttpResponseMessage leaveResponse;
        using (var leaveRequest = CreateRequest(
                   HttpMethod.Post,
                   "/api/v1/leave-requests",
                   authorization,
                   new CreateLeaveRequest(
                       payload.LeaveTypeId,
                       payload.StartDate,
                       payload.EndDate,
                       payload.Reason)))
        {
            leaveRequest.Headers.Add("Idempotency-Key", action.Id.ToString());
            try
            {
                leaveResponse = await httpClientFactory
                    .CreateClient(AgentHttpClients.Leave)
                    .SendAsync(leaveRequest, cancellationToken);
            }
            catch (HttpRequestException exception)
            {
                logger.LogWarning(exception, "Leave Service execution failed for action {ActionId}.", actionId);
                return await RecordFailureAsync(
                    actionId,
                    authorization,
                    (int)HttpStatusCode.ServiceUnavailable,
                    cancellationToken);
            }
            catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                logger.LogWarning(exception, "Leave Service execution timed out for action {ActionId}.", actionId);
                return await RecordFailureAsync(
                    actionId,
                    authorization,
                    (int)HttpStatusCode.GatewayTimeout,
                    cancellationToken);
            }
        }

        using (leaveResponse)
        {
            var resultCode = (int)leaveResponse.StatusCode;
            var succeeded = leaveResponse.StatusCode == HttpStatusCode.Created;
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

    private async Task<AgentExecutionResult> RecordFailureAsync(
        Guid actionId,
        string authorization,
        int resultCode,
        CancellationToken cancellationToken)
    {
        var recorded = await RecordResultAsync(
            actionId,
            authorization,
            succeeded: false,
            resultCode,
            cancellationToken);
        return recorded
            ? AgentExecutionResult.Failure(
                resultCode,
                "leave_service_unavailable",
                "Leave Service không phản hồi. Kết quả được ghi nhận là thất bại; không tạo đơn thành công.")
            : AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "Leave Service không phản hồi và HR chưa thể ghi nhận kết quả.");
    }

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
}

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
