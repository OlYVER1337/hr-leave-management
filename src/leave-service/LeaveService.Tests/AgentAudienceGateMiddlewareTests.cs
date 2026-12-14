using System.Net;
using System.Security.Claims;
using LeaveService.Api.Authorization;
using LeaveService.Api.Middleware;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LeaveService.Tests;

public sealed class AgentAudienceGateMiddlewareTests
{
    [Fact]
    public async Task AllowsCheckWindowForAgentTokenAfterValidatingSession()
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(HttpMethods.Post, "/api/v1/leave-requests/check-window");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("/api/v1/agent-sessions/current", sessionHandler.LastRequestPath);
    }

    [Fact]
    public async Task AllowsLeaveValidationForAgentTokenAfterValidatingSession()
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(HttpMethods.Post, "/api/v1/leave-requests/validate");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("/api/v1/agent-sessions/current", sessionHandler.LastRequestPath);
    }

    [Fact]
    public async Task AllowsLeaveRequestDetailsForAgentTokenAfterValidatingSession()
    {
        var requestId = Guid.NewGuid();
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(HttpMethods.Get, $"/api/v1/leave-requests/{requestId:D}");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("/api/v1/agent-sessions/current", sessionHandler.LastRequestPath);
    }

    [Fact]
    public async Task AllowsVisibleLeaveRequestSearchForAgentTokenAfterValidatingSession()
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(HttpMethods.Get, "/api/v1/leave-requests");
        context.Request.QueryString = new QueryString("?page=1&pageSize=10&employeeId=00000000-0000-0000-0000-000000000001");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("/api/v1/agent-sessions/current", sessionHandler.LastRequestPath);
    }

    [Theory]
    [InlineData("GET", "/api/v1/leave-requests/pending-approval")]
    [InlineData("GET", "/api/v1/leave-requests/summary")]
    [InlineData("PATCH", "/api/v1/leave-requests/00000000-0000-0000-0000-000000000001/decision")]
    public async Task AllowsManagerApprovalEndpointsForAgentTokenAfterValidatingSession(
        string method,
        string path)
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(method, path);

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("/api/v1/agent-sessions/current", sessionHandler.LastRequestPath);
    }

    [Fact]
    public async Task AllowsLeaveRequestCancellationForAgentTokenAfterValidatingSession()
    {
        var requestId = Guid.NewGuid();
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(HttpMethods.Post, $"/api/v1/leave-requests/{requestId:D}/cancel");

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.Equal(StatusCodes.Status200OK, context.Response.StatusCode);
        Assert.Equal("/api/v1/agent-sessions/current", sessionHandler.LastRequestPath);
    }

    [Theory]
    [InlineData("GET", "/api/v1/leave-requests/00000000-0000-0000-0000-000000000001/cancel")]
    [InlineData("POST", "/api/v1/leave-requests/not-a-guid/cancel")]
    [InlineData("POST", "/api/v1/leave-requests/00000000-0000-0000-0000-000000000001/cancel/extra")]
    public async Task BlocksInvalidLeaveRequestCancellationRouteForAgentToken(string method, string path)
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);

        var context = CreateAgentContext(method, path, hasAgentAccessiblePolicy: false);
        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Null(sessionHandler.LastRequestPath);
    }

    [Theory]
    [InlineData("/api/v1/leave-requests/not-a-guid")]
    [InlineData("/api/v1/leave-requests/00000000-0000-0000-0000-000000000001/history")]
    public async Task BlocksInvalidLeaveRequestDetailsRouteForAgentToken(string path)
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);

        var context = CreateAgentContext(HttpMethods.Get, path, hasAgentAccessiblePolicy: false);
        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Null(sessionHandler.LastRequestPath);
    }

    [Fact]
    public async Task BlocksUnlistedAgentRouteBeforeValidatingSession()
    {
        var nextCalled = false;
        var sessionHandler = new SessionHandler();
        using var client = new HttpClient(sessionHandler)
        {
            BaseAddress = new Uri("http://hr.test")
        };
        var middleware = new AgentAudienceGateMiddleware(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            new SingleClientFactory(client),
            NullLogger<AgentAudienceGateMiddleware>.Instance);
        var context = CreateAgentContext(HttpMethods.Post, "/api/v1/leave-requests/summary", hasAgentAccessiblePolicy: false);

        await middleware.InvokeAsync(context);

        Assert.False(nextCalled);
        Assert.Equal(StatusCodes.Status403Forbidden, context.Response.StatusCode);
        Assert.Null(sessionHandler.LastRequestPath);
    }

    private static DefaultHttpContext CreateAgentContext(string method, string path, bool hasAgentAccessiblePolicy = true)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = method;
        context.Request.Path = path;
        context.Request.Headers.Authorization = "Bearer test-agent-token";
        context.User = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("token_use", "agent")],
            "Test"));
        if (hasAgentAccessiblePolicy)
        {
            context.SetEndpoint(new Endpoint(
                _ => Task.CompletedTask,
                new EndpointMetadataCollection(new AuthorizeAttribute
                {
                    Policy = AgentPolicies.LeavesRead
                }),
                "agent-accessible"));
        }
        return context;
    }

    private sealed class SingleClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class SessionHandler : HttpMessageHandler
    {
        public string? LastRequestPath { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            LastRequestPath = request.RequestUri?.AbsolutePath;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }
}
