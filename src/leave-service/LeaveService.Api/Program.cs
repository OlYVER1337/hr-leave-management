using System.Security.Claims;
using System.Text;
using LeaveService.Api.Authorization;
using LeaveService.Api.HealthChecks;
using LeaveService.Api.Middleware;
using LeaveService.Application.Services;
using LeaveService.Infrastructure;
using LeaveService.Infrastructure.Persistence;
using LeaveService.Infrastructure.HealthChecks;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;

var builder = WebApplication.CreateBuilder(args);

var issuer = builder.Configuration["Jwt:Issuer"]
    ?? throw new InvalidOperationException("Configuration 'Jwt:Issuer' is required.");
var audience = builder.Configuration["Jwt:Audience"]
    ?? throw new InvalidOperationException("Configuration 'Jwt:Audience' is required.");
var signingKey = builder.Configuration["Jwt:SigningKey"]
    ?? throw new InvalidOperationException("Configuration 'Jwt:SigningKey' is required.");
if (Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException("Configuration 'Jwt:SigningKey' must contain at least 32 bytes.");
}

builder.Services.AddControllers();
builder.Services.AddOpenApi();
builder.Services.AddHealthChecks()
    .AddCheck<SqlServerHealthCheck>("sql", tags: ["ready"])
    .AddCheck<HrServiceHealthCheck>("hr-service", tags: ["ready"]);
builder.Services.AddScoped<LeaveRequestService>();
builder.Services.AddScoped<LeaveBalanceService>();
builder.Services.AddLeaveInfrastructure(builder.Configuration);

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddPolicyScheme(JwtBearerDefaults.AuthenticationScheme, "HR or agent JWT", options =>
        options.ForwardDefaultSelector = AgentTokenAuthentication.SelectScheme)
    .AddJwtBearer(AgentTokenAuthentication.HumanScheme, options =>
    {
        ConfigureJwt(options, issuer, audience, signingKey);
    })
    .AddJwtBearer(AgentTokenAuthentication.AgentScheme, options =>
    {
        ConfigureJwt(options, issuer, "agent", signingKey);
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
builder.Services.AddAgentAuthorization();
builder.Services.AddLeavePermissionAuthorization();
builder.Services.AddHttpClient("AgentSessionValidation", client =>
{
    var hrServiceUrl = builder.Configuration["Services:Hr"]
        ?? throw new InvalidOperationException("Configuration 'Services:Hr' is required.");
    client.BaseAddress = new Uri(hrServiceUrl);
    client.Timeout = TimeSpan.FromSeconds(3);
});

var app = builder.Build();

await using (var scope = app.Services.CreateAsyncScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<LeaveDbContext>();
    await dbContext.Database.MigrateAsync();
}

app.UseRouting();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMiddleware<HrCallMetricsMiddleware>();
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
            "Leave Service API v1");

        options.RoutePrefix = "swagger";
    });
}

app.MapServiceHealthEndpoints();
app.MapControllers();

app.Run();

static void ConfigureJwt(
    JwtBearerOptions options,
    string issuer,
    string audience,
    string signingKey)
{
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuer = true,
        ValidIssuer = issuer,
        ValidateAudience = true,
        ValidAudience = audience,
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ValidateLifetime = true,
        RoleClaimType = ClaimTypes.Role,
        ClockSkew = TimeSpan.Zero
    };
}
