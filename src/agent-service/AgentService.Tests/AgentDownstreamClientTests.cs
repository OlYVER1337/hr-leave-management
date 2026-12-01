using System.Net;
using System.Text;
using System.Text.Json;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace AgentService.Tests;

public sealed class AgentDownstreamClientTests
{
    [Fact]
    public async Task GetMyBalancesAsync_UsesCurrentVietnameseYearWhenYearIsOmitted()
    {
        var handler = new RecordingHandler();
        using var httpClient = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://leave.test")
        };
        var accessor = new HttpContextAccessor
        {
            HttpContext = new DefaultHttpContext()
        };
        accessor.HttpContext.Request.Headers.Authorization = "Bearer test-agent-token";
        var factory = new RecordingHttpClientFactory(httpClient);
        var service = new AgentDownstreamClient(
            accessor,
            factory,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 17, 0, 0, TimeSpan.Zero)),
            NullLogger<AgentDownstreamClient>.Instance);

        var result = await service.GetMyBalancesAsync(null, CancellationToken.None);

        Assert.Equal("/api/v1/leave-balances/mine?year=2026", handler.RequestUri?.PathAndQuery);
        using var json = JsonDocument.Parse(result);
        Assert.Equal(2026, json.RootElement.GetProperty("year").GetInt32());
        var balances = json.RootElement.GetProperty("balances");
        Assert.Single(balances.EnumerateArray());
        Assert.Equal(2026, balances[0].GetProperty("year").GetInt32());
    }

    private sealed class RecordingHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class RecordingHandler : HttpMessageHandler
    {
        public Uri? RequestUri { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestUri = request.RequestUri;
            const string responseJson =
                """[{"leaveTypeId":1,"year":2026,"entitled":12,"used":0,"pending":0,"available":12},{"leaveTypeId":1,"year":2023,"entitled":10,"used":0,"pending":0,"available":10}]""";
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseJson, Encoding.UTF8, "application/json")
            });
        }
    }

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
