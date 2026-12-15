using System.Security.Claims;
using HrService.Api.Authorization;
using HrService.Api.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HrService.Tests;

public sealed class AgentAudienceGateMiddlewareTests
{
    [Theory]
    [InlineData(AgentPolicies.Accessible)]
    [InlineData(AgentPolicies.AccessibleEmployeesRead)]
    [InlineData(AgentPolicies.AgentSession)]
    [InlineData(AgentPolicies.CreateLeave)]
    [InlineData(AgentPolicies.CancelLeave)]
    [InlineData(AgentPolicies.DecideLeave)]
    public async Task AllowsAgentEndpointWithAgentPolicyMetadata(string policy)
    {
        var nextCalled = false;
        var context = CreateAgentContext(policy);
        var middleware = new AgentAudienceGateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
    }

    [Fact]
    public async Task BlocksAgentEndpointWithoutAgentPolicyMetadata()
    {
        var nextCalled = false;
        var context = CreateAgentContext(null);
        var middleware = new AgentAudienceGateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task BlocksAgentActionPathWhenAuthorizeMetadataIsMissing()
    {
        var nextCalled = false;
        var context = CreateAgentContext(null);
        context.Request.Path = "/api/v1/agent-actions/11111111-1111-1111-1111-111111111111/confirm";
        var middleware = new AgentAudienceGateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
    }

    [Fact]
    public async Task DoesNotApplyAgentGateToHumanJwt()
    {
        var nextCalled = false;
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D"))],
                authenticationType: "human-test"))
        };
        var middleware = new AgentAudienceGateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
    }

    private static DefaultHttpContext CreateAgentContext(string? policy)
    {
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim("token_use", "agent"),
                    new Claim(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString("D"))
                ],
                authenticationType: "agent-test"))
        };
        if (policy is not null)
        {
            context.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new AuthorizeAttribute { Policy = policy }),
                "agent-endpoint"));
        }

        return context;
    }
}
