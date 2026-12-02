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
        // HR chiếm quyền thực thi bằng một cập nhật có điều kiện nguyên tử.
        // Chỉ một request có thể sở hữu claim tại một thời điểm.
        using var claimRequest = CreateRequest(
            HttpMethod.Post,
            $"/api/v1/agent-actions/{actionId}/execution/claim",
            authorization);
        var (claim, claimStatus, claimError) =
            await SendHrJsonAsync<AgentActionExecutionClaim>(claimRequest, cancellationToken);

        if (claim is null)
        {
            // Lỗi tạm thời khi claim có thể xảy ra sau khi HR đã chuyển action sang Executing
            // nhưng phản hồi bị mất; coi là unknown để retry cùng action sau lease.
            return AgentExecutionResult.Failure(
                (int)(claimStatus ?? HttpStatusCode.ServiceUnavailable),
                claimStatus == HttpStatusCode.Conflict ||
                claimStatus == HttpStatusCode.RequestTimeout ||
                claimStatus == HttpStatusCode.GatewayTimeout ||
                claimStatus == HttpStatusCode.ServiceUnavailable ||
                claimStatus == HttpStatusCode.BadGateway ||
                claimStatus == (HttpStatusCode)429
                    ? "leave_result_unknown"
                    : "action_not_executable",
                claimStatus == HttpStatusCode.Conflict ||
                claimStatus == HttpStatusCode.RequestTimeout ||
                claimStatus == HttpStatusCode.GatewayTimeout ||
                claimStatus == HttpStatusCode.ServiceUnavailable ||
                claimStatus == HttpStatusCode.BadGateway ||
                claimStatus == (HttpStatusCode)429
                    ? "Chưa xác định được trạng thái nhận xử lý. Có thể thử đối soát lại bằng chính đề xuất này."
                    : claimError ?? "Đề xuất chưa được xác nhận hoặc không còn khả dụng.");
        }

        if (string.Equals(claim.Status, "succeeded", StringComparison.OrdinalIgnoreCase))
        {
            return AgentExecutionResult.Success(
                new AgentExecuteResponse(actionId, claim.LeaveRequestId, "succeeded"));
        }

        if (string.Equals(claim.Status, "in_progress", StringComparison.OrdinalIgnoreCase))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status409Conflict,
                "leave_result_unknown",
                "Đề xuất đang được xử lý. Hãy kiểm tra lại sau; không tạo đề xuất mới.");
        }

        if (!string.Equals(claim.Status, "claimed", StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(claim.ActionType, "LEAVE_CREATE", StringComparison.Ordinal))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status409Conflict,
                "action_not_executable",
                "Đề xuất không ở trạng thái có thể thực thi.");
        }

        ConfirmedLeavePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ConfirmedLeavePayload>(claim.Payload, JsonOptions);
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
            await RecordResultAsync(
                actionId,
                authorization,
                succeeded: false,
                outcomeUnknown: true,
                resultCode: sendResult.FailureStatusCode,
                leaveRequestId: null,
                cancellationToken);
            return AgentExecutionResult.Failure(
                sendResult.FailureStatusCode,
                "leave_result_unknown",
                "Chưa xác định được Leave Service đã tạo đơn hay chưa. Đề xuất đã được giữ ở trạng thái chờ đối soát; có thể thử lại an toàn bằng cùng khóa idempotency.");
        }

        using (var leaveResponse = sendResult.Response)
        {
            var resultCode = (int)leaveResponse.StatusCode;
            var succeeded = leaveResponse.StatusCode == HttpStatusCode.Created;
            if (!succeeded && !IsDefinitiveLeaveRejection(leaveResponse.StatusCode))
            {
                await RecordResultAsync(
                    actionId,
                    authorization,
                    succeeded: false,
                    outcomeUnknown: true,
                    resultCode,
                    leaveRequestId: null,
                    cancellationToken);
                return AgentExecutionResult.Failure(
                    StatusForUnknownOutcome(leaveResponse.StatusCode),
                    "leave_result_unknown",
                    "Leave Service chưa trả kết quả cuối cùng. Đề xuất đã được giữ ở trạng thái chờ đối soát; có thể thử lại an toàn bằng cùng khóa idempotency.");
            }

            var leaveRequestId = succeeded
                ? await ReadLeaveRequestIdAsync(leaveResponse, cancellationToken)
                : null;

            var recorded = await RecordResultAsync(
                actionId,
                authorization,
                succeeded,
                outcomeUnknown: false,
                resultCode,
                leaveRequestId,
                cancellationToken);
            if (!recorded)
            {
                return AgentExecutionResult.Failure(
                    StatusCodes.Status503ServiceUnavailable,
                    "action_result_unavailable",
                    "Leave Service đã trả kết quả nhưng HR chưa ghi nhận được. Hãy thử đối soát lại; hệ thống sẽ dùng cùng khóa idempotency để tránh tạo đơn trùng.");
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
        bool outcomeUnknown,
        int resultCode,
        Guid? leaveRequestId,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            $"/api/v1/agent-actions/{actionId}/result",
            authorization,
            new AgentActionResultRequest(succeeded, resultCode, outcomeUnknown, leaveRequestId));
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

    private sealed record AgentActionExecutionClaim(
        Guid Id,
        string ActionType,
        string Payload,
        string Status,
        Guid? LeaveRequestId);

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

    private sealed record AgentActionResultRequest(bool Succeeded, int ResultCode, bool OutcomeUnknown, Guid? LeaveRequestId);

    private sealed record LeaveRequestSendResult(
        HttpResponseMessage? Response,
        int FailureStatusCode);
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
