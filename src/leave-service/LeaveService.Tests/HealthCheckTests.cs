using LeaveService.Api.HealthChecks;
using LeaveService.Infrastructure.HealthChecks;
using LeaveService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using System.Net;
using Xunit;

namespace LeaveService.Tests;

public sealed class HealthCheckTests
{
    // Database InMemory xác minh nhánh healthy mà không cần SQL Server bên ngoài.
    [Fact]
    public async Task SqlServerHealthCheck_ReturnsHealthyWhenDatabaseCanConnect()
    {
        var options = new DbContextOptionsBuilder<LeaveDbContext>()
            .UseInMemoryDatabase($"leave-health-{Guid.NewGuid():N}")
            .Options;
        var healthCheck = new SqlServerHealthCheck(new TestDbContextFactory(options));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    // Lỗi tạo DbContext/kết nối phải được chuyển thành Unhealthy.
    [Fact]
    public async Task SqlServerHealthCheck_ReturnsUnhealthyWhenDatabaseProbeFails()
    {
        var healthCheck = new SqlServerHealthCheck(new FailingDbContextFactory());

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("SQL Server", result.Description);
    }

    // HR readiness HTTP 200 được coi là healthy.
    [Fact]
    public async Task HrServiceHealthCheck_ReturnsHealthyWhenHrIsReady()
    {
        var client = CreateHttpClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.OK)));
        var healthCheck = new HrServiceHealthCheck(new TestHttpClientFactory(client));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    // HR readiness trả 503 phải làm Leave readiness unhealthy.
    [Fact]
    public async Task HrServiceHealthCheck_ReturnsUnhealthyWhenHrIsNotReady()
    {
        var client = CreateHttpClient(_ => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        var healthCheck = new HrServiceHealthCheck(new TestHttpClientFactory(client));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("503", result.Description);
    }

    // HR không truy cập được phải làm Leave readiness unhealthy.
    [Fact]
    public async Task HrServiceHealthCheck_ReturnsUnhealthyWhenHrConnectionFails()
    {
        var client = CreateHttpClient(_ =>
            Task.FromException<HttpResponseMessage>(new HttpRequestException("Connection refused.")));
        var healthCheck = new HrServiceHealthCheck(new TestHttpClientFactory(client));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
    }

    // Liveness không phụ thuộc SQL/HR; /health cũ tiếp tục là alias readiness.
    [Fact]
    public async Task HealthEndpoints_SeparateLivenessFromReadinessAndKeepLegacyAlias()
    {
        using var host = await CreateHealthHostAsync();
        using var client = host.GetTestClient();

        var liveness = await client.GetAsync("/health/live");
        var readiness = await client.GetAsync("/health/ready");
        var legacyHealth = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, liveness.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, readiness.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, legacyHealth.StatusCode);
    }

    private static HttpClient CreateHttpClient(
        Func<CancellationToken, Task<HttpResponseMessage>> sendAsync) =>
        new(new StubHttpMessageHandler(sendAsync))
        {
            BaseAddress = new Uri("http://hr-service")
        };

    private static async Task<IHost> CreateHealthHostAsync()
    {
        var host = new HostBuilder()
            .ConfigureWebHost(webHost =>
            {
                webHost.UseTestServer();
                webHost.ConfigureServices(services =>
                {
                    // TestServer dùng endpoint routing như ứng dụng thật.
                    services.AddRouting();
                    services.AddHealthChecks()
                        .AddCheck(
                            "sql",
                            () => HealthCheckResult.Healthy(),
                            tags: ["ready"])
                        .AddCheck(
                            "hr-service",
                            () => HealthCheckResult.Unhealthy("HR unavailable"),
                            tags: ["ready"]);
                });
                webHost.Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapServiceHealthEndpoints());
                });
            });

        var builtHost = host.Build();
        await builtHost.StartAsync();
        return builtHost;
    }

    private sealed class TestDbContextFactory(DbContextOptions<LeaveDbContext> options)
        : IDbContextFactory<LeaveDbContext>
    {
        public LeaveDbContext CreateDbContext() => new(options);

        public Task<LeaveDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new LeaveDbContext(options));
        }
    }

    private sealed class FailingDbContextFactory : IDbContextFactory<LeaveDbContext>
    {
        public LeaveDbContext CreateDbContext() =>
            throw new InvalidOperationException("SQL Server is unavailable.");

        public Task<LeaveDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<LeaveDbContext>(
                new InvalidOperationException("SQL Server is unavailable."));
    }

    private sealed class TestHttpClientFactory(HttpClient client) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => client;
    }

    private sealed class StubHttpMessageHandler(
        Func<CancellationToken, Task<HttpResponseMessage>> sendAsync) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            sendAsync(cancellationToken);
    }
}
