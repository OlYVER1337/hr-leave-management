using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentService.Api.Services;
using Microsoft.AspNetCore.Http;

namespace AgentService.Tests;

public sealed class AgentExecutionServiceTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ExecuteAsync_OnlyCreatesLeaveAfterConfirmedActionAndRecords201AsSucceeded()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var authorization = "Bearer test-agent-token";
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            Assert.Equal(authorization, request.Headers.Authorization?.ToString());

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/confirmed", StringComparison.Ordinal))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    LeaveTypeId = 4,
                    StartDate = new DateOnly(2026, 12, 3),
                    EndDate = new DateOnly(2026, 12, 4),
                    Reason = "Nghỉ phép"
                });
                return JsonResponse(HttpStatusCode.OK, new
                {
                    Id = actionId,
                    ActionType = "LEAVE_CREATE",
                    Payload = payload
                });
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == "/api/v1/leave-requests")
            {
                Assert.Equal(actionId.ToString(), request.Headers.GetValues("Idempotency-Key").Single());
                using var body = JsonDocument.Parse(
                    await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal(4, body.RootElement.GetProperty("leaveTypeId").GetInt32());
                Assert.Equal("Nghỉ phép", body.RootElement.GetProperty("reason").GetString());
                return JsonResponse(HttpStatusCode.Created, new { id = leaveRequestId });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(
                    await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.True(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.Equal(201, body.RootElement.GetProperty("resultCode").GetInt32());
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = new AgentExecutionService(
            factory,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentExecutionService>.Instance);

        var result = await service.ExecuteAsync(actionId, authorization, CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ConfirmPendingAndExecuteAsync_ReportsSuccessOnlyAfterLeaveCreatedAndResultRecorded()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath == "/api/v1/agent-actions/confirm-pending")
            {
                return JsonResponse(HttpStatusCode.OK, new { id = actionId });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/confirmed", StringComparison.Ordinal))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    LeaveTypeId = 2,
                    StartDate = new DateOnly(2026, 12, 2),
                    EndDate = new DateOnly(2026, 12, 4),
                    Reason = "Bị bệnh"
                });
                return JsonResponse(HttpStatusCode.OK, new
                {
                    Id = actionId,
                    ActionType = "LEAVE_CREATE",
                    Payload = payload
                });
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == "/api/v1/leave-requests")
            {
                return JsonResponse(HttpStatusCode.Created, new { id = leaveRequestId });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = new AgentExecutionService(
            factory,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentExecutionService>.Instance);

        var result = await service.ConfirmPendingAndExecuteAsync(
            "Bearer test-agent-token",
            CancellationToken.None);

        Assert.Equal("Đơn nghỉ của bạn đã được tạo thành công.", result.Message);
        Assert.Equal(actionId, result.ActionOutcome?.ActionId);
        Assert.Equal("succeeded", result.ActionOutcome?.Status);
        Assert.DoesNotContain(actionId.ToString(), result.Message);
        Assert.DoesNotContain(leaveRequestId.ToString(), result.Message);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotCallLeaveWhenActionIsNotConfirmed()
    {
        var leaveCalled = false;
        var factory = new StubHttpClientFactory((clientName, request, _) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/confirmed", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/idempotency", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Conflict));
            }

            if (clientName == "AgentLeave")
            {
                leaveCalled = true;
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = new AgentExecutionService(
            factory,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentExecutionService>.Instance);

        var result = await service.ExecuteAsync(
            Guid.NewGuid(),
            "Bearer test-agent-token",
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
        Assert.False(leaveCalled);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesTimeoutWithSameIdempotencyKeyAndRecordsSuccess()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var leaveAttempts = 0;
        var idempotencyKeys = new List<string>();
        bool? recordedSucceeded = null;
        int? recordedResultCode = null;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/confirmed", StringComparison.Ordinal))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    LeaveTypeId = 4,
                    StartDate = new DateOnly(2026, 12, 3),
                    EndDate = new DateOnly(2026, 12, 4),
                    Reason = "Nghỉ phép"
                });
                return JsonResponse(HttpStatusCode.OK, new
                {
                    Id = actionId,
                    ActionType = "LEAVE_CREATE",
                    Payload = payload
                });
            }

            if (clientName == "AgentLeave")
            {
                leaveAttempts++;
                idempotencyKeys.Add(request.Headers.GetValues("Idempotency-Key").Single());
                if (leaveAttempts == 1)
                    throw new TaskCanceledException("simulated timeout after request may have committed");

                return JsonResponse(HttpStatusCode.Created, new { id = leaveRequestId });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(
                    await request.Content!.ReadAsStringAsync(cancellationToken));
                recordedSucceeded = body.RootElement.GetProperty("succeeded").GetBoolean();
                recordedResultCode = body.RootElement.GetProperty("resultCode").GetInt32();
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = new AgentExecutionService(
            factory,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentExecutionService>.Instance);

        var result = await service.ExecuteAsync(
            actionId,
            "Bearer test-agent-token",
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.Equal(2, leaveAttempts);
        Assert.Equal([actionId.ToString(), actionId.ToString()], idempotencyKeys);
        Assert.True(recordedSucceeded);
        Assert.Equal(201, recordedResultCode);
    }

    [Fact]
    public async Task ExecuteAsync_LeavesActionRetryableWhenLeaveOutcomeRemainsUnknown()
    {
        var actionId = Guid.NewGuid();
        var leaveAttempts = 0;
        var resultRecorded = false;
        var factory = new StubHttpClientFactory((clientName, request, _) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/confirmed", StringComparison.Ordinal))
            {
                var payload = JsonSerializer.Serialize(new
                {
                    LeaveTypeId = 4,
                    StartDate = new DateOnly(2026, 12, 3),
                    EndDate = new DateOnly(2026, 12, 4),
                    Reason = "Nghỉ phép"
                });
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    Id = actionId,
                    ActionType = "LEAVE_CREATE",
                    Payload = payload
                }));
            }

            if (clientName == "AgentLeave")
            {
                leaveAttempts++;
                return Task.FromException<HttpResponseMessage>(
                    new TaskCanceledException("simulated downstream timeout"));
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                resultRecorded = true;
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = new AgentExecutionService(
            factory,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<AgentExecutionService>.Instance);

        var result = await service.ExecuteAsync(
            actionId,
            "Bearer test-agent-token",
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status504GatewayTimeout, result.StatusCode);
        Assert.Equal("leave_result_unknown", result.ErrorCode);
        Assert.Equal(2, leaveAttempts);
        Assert.False(resultRecorded);
    }

    private static HttpResponseMessage JsonResponse<T>(HttpStatusCode statusCode, T value) =>
        new(statusCode)
        {
            Content = JsonContent.Create(value, options: JsonOptions)
        };

    private sealed class StubHttpClientFactory(
        Func<string, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) =>
            new(new StubHandler(name, send))
            {
                BaseAddress = new Uri("http://service.test")
            };
    }

    private sealed class StubHandler(
        string clientName,
        Func<string, HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            send(clientName, request, cancellationToken);
    }
}
