using LeaveService.Application.Abstractions;
using LeaveService.Infrastructure.Clients;
using LeaveService.Infrastructure.HealthChecks;
using LeaveService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LeaveService.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddLeaveInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Default")
            ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");
        var hrServiceUrl = configuration["Services:Hr"]
            ?? throw new InvalidOperationException("Configuration 'Services:Hr' is required.");

        services.AddDbContextFactory<LeaveDbContext>(options => options.UseSqlServer(connectionString));
        services.AddScoped<ILeaveRequestRepository, LeaveRequestRepository>();
        services.AddScoped<HrCallMetrics>();
        services.AddHttpClient<ILeaveHrClient, HrServiceClient>(client =>
        {
            client.BaseAddress = new Uri(hrServiceUrl);
            client.Timeout = TimeSpan.FromSeconds(5);
        });
        services.AddHttpClient(HrServiceHealthCheck.HttpClientName, client =>
        {
            client.BaseAddress = new Uri(hrServiceUrl);
            client.Timeout = TimeSpan.FromSeconds(2);
        });
        services.AddSingleton(TimeProvider.System);
        return services;
    }
}
