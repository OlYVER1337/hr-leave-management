using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentService.Application;
using Microsoft.AspNetCore.Mvc;

namespace AgentService.Api.Services;

public sealed class AgentExecutionService(
    IHttpClientFactory httpClientFactory,
    ILogger<AgentExecutionService> logger)
{

    public async Task<AgentExecutionResult> ExecuteAsync(
        Guid actionId,
        string authorization,
        CancellationToken cancellationToken)
    {
        // HR chiếm quyền thực thi bằng một cập nhật có điều kiện nguyên tử.
        // Chỉ một request có thể sở hữu claim tại một thời điểm.
        using var claimRequest = AgentHttpRequest.Create(
            HttpMethod.Post,
            $"/api/v1/agent-actions/{actionId}/execution/claim",
            authorization);
        var (claim, claimStatus, claimError) =
            await SendHrJsonAsync<AgentActionExecutionClaim>(claimRequest, cancellationToken);

        if (claim is null)
        {
            var outcomeUnknown = claimStatus is { } status &&
                (status == HttpStatusCode.Conflict ||
                 status == HttpStatusCode.RequestTimeout ||
                 status == HttpStatusCode.GatewayTimeout ||
                 status == HttpStatusCode.ServiceUnavailable ||
                 status == HttpStatusCode.BadGateway ||
                 (int)status == 429 ||
                 (int)status >= 500);
            return AgentExecutionResult.Failure(
                (int)(claimStatus ?? HttpStatusCode.ServiceUnavailable),
                outcomeUnknown ? "leave_result_unknown" : "action_not_executable",
                outcomeUnknown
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

        if (!string.Equals(claim.Status, "claimed", StringComparison.OrdinalIgnoreCase))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status409Conflict,
                "action_not_executable",
                "Đề xuất không ở trạng thái có thể thực thi.");
        }

        if (string.Equals(claim.ActionType, "LEAVE_CANCEL", StringComparison.Ordinal))
        {
            return await ExecuteCancelLeaveAsync(
                actionId,
                authorization,
                claim.Payload,
                cancellationToken);
        }

        if (string.Equals(claim.ActionType, "LEAVE_DECISION", StringComparison.Ordinal))
        {
            return await ExecuteLeaveDecisionAsync(
                actionId,
                authorization,
                claim.Payload,
                cancellationToken);
        }

        if (!string.Equals(claim.ActionType, "LEAVE_CREATE", StringComparison.Ordinal))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status409Conflict,
                "action_not_executable",
                "Loại đề xuất không được hỗ trợ.");
        }

        ConfirmedLeavePayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ConfirmedLeavePayload>(claim.Payload, AgentHttpRequest.JsonOptions);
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

    private async Task<AgentExecutionResult> ExecuteCancelLeaveAsync(
        Guid actionId,
        string authorization,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        ConfirmedLeaveCancellationPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ConfirmedLeaveCancellationPayload>(
                payloadJson, AgentHttpRequest.JsonOptions);
        }
        catch (JsonException exception)
        {
            logger.LogError(exception, "Confirmed cancellation action {ActionId} has invalid payload.", actionId);
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "invalid_action_payload",
                "Không thể xác minh nội dung đề xuất hủy.");
        }

        if (payload is null || payload.LeaveRequestId == Guid.Empty ||
            payload.Note?.Length > 1000)
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "invalid_action_payload",
                "Nội dung đề xuất hủy không hợp lệ.");
        }

        var (leaveRequest, readStatus) = await ReadLeaveRequestAsync(
            payload.LeaveRequestId, authorization, cancellationToken);
        if (leaveRequest is null)
        {
            if (IsTransientStatus(readStatus))
                return await RecordUnknownCancelOutcomeAsync(actionId, authorization, readStatus, cancellationToken);

            return await RecordFailedCancelOutcomeAsync(
                actionId, authorization, readStatus, "Không thể xác minh đơn nghỉ cần hủy.", cancellationToken);
        }

        var status = ParseLeaveStatus(leaveRequest.Status);
        if (status == "Cancelled")
            return await CompleteCancelActionAsync(actionId, authorization, cancellationToken);

        if (!string.Equals(status, "Pending", StringComparison.Ordinal))
        {
            return await RecordFailedCancelOutcomeAsync(
                actionId,
                authorization,
                HttpStatusCode.Conflict,
                "Chỉ có thể hủy đơn nghỉ đang chờ duyệt. Trạng thái đơn đã thay đổi.",
                cancellationToken);
        }

        using var request = AgentHttpRequest.Create(
            HttpMethod.Post,
            $"/api/v1/leave-requests/{payload.LeaveRequestId:D}/cancel",
            authorization,
            new CancelLeaveRequest(payload.Note));
        HttpResponseMessage response;
        try
        {
            response = await httpClientFactory
                .CreateClient(AgentHttpClients.Leave)
                .SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Leave cancellation request failed for action {ActionId}.", actionId);
            return await RecordUnknownCancelOutcomeAsync(
                actionId, authorization, HttpStatusCode.ServiceUnavailable, cancellationToken);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Leave cancellation request timed out for action {ActionId}.", actionId);
            return await RecordUnknownCancelOutcomeAsync(
                actionId, authorization, HttpStatusCode.GatewayTimeout, cancellationToken);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
                return await CompleteCancelActionAsync(actionId, authorization, cancellationToken);

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                var (latestRequest, latestStatus) = await ReadLeaveRequestAsync(
                    payload.LeaveRequestId, authorization, cancellationToken);
                if (latestRequest is not null &&
                    string.Equals(ParseLeaveStatus(latestRequest.Status), "Cancelled", StringComparison.Ordinal))
                    return await CompleteCancelActionAsync(actionId, authorization, cancellationToken);
                if (latestRequest is null && IsTransientStatus(latestStatus))
                    return await RecordUnknownCancelOutcomeAsync(
                        actionId, authorization, latestStatus, cancellationToken);
            }

            if (IsTransientStatus(response.StatusCode))
                return await RecordUnknownCancelOutcomeAsync(
                    actionId, authorization, response.StatusCode, cancellationToken);

            return await RecordFailedCancelOutcomeAsync(
                actionId,
                authorization,
                response.StatusCode,
                response.StatusCode == HttpStatusCode.Conflict
                    ? "Đơn nghỉ đã thay đổi trạng thái hoặc không còn chờ duyệt."
                    : MessageForStatus(response.StatusCode),
                cancellationToken);
        }
    }

    private async Task<AgentExecutionResult> ExecuteLeaveDecisionAsync(
        Guid actionId,
        string authorization,
        string payloadJson,
        CancellationToken cancellationToken)
    {
        ConfirmedLeaveDecisionPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ConfirmedLeaveDecisionPayload>(
                payloadJson, AgentHttpRequest.JsonOptions);
        }
        catch (JsonException exception)
        {
            logger.LogError(exception, "Confirmed leave decision action {ActionId} has invalid payload.", actionId);
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "invalid_action_payload",
                "Không thể xác minh nội dung quyết định nghỉ.");
        }

        if (payload is null || payload.LeaveRequestId == Guid.Empty ||
            payload.ActorId == Guid.Empty ||
            payload.Decision is not ("approve" or "reject") ||
            payload.Note?.Length > 1000)
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "invalid_action_payload",
                "Nội dung quyết định nghỉ không hợp lệ.");
        }

        var (leaveRequest, readStatus) = await ReadLeaveRequestAsync(
            payload.LeaveRequestId, authorization, cancellationToken);
        if (leaveRequest is null)
        {
            if (IsTransientStatus(readStatus))
                return await RecordUnknownDecisionOutcomeAsync(actionId, authorization, payload, readStatus, cancellationToken);
            return await RecordFailedDecisionOutcomeAsync(
                actionId, authorization, readStatus, "Không thể xác minh đơn nghỉ cần xử lý.", cancellationToken);
        }

        var targetStatus = payload.Decision == "approve" ? "Approved" : "Rejected";
        var currentStatus = ParseLeaveStatus(leaveRequest.Status);
        if (string.Equals(currentStatus, targetStatus, StringComparison.Ordinal))
        {
            if (WasDecisionMadeByActor(leaveRequest, targetStatus, payload.ActorId))
                return await CompleteDecisionActionAsync(actionId, authorization, payload, cancellationToken);

            return await RecordFailedDecisionOutcomeAsync(
                actionId, authorization, HttpStatusCode.Conflict,
                "Đơn nghỉ đã được xử lý bởi một thao tác khác.", cancellationToken);
        }

        if (!string.Equals(currentStatus, "Pending", StringComparison.Ordinal))
        {
            return await RecordFailedDecisionOutcomeAsync(
                actionId, authorization, HttpStatusCode.Conflict,
                "Đơn nghỉ không còn ở trạng thái chờ duyệt.", cancellationToken);
        }

        using var request = AgentHttpRequest.Create(
            HttpMethod.Patch,
            $"/api/v1/leave-requests/{payload.LeaveRequestId:D}/decision",
            authorization,
            new LeaveDecisionCommand(payload.Decision, payload.Note));
        HttpResponseMessage response;
        try
        {
            response = await httpClientFactory
                .CreateClient(AgentHttpClients.Leave)
                .SendAsync(request, cancellationToken);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Leave decision request failed for action {ActionId}.", actionId);
            return await ResolveDecisionAfterFailureAsync(
                actionId, authorization, payload, HttpStatusCode.ServiceUnavailable, cancellationToken);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Leave decision request timed out for action {ActionId}.", actionId);
            return await ResolveDecisionAfterFailureAsync(
                actionId, authorization, payload, HttpStatusCode.GatewayTimeout, cancellationToken);
        }

        using (response)
        {
            if (response.IsSuccessStatusCode)
                return await CompleteDecisionActionAsync(actionId, authorization, payload, cancellationToken);

            if (IsTransientStatus(response.StatusCode) || response.StatusCode == HttpStatusCode.Conflict)
                return await ResolveDecisionAfterFailureAsync(
                    actionId, authorization, payload, response.StatusCode, cancellationToken);

            return await RecordFailedDecisionOutcomeAsync(
                actionId,
                authorization,
                response.StatusCode,
                MessageForStatus(response.StatusCode),
                cancellationToken);
        }
    }

    private async Task<AgentExecutionResult> ResolveDecisionAfterFailureAsync(
        Guid actionId,
        string authorization,
        ConfirmedLeaveDecisionPayload payload,
        HttpStatusCode failureStatus,
        CancellationToken cancellationToken)
    {
        var (latest, latestStatus) = await ReadLeaveRequestAsync(
            payload.LeaveRequestId, authorization, cancellationToken);
        var targetStatus = payload.Decision == "approve" ? "Approved" : "Rejected";

        if (latest is not null &&
            string.Equals(ParseLeaveStatus(latest.Status), targetStatus, StringComparison.Ordinal) &&
            WasDecisionMadeByActor(latest, targetStatus, payload.ActorId))
            return await CompleteDecisionActionAsync(actionId, authorization, payload, cancellationToken);

        if (latest is null && IsTransientStatus(latestStatus))
            return await RecordUnknownDecisionOutcomeAsync(
                actionId, authorization, payload, latestStatus, cancellationToken);

        if (IsTransientStatus(failureStatus) && latest is not null &&
            string.Equals(ParseLeaveStatus(latest.Status), "Pending", StringComparison.Ordinal))
            return await RecordUnknownDecisionOutcomeAsync(
                actionId, authorization, payload, failureStatus, cancellationToken);

        return await RecordFailedDecisionOutcomeAsync(
            actionId,
            authorization,
            latest is null ? latestStatus : HttpStatusCode.Conflict,
            latest is not null && !string.Equals(ParseLeaveStatus(latest.Status), "Pending", StringComparison.Ordinal)
                ? "Đơn nghỉ đã thay đổi trạng thái bởi một thao tác khác."
                : "Không thể hoàn tất quyết định cho đơn nghỉ.",
            cancellationToken);
    }

    private static bool WasDecisionMadeByActor(
        LeaveRequestStatusSnapshot request,
        string targetStatus,
        Guid actorId) =>
        request.History?
            .OrderByDescending(item => item.CreatedAtUtc)
            .ThenByDescending(item => item.Id)
            .FirstOrDefault() is { } latest &&
        latest.ActorId == actorId &&
        string.Equals(latest.ToStatus, targetStatus, StringComparison.OrdinalIgnoreCase);

    private async Task<AgentExecutionResult> CompleteDecisionActionAsync(
        Guid actionId,
        string authorization,
        ConfirmedLeaveDecisionPayload payload,
        CancellationToken cancellationToken)
    {
        if (!await RecordResultAsync(
                actionId,
                authorization,
                succeeded: true,
                outcomeUnknown: false,
                resultCode: StatusCodes.Status200OK,
                leaveRequestId: payload.LeaveRequestId,
                cancellationToken))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "Đơn có thể đã được xử lý nhưng HR chưa ghi nhận kết quả. Hãy đối soát lại chính đề xuất này.");
        }

        return AgentExecutionResult.Success(
            new AgentExecuteResponse(actionId, payload.LeaveRequestId, "succeeded"));
    }

    private async Task<AgentExecutionResult> RecordFailedDecisionOutcomeAsync(
        Guid actionId,
        string authorization,
        HttpStatusCode statusCode,
        string message,
        CancellationToken cancellationToken)
    {
        var resultCode = (int)statusCode;
        if (!await RecordResultAsync(
                actionId,
                authorization,
                succeeded: false,
                outcomeUnknown: false,
                resultCode,
                leaveRequestId: null,
                cancellationToken))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "HR chưa ghi nhận được kết quả quyết định đơn nghỉ.");
        }

        return AgentExecutionResult.Failure(
            resultCode is >= 400 and < 600 ? resultCode : StatusCodes.Status502BadGateway,
            "leave_decision_rejected",
            message);
    }

    private async Task<AgentExecutionResult> RecordUnknownDecisionOutcomeAsync(
        Guid actionId,
        string authorization,
        ConfirmedLeaveDecisionPayload payload,
        HttpStatusCode statusCode,
        CancellationToken cancellationToken)
    {
        var resultCode = statusCode == HttpStatusCode.RequestTimeout
            ? StatusCodes.Status504GatewayTimeout
            : (int)statusCode;
        if (!await RecordResultAsync(
                actionId,
                authorization,
                succeeded: false,
                outcomeUnknown: true,
                resultCode,
                leaveRequestId: null,
                cancellationToken))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "Chưa xác định được kết quả quyết định và HR chưa ghi nhận trạng thái đối soát.");
        }

        return AgentExecutionResult.Failure(
            statusCode == HttpStatusCode.RequestTimeout
                ? StatusCodes.Status504GatewayTimeout
                : (int)statusCode,
            "leave_result_unknown",
            "Chưa xác định được đơn đã được xử lý hay chưa. Hãy đối soát lại chính đề xuất này; hệ thống sẽ kiểm tra trạng thái và lịch sử trước khi gửi lại.");
    }

    private async Task<(LeaveRequestStatusSnapshot? Request, HttpStatusCode Status)> ReadLeaveRequestAsync(
        Guid leaveRequestId,
        string authorization,
        CancellationToken cancellationToken)
    {
        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/leave-requests/{leaveRequestId:D}",
            authorization);
        try
        {
            using var response = await httpClientFactory
                .CreateClient(AgentHttpClients.Leave)
                .SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
                return (null, response.StatusCode);

            var leaveRequest = await response.Content.ReadFromJsonAsync<LeaveRequestStatusSnapshot>(
                AgentHttpRequest.JsonOptions, cancellationToken);
            return leaveRequest is null || leaveRequest.Id != leaveRequestId
                ? (null, HttpStatusCode.BadGateway)
                : (leaveRequest, response.StatusCode);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(exception, "Could not read leave request {LeaveRequestId} for cancellation.", leaveRequestId);
            return (null, HttpStatusCode.ServiceUnavailable);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Reading leave request {LeaveRequestId} for cancellation timed out.", leaveRequestId);
            return (null, HttpStatusCode.GatewayTimeout);
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Leave Service returned invalid cancellation status for {LeaveRequestId}.", leaveRequestId);
            return (null, HttpStatusCode.BadGateway);
        }
    }

    private async Task<AgentExecutionResult> CompleteCancelActionAsync(
        Guid actionId,
        string authorization,
        CancellationToken cancellationToken)
    {
        if (!await RecordResultAsync(
                actionId,
                authorization,
                succeeded: true,
                outcomeUnknown: false,
                resultCode: StatusCodes.Status200OK,
                leaveRequestId: null,
                cancellationToken))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "Đơn có thể đã được hủy nhưng HR chưa ghi nhận kết quả. Hãy thử đối soát lại chính đề xuất này.");
        }

        return AgentExecutionResult.Success(new AgentExecuteResponse(actionId, null, "succeeded"));
    }

    private async Task<AgentExecutionResult> RecordFailedCancelOutcomeAsync(
        Guid actionId,
        string authorization,
        HttpStatusCode statusCode,
        string message,
        CancellationToken cancellationToken)
    {
        var resultCode = (int)statusCode;
        if (!await RecordResultAsync(
                actionId,
                authorization,
                succeeded: false,
                outcomeUnknown: false,
                resultCode,
                leaveRequestId: null,
                cancellationToken))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "HR chưa ghi nhận được kết quả hủy đơn. Hãy kiểm tra lại trạng thái đơn.");
        }

        return AgentExecutionResult.Failure(
            resultCode is >= 400 and < 600 ? resultCode : StatusCodes.Status502BadGateway,
            "leave_cancellation_rejected",
            message);
    }

    private async Task<AgentExecutionResult> RecordUnknownCancelOutcomeAsync(
        Guid actionId,
        string authorization,
        HttpStatusCode statusCode,
        CancellationToken cancellationToken)
    {
        var resultCode = statusCode is HttpStatusCode.RequestTimeout
            ? StatusCodes.Status504GatewayTimeout
            : (int)statusCode;
        if (!await RecordResultAsync(
                actionId,
                authorization,
                succeeded: false,
                outcomeUnknown: true,
                resultCode,
                leaveRequestId: null,
                cancellationToken))
        {
            return AgentExecutionResult.Failure(
                StatusCodes.Status503ServiceUnavailable,
                "action_result_unavailable",
                "Chưa xác định được kết quả hủy đơn và HR chưa ghi nhận trạng thái đối soát.");
        }

        return AgentExecutionResult.Failure(
            statusCode == HttpStatusCode.RequestTimeout
                ? StatusCodes.Status504GatewayTimeout
                : (int)statusCode,
            "leave_result_unknown",
            "Chưa xác định được đơn đã hủy hay chưa. Hãy thử đối soát lại chính đề xuất này; hệ thống sẽ kiểm tra trạng thái đơn trước khi gửi lại yêu cầu.");
    }

    private static bool IsTransientStatus(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout or
            HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway ||
        (int)statusCode == 429 || (int)statusCode >= 500;

    private static string? ParseLeaveStatus(JsonElement status)
    {
        if (status.ValueKind == JsonValueKind.String)
        {
            var statusName = status.GetString();
            return new[] { "Pending", "Approved", "Rejected", "Cancelled" }
                .FirstOrDefault(item => string.Equals(item, statusName, StringComparison.OrdinalIgnoreCase));
        }

        if (status.ValueKind == JsonValueKind.Number &&
            status.TryGetInt32(out var statusValue) &&
            statusValue >= 0 && statusValue <= 3)
            return new[] { "Pending", "Approved", "Rejected", "Cancelled" }[statusValue];

        return null;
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
            using var request = AgentHttpRequest.Create(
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
        using var request = AgentHttpRequest.Create(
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

            var value = await response.Content.ReadFromJsonAsync<T>(AgentHttpRequest.JsonOptions, cancellationToken);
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

    private sealed record ConfirmedLeaveCancellationPayload(Guid LeaveRequestId, string? Note);

    private sealed record ConfirmedLeaveDecisionPayload(
        Guid LeaveRequestId,
        string Decision,
        string? Note,
        Guid ActorId);

    private sealed record LeaveDecisionCommand(string Decision, string? Note);

    private sealed record LeaveRequestHistorySnapshot(
        Guid Id,
        Guid ActorId,
        string Action,
        string? FromStatus,
        string ToStatus,
        string? Note,
        DateTime CreatedAtUtc);

    private sealed record LeaveRequestStatusSnapshot(
        Guid Id,
        JsonElement Status,
        IReadOnlyList<LeaveRequestHistorySnapshot>? History = null);

    private sealed record CancelLeaveRequest(string? Note);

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
