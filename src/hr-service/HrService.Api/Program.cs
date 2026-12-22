using HrService.Api.Authorization;
using HrService.Api.HealthChecks;
using HrService.Api.Middleware;
using HrService.Application.Services;
using HrService.Application.Dtos;
using HrService.Infrastructure.Authentication;
using HrService.Infrastructure;
using HrService.Infrastructure.Persistence;
using HrService.Infrastructure.HealthChecks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Security.Claims;
using System.Text;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Default")
    ?? throw new InvalidOperationException("Connection string 'Default' is not configured.");

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks()
    .AddCheck<SqlServerHealthCheck>("sql", tags: ["ready"]);
builder.Services.AddScoped<DepartmentService>();
builder.Services.AddScoped<EmployeeService>();
builder.Services.AddScoped<LeaveCatalogService>();
builder.Services.AddScoped<HrService.Application.Services.LeavePolicyVersionDeletionService>();
builder.Services.AddHttpClient<
    HrService.Application.Abstractions.ILeavePolicyUsageClient,
    HrService.Infrastructure.Clients.LeavePolicyUsageClient>(client =>
{
    var leaveBaseUrl = builder.Configuration["Services:Leave:BaseUrl"]
        ?? throw new InvalidOperationException("Configuration 'Services:Leave:BaseUrl' is required.");
    client.BaseAddress = new Uri(leaveBaseUrl);
    client.Timeout = TimeSpan.FromSeconds(3);
});
builder.Services.AddScoped<AuthenticationService>();
builder.Services.AddScoped<AuthorizationService>();
builder.Services.AddScoped<UserRoleService>();
builder.Services.AddInfrastructure(connectionString, builder.Configuration);

var jwtOptions = builder.Configuration.GetSection(JwtOptions.SectionName).Get<JwtOptions>()
    ?? throw new InvalidOperationException($"Configuration section '{JwtOptions.SectionName}' is required.");
var agentOptions = builder.Configuration.GetSection(AgentOptions.SectionName).Get<AgentOptions>()
    ?? new AgentOptions();
var agentOptionFailures = agentOptions.Validate();
if (agentOptionFailures.Count > 0)
    throw new InvalidOperationException(string.Join(" ", agentOptionFailures));

builder.Services.AddSingleton(agentOptions);
builder.Services.AddScoped<AgentSessionService>();
builder.Services.AddScoped<PendingAgentActionService>();

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPolicyScheme(JwtBearerDefaults.AuthenticationScheme, "HR or agent JWT", options =>
        options.ForwardDefaultSelector = AgentAuthenticationDefaults.SelectScheme)
    .AddJwtBearer(AgentAuthenticationDefaults.HumanScheme, options =>
        ConfigureJwt(options, jwtOptions, jwtOptions.Audience))
    .AddJwtBearer(AgentAuthenticationDefaults.Scheme, options =>
    {
        ConfigureJwt(options, jwtOptions, "agent");
        options.Events = new JwtBearerEvents
        {
            OnTokenValidated = context =>
            {
                if (context.Principal?.FindFirst("token_use")?.Value != "agent")
                    context.Fail("Agent tokens must contain token_use=agent.");
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddPermissionAuthorization();
builder.Services.AddAgentAuthorization();

var app = builder.Build();

await app.Services.GetRequiredService<DatabaseInitializer>().InitializeAsync();

app.UseRouting();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<ExceptionHandlingMiddleware>();
app.UseAuthentication();
app.UseMiddleware<AgentAudienceGateMiddleware>();
app.UseAuthorization();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
      app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint(
            "/openapi/v1.json",
            "HR Service API v1");

        options.RoutePrefix = "swagger";
    });
}

app.MapServiceHealthEndpoints();
app.MapControllers();

app.Run();

static void ConfigureJwt(JwtBearerOptions options, JwtOptions jwtOptions, string audience)
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = jwtOptions.Issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
        ValidateLifetime = true,
        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.Zero
    };
}