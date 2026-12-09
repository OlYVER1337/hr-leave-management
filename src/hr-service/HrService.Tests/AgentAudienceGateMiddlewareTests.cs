using System.Security.Claims;
using HrService.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Xunit;

namespace HrService.Tests;

public sealed class AgentAudienceGateMiddlewareTests
{
    [Theory]
    [InlineData("GET", "/api/v1/holidays", true)]
    [InlineData("GET", "/api/v1/employees", true)]
    [InlineData("POST", "/api/v1/employees", false)]
    [InlineData("GET", "/api/v1/employees/overview", true)]
    [InlineData("POST", "/api/v1/employees/overview", false)]
    [InlineData("GET", "/api/v1/employees/department-summary", true)]
    [InlineData("POST", "/api/v1/employees/department-summary", false)]
    [InlineData("GET", "/api/v1/leave-catalog", true)]
    [InlineData("GET", "/api/v1/leave-types", true)]
    [InlineData("GET", "/api/v1/leave-policies", true)]
    [InlineData("GET", "/api/v1/lookup/employees/00000000-0000-0000-0000-000000000001", true)]
    [InlineData("POST", "/api/v1/lookup/employees/batch", true)]
    [InlineData("GET", "/api/v1/leave-scope/managers/00000000-0000-0000-0000-000000000001/employee-ids", true)]
    [InlineData("POST", "/api/v1/leave-scope/managers/00000000-0000-0000-0000-000000000001/employee-ids", false)]
    [InlineData("GET", "/api/v1/leave-scope/managers/not-a-guid/employee-ids", false)]
    [InlineData("GET", "/api/v1/leave-scope/managers/00000000-0000-0000-0000-000000000001/employee-ids/extra", false)]
    [InlineData("GET", "/api/v1/lookup/employees/batch", false)]
    [InlineData("GET", "/api/v1/lookup/employees/00000000-0000-0000-0000-000000000002", true)]
    [InlineData("GET", "/api/v1/lookup/employees/00000000-0000-0000-0000-000000000001/team", false)]
    [InlineData("GET", "/api/v1/leave-types/12", true)]
    [InlineData("GET", "/api/v1/leave-types/12/other", false)]
    [InlineData("POST", "/api/v1/leave-types/12", false)]
    [InlineData("PUT", "/api/v1/leave-policies/12", false)]
    [InlineData("POST", "/api/v1/agent-actions", true)]
    [InlineData("POST", "/api/v1/agent-actions/cancel-leave", true)]
    [InlineData("POST", "/api/v1/agent-actions/decision-leave", true)]
    [InlineData("GET", "/api/v1/agent-actions/cancel-leave", false)]
    [InlineData("POST", "/api/v1/agent-actions/cancel-leave/confirm", false)]
    [InlineData("POST", "/api/v1/agent-actions/00000000-0000-0000-0000-000000000001/execution/claim", true)]
    [InlineData("GET", "/api/v1/agent-actions/00000000-0000-0000-0000-000000000001/idempotency", true)]
    [InlineData("GET", "/api/v1/agent-actions/00000000-0000-0000-0000-000000000001/payload", false)]
    [InlineData("POST", "/api/v1/agent-actions/00000000-0000-0000-0000-000000000001/idempotency", false)]
    [InlineData("POST", "/api/v1/agent-actions/confirm-pending", false)]
    [InlineData("POST", "/api/v1/agent-actions/confirm-anything", false)]
    public async Task InvokeAsync_EnforcesTheAgentEndpointAllowlist(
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
            [
                new Claim("token_use", "agent"),
                new Claim(ClaimTypes.NameIdentifier, "00000000-0000-0000-0000-000000000001")
            ],
            authenticationType: "test"));

        await middleware.InvokeAsync(context);

        Assert.Equal(expectedAllowed, nextCalled);
        Assert.Equal(
            expectedAllowed ? StatusCodes.Status200OK : StatusCodes.Status403Forbidden,
            context.Response.StatusCode);
    }
}
