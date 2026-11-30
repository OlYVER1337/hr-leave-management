using HrService.Api.HealthChecks;
using HrService.Infrastructure.HealthChecks;
using HrService.Infrastructure.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using System.Net;
using Xunit;

namespace HrService.Tests;

public sealed class HealthCheckTests
{
    // Database InMemory kiểm tra nhánh healthy mà không cần một SQL Server bên ngoài.
    [Fact]
    public async Task SqlServerHealthCheck_ReturnsHealthyWhenDatabaseCanConnect()
    {
        var options = new DbContextOptionsBuilder<HrDbContext>()
            .UseInMemoryDatabase($"hr-health-{Guid.NewGuid():N}")
            .Options;
        var healthCheck = new SqlServerHealthCheck(new TestDbContextFactory(options));

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
    }

    // Lỗi tạo DbContext/kết nối phải được chuyển thành Unhealthy, không làm văng endpoint.
    [Fact]
    public async Task SqlServerHealthCheck_ReturnsUnhealthyWhenDatabaseProbeFails()
    {
        var healthCheck = new SqlServerHealthCheck(new FailingDbContextFactory());

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Contains("SQL Server", result.Description);
    }

    // Cancellation do host yêu cầu phải được giữ nguyên, không bị biến thành kết quả unhealthy.
    [Fact]
    public async Task SqlServerHealthCheck_PropagatesCallerCancellation()
    {
        var options = new DbContextOptionsBuilder<HrDbContext>()
            .UseInMemoryDatabase($"hr-health-cancel-{Guid.NewGuid():N}")
            .Options;
        var healthCheck = new SqlServerHealthCheck(new TestDbContextFactory(options));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            healthCheck.CheckHealthAsync(new HealthCheckContext(), cancellation.Token));
    }

    // Liveness vẫn healthy khi SQL readiness thất bại; /health cũ tiếp tục là alias readiness.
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

    [Fact]
    public async Task HealthEndpoints_IgnoreOptionalDependencyFailures()
    {
        using var host = await CreateHealthHostAsync(sqlAvailable: true);
        using var client = host.GetTestClient();

        var readiness = await client.GetAsync("/health/ready");

        Assert.Equal(HttpStatusCode.OK, readiness.StatusCode);
    }

    private static async Task<IHost> CreateHealthHostAsync(bool sqlAvailable = false)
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
                            () => sqlAvailable
                                ? HealthCheckResult.Healthy()
                                : HealthCheckResult.Unhealthy("SQL unavailable"),
                            tags: ["ready"])
                        // Redis là cache tùy chọn: lỗi cache không được làm readiness thất bại.
                        .AddCheck(
                            "redis",
                            () => HealthCheckResult.Unhealthy("Redis unavailable"),
                            tags: ["optional"]);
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

    private sealed class TestDbContextFactory(DbContextOptions<HrDbContext> options)
        : IDbContextFactory<HrDbContext>
    {
        public HrDbContext CreateDbContext() => new(options);

        public Task<HrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HrDbContext(options));
        }
    }

    private sealed class FailingDbContextFactory : IDbContextFactory<HrDbContext>
    {
        public HrDbContext CreateDbContext() =>
            throw new InvalidOperationException("SQL Server is unavailable.");

        public Task<HrDbContext> CreateDbContextAsync(CancellationToken cancellationToken = default) =>
            Task.FromException<HrDbContext>(
                new InvalidOperationException("SQL Server is unavailable."));
    }
}
