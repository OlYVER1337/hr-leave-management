using HrService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace HrService.Infrastructure.HealthChecks;

/// <summary>
/// Kiểm tra SQL Server bằng một truy vấn kết nối nhẹ, không thực hiện migration hoặc seed.
/// </summary>
public sealed class SqlServerHealthCheck(
    IDbContextFactory<HrDbContext> dbContextFactory) : IHealthCheck
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(3);

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(ProbeTimeout);

        try
        {
            await using var dbContext = await dbContextFactory.CreateDbContextAsync(timeoutSource.Token);
            var canConnect = await dbContext.Database.CanConnectAsync(timeoutSource.Token);

            return canConnect
                ? HealthCheckResult.Healthy("Kết nối SQL Server thành công.")
                : HealthCheckResult.Unhealthy("Không thể kết nối SQL Server.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("Kiểm tra kết nối SQL Server quá thời gian cho phép.", exception);
        }
        catch (Exception exception)
        {
            return HealthCheckResult.Unhealthy("Kiểm tra kết nối SQL Server thất bại.", exception);
        }
    }
}
