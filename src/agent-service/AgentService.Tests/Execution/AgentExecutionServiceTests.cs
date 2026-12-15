using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AgentService.Api.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentService.Tests;

public sealed class AgentExecutionServiceTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task ExecuteAsync_ClaimsActionBeforeCreatingLeaveAndPersistsSuccess()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                return ClaimResponse(actionId);
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == "/api/v1/leave-requests")
            {
                Assert.Equal(actionId.ToString(), request.Headers.GetValues("Idempotency-Key").Single());
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal(4, body.RootElement.GetProperty("leaveTypeId").GetInt32());
                Assert.Equal("Nghỉ phép", body.RootElement.GetProperty("reason").GetString());
                return JsonResponse(HttpStatusCode.Created, new { id = leaveRequestId });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.True(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.False(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                Assert.Equal(201, body.RootElement.GetProperty("resultCode").GetInt32());
                Assert.Equal(leaveRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_ApprovesPendingLeaveAndPersistsDecisionResult()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
                return DecisionClaimResponse(actionId, leaveRequestId, actorId, "approve");

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}" &&
                request.Method == HttpMethod.Get)
                return JsonResponse(HttpStatusCode.OK, new
                {
                    id = leaveRequestId,
                    status = 0,
                    history = Array.Empty<object>()
                });

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}/decision")
            {
                Assert.Equal(HttpMethod.Patch, request.Method);
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal("approve", body.RootElement.GetProperty("decision").GetString());
                Assert.Equal("Đã xác nhận lịch làm việc.", body.RootElement.GetProperty("note").GetString());
                return JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId, status = 1 });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.True(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.False(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                Assert.Equal(200, body.RootElement.GetProperty("resultCode").GetInt32());
                Assert.Equal(leaveRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_RejectsPendingLeaveAndPersistsDecisionResult()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
                return DecisionClaimResponse(actionId, leaveRequestId, actorId, "reject");

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}" &&
                request.Method == HttpMethod.Get)
                return JsonResponse(HttpStatusCode.OK, new
                {
                    id = leaveRequestId,
                    status = 0,
                    history = Array.Empty<object>()
                });

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}/decision")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal("reject", body.RootElement.GetProperty("decision").GetString());
                return JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId, status = 2 });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.True(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.False(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                Assert.Equal(200, body.RootElement.GetProperty("resultCode").GetInt32());
                Assert.Equal(leaveRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_ReconcilesTimedOutDecisionFromLeaveHistoryWithoutRepeatingIt()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var actorId = Guid.NewGuid();
        var leaveReadCount = 0;
        var patchCount = 0;
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
                return DecisionClaimResponse(actionId, leaveRequestId, actorId, "approve");

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}" &&
                request.Method == HttpMethod.Get)
            {
                leaveReadCount++;
                return leaveReadCount == 1
                    ? JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId, status = 0, history = Array.Empty<object>() })
                    : JsonResponse(HttpStatusCode.OK, new
                    {
                        id = leaveRequestId,
                        status = 1,
                        history = new[]
                        {
                            new
                            {
                                id = Guid.NewGuid(),
                                actorId,
                                action = "Approved",
                                fromStatus = "Pending",
                                toStatus = "Approved",
                                note = "Đã xác nhận lịch làm việc.",
                                createdAtUtc = DateTime.UtcNow
                            }
                        }
                    });
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}/decision")
            {
                patchCount++;
                return JsonResponse(HttpStatusCode.ServiceUnavailable, new { title = "Unavailable" });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.True(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.Equal(leaveRequestId, body.RootElement.GetProperty("leaveRequestId").GetGuid());
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(1, patchCount);
        Assert.Equal(2, leaveReadCount);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_CancelsOwnPendingLeaveAndRecordsHttp200()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
                return CancelClaimResponse(actionId, leaveRequestId);

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}" &&
                request.Method == HttpMethod.Get)
                return JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId, status = 0 });

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}/cancel")
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.Equal("Đổi kế hoạch", body.RootElement.GetProperty("note").GetString());
                return JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId });
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.True(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.False(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                Assert.Equal(200, body.RootElement.GetProperty("resultCode").GetInt32());
                Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("leaveRequestId").ValueKind);
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });

        var result = await CreateService(factory).ExecuteAsync(
            actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal("succeeded", result.Response?.Status);
        Assert.Null(result.Response?.LeaveRequestId);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_ReconcilesTimedOutCancellationBeforeRetryingIt()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var claimCount = 0;
        var leaveCancelCalls = 0;
        var unknownRecorded = false;
        var successRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
            {
                claimCount++;
                return CancelClaimResponse(actionId, leaveRequestId);
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}" &&
                request.Method == HttpMethod.Get)
            {
                var currentStatus = claimCount == 1 ? 0 : 3;
                return JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId, status = currentStatus });
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}/cancel")
            {
                leaveCancelCalls++;
                throw new TaskCanceledException("timeout after cancellation may have committed");
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                var succeeded = body.RootElement.GetProperty("succeeded").GetBoolean();
                if (succeeded)
                {
                    Assert.False(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                    Assert.Equal(200, body.RootElement.GetProperty("resultCode").GetInt32());
                    successRecorded = true;
                }
                else
                {
                    Assert.True(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                    Assert.Equal(504, body.RootElement.GetProperty("resultCode").GetInt32());
                    unknownRecorded = true;
                }
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var first = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);
        var second = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal("leave_result_unknown", first.ErrorCode);
        Assert.Equal(StatusCodes.Status504GatewayTimeout, first.StatusCode);
        Assert.Equal(StatusCodes.Status200OK, second.StatusCode);
        Assert.Equal(2, claimCount);
        Assert.Equal(1, leaveCancelCalls);
        Assert.True(unknownRecorded);
        Assert.True(successRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotCancelLeaveThatIsNoLongerPending()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var cancelCalled = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
                return CancelClaimResponse(actionId, leaveRequestId);

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == $"/api/v1/leave-requests/{leaveRequestId:D}")
                return JsonResponse(HttpStatusCode.OK, new { id = leaveRequestId, status = 1 });

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath.EndsWith("/cancel", StringComparison.Ordinal))
                cancelCalled = true;

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.False(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.Equal(409, body.RootElement.GetProperty("resultCode").GetInt32());
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });

        var result = await CreateService(factory).ExecuteAsync(
            actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
        Assert.Equal("leave_cancellation_rejected", result.ErrorCode);
        Assert.False(cancelCalled);
    }

    [Fact]
    public async Task ExecuteAsync_TreatsClaimTimeoutAsUnknownWithoutCallingLeave()
    {
        var factory = new StubHttpClientFactory((clientName, request, _) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.GatewayTimeout));
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(
            Guid.NewGuid(),
            "Bearer test-agent-token",
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status504GatewayTimeout, result.StatusCode);
        Assert.Equal("leave_result_unknown", result.ErrorCode);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsStoredSuccessWithoutCallingLeaveAgain()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var leaveCalled = false;
        var factory = new StubHttpClientFactory((clientName, request, _) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    id = actionId,
                    actionType = "LEAVE_CREATE",
                    payload = "",
                    status = "succeeded",
                    leaveRequestId
                }));
            }

            if (clientName == "AgentLeave")
                leaveCalled = true;

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.False(leaveCalled);
    }

    [Fact]
    public async Task ExecuteAsync_DoesNotSendLeaveWhenAnotherExecutionOwnsTheClaim()
    {
        var factory = new StubHttpClientFactory((clientName, request, _) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
            {
                return Task.FromResult(JsonResponse(HttpStatusCode.OK, new
                {
                    id = Guid.NewGuid(),
                    actionType = "LEAVE_CREATE",
                    payload = "",
                    status = "in_progress",
                    leaveRequestId = (Guid?)null
                }));
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(Guid.NewGuid(), "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status409Conflict, result.StatusCode);
        Assert.Equal("leave_result_unknown", result.ErrorCode);
    }

    [Fact]
    public async Task ExecuteAsync_RetriesTimeoutWithSameIdempotencyKeyAndRecordsSuccess()
    {
        var actionId = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        var leaveAttempts = 0;
        var idempotencyKeys = new List<string>();
        var resultRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
            {
                return ClaimResponse(actionId);
            }

            if (clientName == "AgentLeave" &&
                request.RequestUri!.AbsolutePath == "/api/v1/leave-requests")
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
                resultRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        Assert.Equal(leaveRequestId, result.Response?.LeaveRequestId);
        Assert.Equal(2, leaveAttempts);
        Assert.Equal([actionId.ToString(), actionId.ToString()], idempotencyKeys);
        Assert.True(resultRecorded);
    }

    [Fact]
    public async Task ExecuteAsync_PersistsOutcomeUnknownWhenLeaveTimesOutTwice()
    {
        var actionId = Guid.NewGuid();
        var leaveAttempts = 0;
        var outcomeUnknownRecorded = false;
        var factory = new StubHttpClientFactory(async (clientName, request, cancellationToken) =>
        {
            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/execution/claim", StringComparison.Ordinal))
                return ClaimResponse(actionId);

            if (clientName == "AgentLeave")
            {
                leaveAttempts++;
                throw new TaskCanceledException("simulated downstream timeout");
            }

            if (clientName == "AgentHr" &&
                request.RequestUri!.AbsolutePath.EndsWith("/result", StringComparison.Ordinal))
            {
                using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                Assert.False(body.RootElement.GetProperty("succeeded").GetBoolean());
                Assert.True(body.RootElement.GetProperty("outcomeUnknown").GetBoolean());
                Assert.Equal(504, body.RootElement.GetProperty("resultCode").GetInt32());
                outcomeUnknownRecorded = true;
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            throw new InvalidOperationException($"Unexpected request: {clientName} {request.RequestUri}");
        });
        var service = CreateService(factory);

        var result = await service.ExecuteAsync(actionId, "Bearer test-agent-token", CancellationToken.None);

        Assert.Equal(StatusCodes.Status504GatewayTimeout, result.StatusCode);
        Assert.Equal("leave_result_unknown", result.ErrorCode);
        Assert.Equal(2, leaveAttempts);
        Assert.True(outcomeUnknownRecorded);
    }

    private static AgentExecutionService CreateService(IHttpClientFactory factory) =>
        new(factory, NullLogger<AgentExecutionService>.Instance);

    private static HttpResponseMessage ClaimResponse(Guid actionId)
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
            Payload = payload,
            Status = "claimed",
            LeaveRequestId = (Guid?)null
        });
    }

    private static HttpResponseMessage DecisionClaimResponse(
        Guid actionId,
        Guid leaveRequestId,
        Guid actorId,
        string decision)
    {
        var payload = JsonSerializer.Serialize(new
        {
            LeaveRequestId = leaveRequestId,
            Decision = decision,
            Note = "Đã xác nhận lịch làm việc.",
            ActorId = actorId
        });
        return JsonResponse(HttpStatusCode.OK, new
        {
            Id = actionId,
            ActionType = "LEAVE_DECISION",
            Payload = payload,
            Status = "claimed",
            LeaveRequestId = (Guid?)null
        });
    }

    private static HttpResponseMessage CancelClaimResponse(Guid actionId, Guid leaveRequestId)
    {
        var payload = JsonSerializer.Serialize(new
        {
            LeaveRequestId = leaveRequestId,
            Note = "Đổi kế hoạch"
        });
        return JsonResponse(HttpStatusCode.OK, new
        {
            Id = actionId,
            ActionType = "LEAVE_CANCEL",
            Payload = payload,
            Status = "claimed",
            LeaveRequestId = (Guid?)null
        });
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
