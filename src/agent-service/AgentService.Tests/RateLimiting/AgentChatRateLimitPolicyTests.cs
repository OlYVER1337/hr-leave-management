using System.Text.Json;
using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using AgentService.Api.RateLimiting;
using AgentService.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;

namespace AgentService.Tests;

public sealed class AgentChatRateLimitPolicyTests
{
    [Fact]
    public async Task RedisBackedMiddleware_AllowsChatAndRejectsOnlyAgentChatPath()
    {
        var store = new RecordingStore(new AgentChatRateLimitResult(false, 37));
        var middleware = new AgentChatRateLimitMiddleware(
            _ => Task.CompletedTask,
            store);
        var chatContext = CreateContext(Guid.NewGuid(), IPAddress.Parse("192.0.2.10"));
        chatContext.Request.Method = HttpMethods.Post;
        chatContext.Request.Path = "/api/v1/agent/chat";

        await middleware.InvokeAsync(chatContext);

        Assert.Equal(StatusCodes.Status429TooManyRequests, chatContext.Response.StatusCode);
        Assert.Equal("37", chatContext.Response.Headers["Retry-After"].ToString());
        Assert.Equal(1, store.CallCount);

        var allowedStore = new RecordingStore(new AgentChatRateLimitResult(true, 60));
        var allowedMiddleware = new AgentChatRateLimitMiddleware(
            context =>
            {
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return Task.CompletedTask;
            },
            allowedStore);
        var healthContext = new DefaultHttpContext();
        healthContext.Request.Method = HttpMethods.Get;
        healthContext.Request.Path = "/health/ready";

        await allowedMiddleware.InvokeAsync(healthContext);

        Assert.Equal(StatusCodes.Status204NoContent, healthContext.Response.StatusCode);
        Assert.Equal(0, allowedStore.CallCount);
    }

    [Fact]
    public async Task PartitionedLimiter_AllowsTwelveRequestsAndRejectsThirteenthWith429AndRetryAfter()
    {
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(
            AgentChatRateLimitPolicy.CreatePartition);
        var employee = CreateContext(Guid.NewGuid(), IPAddress.Parse("192.0.2.10"));

        for (var i = 0; i < 12; i++)
        {
            using var lease = limiter.AttemptAcquire(employee);
            Assert.True(lease.IsAcquired);
        }

        using var rejectedLease = limiter.AttemptAcquire(employee);
        Assert.False(rejectedLease.IsAcquired);

        var options = new RateLimiterOptions();
        AgentChatRateLimitPolicy.Configure(options);
        Assert.Equal(StatusCodes.Status429TooManyRequests, options.RejectionStatusCode);

        using var responseBody = new MemoryStream();
        var responseContext = new DefaultHttpContext();
        responseContext.Response.Body = responseBody;
        await options.OnRejected!(
            new OnRejectedContext
            {
                HttpContext = responseContext,
                Lease = rejectedLease
            },
            CancellationToken.None);

        Assert.Equal(StatusCodes.Status429TooManyRequests, responseContext.Response.StatusCode);
        Assert.Equal(
            "application/problem+json",
            responseContext.Response.ContentType?.Split(';', 2)[0]);
        Assert.True(int.TryParse(
            responseContext.Response.Headers["Retry-After"].ToString(),
            out var retryAfterSeconds));
        Assert.True(retryAfterSeconds > 0);

        responseBody.Position = 0;
        using var problem = await JsonDocument.ParseAsync(responseBody);
        Assert.Equal(StatusCodes.Status429TooManyRequests, problem.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Quá nhiều yêu cầu", problem.RootElement.GetProperty("title").GetString());
    }

    [Fact]
    public async Task InMemoryFallback_AllowsTwelveRequestsAndRejectsThirteenth()
    {
        var fallback = new InMemoryAgentChatRateLimitStore();
        var partition = "employee:outage-test";

        for (var i = 0; i < 12; i++)
        {
            var allowed = await fallback.TryAcquireAsync(partition, CancellationToken.None);
            Assert.True(allowed.IsAllowed);
        }

        var rejected = await fallback.TryAcquireAsync(partition, CancellationToken.None);
        Assert.False(rejected.IsAllowed);
        Assert.True(rejected.RetryAfterSeconds > 0);
    }

    [Fact]
    public void PartitionedLimiter_UsesAnIndependentBucketForEachEmployee()
    {
        using var limiter = PartitionedRateLimiter.Create<HttpContext, string>(
            AgentChatRateLimitPolicy.CreatePartition);
        var firstEmployee = CreateContext(Guid.NewGuid(), IPAddress.Parse("192.0.2.10"));
        var secondEmployee = CreateContext(Guid.NewGuid(), IPAddress.Parse("192.0.2.10"));

        for (var i = 0; i < 12; i++)
        {
            using var lease = limiter.AttemptAcquire(firstEmployee);
            Assert.True(lease.IsAcquired);
        }

        using var firstEmployeeRejected = limiter.AttemptAcquire(firstEmployee);
        Assert.False(firstEmployeeRejected.IsAcquired);

        using var secondEmployeeLease = limiter.AttemptAcquire(secondEmployee);
        Assert.True(secondEmployeeLease.IsAcquired);
    }

    [Fact]
    public void GetPartitionKey_UsesEmployeeIdBeforeRemoteAddress()
    {
        var employeeId = Guid.NewGuid();
        var first = CreateContext(employeeId, IPAddress.Parse("192.0.2.10"));
        var sameEmployee = CreateContext(employeeId, IPAddress.Parse("192.0.2.11"));
        var otherEmployee = CreateContext(Guid.NewGuid(), IPAddress.Parse("192.0.2.10"));

        Assert.Equal(
            AgentChatRateLimitPolicy.GetPartitionKey(first),
            AgentChatRateLimitPolicy.GetPartitionKey(sameEmployee));
        Assert.NotEqual(
            AgentChatRateLimitPolicy.GetPartitionKey(first),
            AgentChatRateLimitPolicy.GetPartitionKey(otherEmployee));
    }

    [Fact]
    public void GetPartitionKey_FallsBackToRemoteAddressWhenNoEmployeeClaimExists()
    {
        var context = CreateContext(null, IPAddress.Parse("192.0.2.15"));

        Assert.Equal(
            "ip:192.0.2.15",
            AgentChatRateLimitPolicy.GetPartitionKey(context));
    }

    private static DefaultHttpContext CreateContext(Guid? employeeId, IPAddress address)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = address;
        if (employeeId.HasValue)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, employeeId.Value.ToString())],
                authenticationType: "test"));
        }

        return context;
    }

    private sealed class RecordingStore(AgentChatRateLimitResult result)
        : IAgentChatRateLimitStore
    {
        public int CallCount { get; private set; }

        public Task<AgentChatRateLimitResult> TryAcquireAsync(
            string partitionKey,
            CancellationToken cancellationToken)
        {
            CallCount++;
            return Task.FromResult(result);
        }
    }
}
