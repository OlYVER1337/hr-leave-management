using System.Net;
using System.Security.Claims;
using System.Threading.RateLimiting;
using AgentService.Api.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace AgentService.Tests;

public sealed class AgentChatRateLimitPolicyTests
{
    [Fact]
    public void TokenBucket_AllowsTwelveRequestsAndRejectsTheThirteenth()
    {
        using var limiter = new TokenBucketRateLimiter(
            AgentChatRateLimitPolicy.CreateOptions());

        for (var i = 0; i < 12; i++)
        {
            using var lease = limiter.AttemptAcquire();
            Assert.True(lease.IsAcquired);
        }

        using var rejectedLease = limiter.AttemptAcquire();
        Assert.False(rejectedLease.IsAcquired);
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
}
