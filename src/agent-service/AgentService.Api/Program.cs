using System.Security.Claims;
using System.Text;
using AgentService.Api.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using AgentService.Api;
using AgentService.Api.Middleware;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;
using Google.GenAI;
using Google.GenAI.Types;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);

var issuer = RequiredConfiguration(builder.Configuration, "Jwt:Issuer");
var signingKey = RequiredConfiguration(builder.Configuration, "Jwt:SigningKey");
if (Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException("Configuration 'Jwt:SigningKey' must contain at least 32 bytes.");
}

var hrServiceUrl = new Uri(RequiredConfiguration(builder.Configuration, "Services:Hr"));
var leaveServiceUrl = new Uri(RequiredConfiguration(builder.Configuration, "Services:Leave"));
var geminiApiKey = RequiredConfiguration(builder.Configuration, "Gemini:ApiKey");
var geminiModel = RequiredConfiguration(builder.Configuration, "Gemini:Model");
var mcpEndpoint = new Uri(RequiredConfiguration(builder.Configuration, "Agent:McpEndpoint"));
var webOrigin = RequiredConfiguration(builder.Configuration, "Web:Origin");
var agentOptions = builder.Configuration.GetSection(AgentHostOptions.SectionName).Get<AgentHostOptions>()
    ?? new AgentHostOptions();
if (agentOptions.MaxIterations is < 1 or > 20)
{
    throw new InvalidOperationException("Configuration 'Agent:MaxIterations' must be between 1 and 20.");
}

if (!float.IsFinite(agentOptions.Temperature) ||
    agentOptions.Temperature is < 0f or > 2f)
{
    throw new InvalidOperationException("Configuration 'Agent:Temperature' must be between 0 and 2.");
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddMemoryCache();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(webOrigin)
        .WithMethods("GET", "POST", "OPTIONS")
        .WithHeaders("Authorization", "Content-Type", "Idempotency-Key", "X-Correlation-ID")));
builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidIssuer = issuer,
            ValidateAudience = true,
            ValidAudience = "agent",
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
            ValidateLifetime = true,
            RoleClaimType = ClaimTypes.Role,
            ClockSkew = TimeSpan.Zero
        };
    });
builder.Services.AddAuthorization();
var redisConnectionString = builder.Configuration["Redis:ConnectionString"];
if (!string.IsNullOrWhiteSpace(redisConnectionString))
{
    builder.Services.AddSingleton<IConnectionMultiplexer>(
        _ => ConnectionMultiplexer.Connect(redisConnectionString));
    builder.Services.AddSingleton<IAgentChatRateLimitStore, RedisAgentChatRateLimitStore>();
}
else
{
    builder.Services.AddSingleton<IAgentChatRateLimitStore, InMemoryAgentChatRateLimitStore>();
}
builder.Services.AddSingleton(agentOptions);
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
// Dùng Gemini API qua adapter IChatClient để giữ nguyên AgentChatLoop và MCP tools.
builder.Services.AddSingleton(_ => new Client(
    apiKey: geminiApiKey,
    httpOptions: new HttpOptions
    {
        // Retry do Agent quản lý; tắt retry mặc định của SDK để giới hạn tổng số lần thử.
        RetryOptions = new HttpRetryOptions { Attempts = 1 }
    }));
builder.Services.AddSingleton<IChatClient>(serviceProvider =>
    serviceProvider.GetRequiredService<Client>().AsIChatClient(geminiModel));
builder.Services.AddHttpClient(AgentHttpClients.Hr, client =>
{
    client.BaseAddress = hrServiceUrl;
    client.Timeout = TimeSpan.FromSeconds(5);
});
builder.Services.AddHttpClient(AgentHttpClients.Leave, client =>
{
    client.BaseAddress = leaveServiceUrl;
    client.Timeout = TimeSpan.FromSeconds(15);
});
builder.Services.AddHttpClient(AgentHttpClients.Mcp, client =>
{
    client.BaseAddress = mcpEndpoint;
    client.Timeout = TimeSpan.FromSeconds(30);
});
builder.Services.AddScoped<AgentDownstreamClient>();
builder.Services.AddScoped<AgentExecutionService>();
builder.Services.AddSingleton<IAgentMcpSessionFactory>(serviceProvider =>
    new McpAgentSessionFactory(
        mcpEndpoint,
        serviceProvider.GetRequiredService<IHttpClientFactory>(),
        serviceProvider.GetRequiredService<IMemoryCache>(),
        serviceProvider.GetRequiredService<ILoggerFactory>()));
builder.Services.AddSingleton<AgentPromptBuilder>();
builder.Services.AddScoped<AgentToolResultRouter>();
builder.Services.AddScoped<AgentChatLoop>();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<LeaveAgentTools>();

var app = builder.Build();

app.UseRouting();
app.UseCors();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseAuthentication();
app.UseMiddleware<AgentSessionMiddleware>();
app.UseMiddleware<AgentChatRateLimitMiddleware>();
app.UseAuthorization();

app.MapGet("/health/ready", () => Results.Ok(new { status = "ready" }));
app.MapPost("/api/v1/agent/chat", async (
    AgentChatRequest request,
    HttpContext context,
    AgentChatLoop chatLoop,
    ILogger<Program> logger,
    CancellationToken cancellationToken) =>
{
    if (!AgentChatRequestValidator.TryValidate(request, out var validationError))
    {
        return Results.BadRequest(new { error = "invalid_request", message = validationError });
    }

    try
    {
        var result = await chatLoop.RunAsync(
            request,
            context.Request.Headers.Authorization.ToString(),
            cancellationToken);
        return Results.Ok(result);
    }
    catch (AgentChatLoopException exception)
    {
        return Results.Problem(
            statusCode: exception.StatusCode,
            title: exception.Code,
            detail: exception.Message,
            extensions: exception.ReferenceId is null
                ? null
                : new Dictionary<string, object?> { ["referenceId"] = exception.ReferenceId });
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
    {
        throw;
    }
    catch (Exception exception)
    {
        var mappedException = AgentErrorMapper.MapProviderFailure(exception, logger);
        return Results.Problem(
            statusCode: mappedException.StatusCode,
            title: mappedException.Code,
            detail: mappedException.Message,
            extensions: mappedException.ReferenceId is null
                ? null
                : new Dictionary<string, object?> { ["referenceId"] = mappedException.ReferenceId });
    }
}).RequireAuthorization();

app.MapPost("/api/v1/agent-actions/{id:guid}/execute", async (
    Guid id,
    HttpContext context,
    AgentExecutionService executionService,
    CancellationToken cancellationToken) =>
{
    var result = await executionService.ExecuteAsync(
        id,
        context.Request.Headers.Authorization.ToString(),
        cancellationToken);
    return result.StatusCode == StatusCodes.Status200OK
        ? Results.Ok(result.Response)
        : Results.Problem(
            statusCode: result.StatusCode,
            title: result.ErrorCode,
            detail: result.Message);
}).RequireAuthorization();

app.MapMcp("/mcp").RequireAuthorization();

app.Run();

static string RequiredConfiguration(IConfiguration configuration, string key) =>
    configuration[key] is { Length: > 0 } value
        ? value
        : throw new InvalidOperationException($"Configuration '{key}' is required.");

public partial class Program;
