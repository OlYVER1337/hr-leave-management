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
