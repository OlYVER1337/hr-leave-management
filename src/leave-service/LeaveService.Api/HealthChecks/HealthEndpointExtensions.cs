using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Routing;

namespace LeaveService.Api.HealthChecks;

/// <summary>
/// Map các endpoint health dùng chung cho container orchestrator và probe vận hành.
/// </summary>
public static class HealthEndpointExtensions
{
    public static IEndpointRouteBuilder MapServiceHealthEndpoints(this IEndpointRouteBuilder endpoints)
    {
        // Liveness không chạy bất kỳ dependency check nào.
        endpoints.MapHealthChecks("/health/live", new HealthCheckOptions
        {
            Predicate = _ => false
        });

        // Readiness chỉ tổng hợp các check có tag "ready".
        endpoints.MapHealthChecks("/health/ready", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready")
        });

        // Giữ route cũ với semantics readiness để không phá client hiện hữu.
        endpoints.MapHealthChecks("/health", new HealthCheckOptions
        {
            Predicate = check => check.Tags.Contains("ready")
        });

        return endpoints;
    }
}
