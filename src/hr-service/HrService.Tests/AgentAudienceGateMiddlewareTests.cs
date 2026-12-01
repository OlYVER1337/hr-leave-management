using System.Security.Claims;
using HrService.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HrService.Tests;

public sealed class AgentAudienceGateMiddlewareTests
{
    [Theory]
    [InlineData("GET", "/api/v1/holidays", true)]
    [InlineData("GET", "/api/v1/leave-types/12", true)]
    [InlineData("GET", "/api/v1/leave-types", false)]
    [InlineData("GET", "/api/v1/leave-types/12/other", false)]
    [InlineData("POST", "/api/v1/leave-types/12", false)]
    public async Task InvokeAsync_AllowsOnlyRequiredReadCatalogRoutes(
        string method,
        string path,
        bool expectedAllowed)
    {
        var nextCalled = false;
        var middleware = new AgentAudienceGateMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("token_use", "agent")],
            authenticationType: "test"));

        await middleware.InvokeAsync(context);

        Assert.Equal(expectedAllowed, nextCalled);
        Assert.Equal(
            expectedAllowed ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden,
            context.Response.StatusCode);
    }
}
