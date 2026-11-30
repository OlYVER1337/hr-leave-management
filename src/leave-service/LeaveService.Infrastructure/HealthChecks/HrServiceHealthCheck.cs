using System.Net;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LeaveService.Infrastructure.HealthChecks;

/// <summary>
/// Kiểm tra HR Service qua endpoint readiness; không gọi API nghiệp vụ hoặc endpoint cần xác thực.
/// </summary>
public sealed class HrServiceHealthCheck(IHttpClientFactory httpClientFactory) : IHealthCheck
{
    public const string HttpClientName = "HrReadiness";
    private const string ReadinessPath = "/health/ready";

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        try
        {
            using var client = httpClientFactory.CreateClient(HttpClientName);
            using var response = await client.GetAsync(
                ReadinessPath,
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken);

            return response.IsSuccessStatusCode
                ? HealthCheckResult.Healthy("HR Service đang sẵn sàng.")
                : HealthCheckResult.Unhealthy(
                    $"HR Service chưa sẵn sàng (HTTP {(int)response.StatusCode}).");
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("Kiểm tra HR Service quá thời gian cho phép.", exception);
        }
        catch (HttpRequestException exception)
        {
            return HealthCheckResult.Unhealthy("Không thể kết nối HR Service.", exception);
        }
    }
}
