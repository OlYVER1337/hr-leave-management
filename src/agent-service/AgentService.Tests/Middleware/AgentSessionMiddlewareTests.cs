using System.Net;
using System.Security.Claims;
using AgentService.Api.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentService.Tests;

public sealed class AgentSessionMiddlewareTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task InvokeAsync_RejectsRevokedOrUnauthorizedAgentSession(
        HttpStatusCode hrStatusCode)
    {
        using var httpClient = new HttpClient(new FixedResponseHandler(hrStatusCode))
        {
            BaseAddress = new Uri("http://hr-service")
        };
        var middleware = new AgentSessionMiddleware(
            _ => Task.CompletedTask,
            new FixedHttpClientFactory(httpClient),
            NullLogger<AgentSessionMiddleware>.Instance);
        var context = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("token_use", "agent")],
                authenticationType: "test"))
        };
        context.Request.Headers.Authorization = "Bearer agent-access-token";
        context.Response.Body = new MemoryStream();

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status401Unauthorized, context.Response.StatusCode);
        Assert.Contains("expired, revoked", await ReadBodyAsync(context));
    }

    private static async Task<string> ReadBodyAsync(HttpContext context)
    {
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return await reader.ReadToEndAsync();
    }

    private sealed class FixedHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class FixedResponseHandler(HttpStatusCode statusCode) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(statusCode));
    }
}
