using System.Security.Claims;
using System.Text;
using AgentService.Api;
using AgentService.Api.Middleware;
using AgentService.Api.Services;
using AgentService.Application;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.AI;
using ModelContextProtocol.AspNetCore;
using ModelContextProtocol.Server;
using OllamaSharp;

var builder = WebApplication.CreateBuilder(args);

var issuer = RequiredConfiguration(builder.Configuration, "Jwt:Issuer");
var signingKey = RequiredConfiguration(builder.Configuration, "Jwt:SigningKey");
if (Encoding.UTF8.GetByteCount(signingKey) < 32)
{
    throw new InvalidOperationException("Configuration 'Jwt:SigningKey' must contain at least 32 bytes.");
}

var hrServiceUrl = new Uri(RequiredConfiguration(builder.Configuration, "Services:Hr"));
var leaveServiceUrl = new Uri(RequiredConfiguration(builder.Configuration, "Services:Leave"));
var ollamaBaseUrl = new Uri(RequiredConfiguration(builder.Configuration, "Ollama:BaseUrl"));
var ollamaModel = RequiredConfiguration(builder.Configuration, "Ollama:Model");
var mcpEndpoint = new Uri(RequiredConfiguration(builder.Configuration, "Agent:McpEndpoint"));
var webOrigin = RequiredConfiguration(builder.Configuration, "Web:Origin");
var agentOptions = builder.Configuration.GetSection(AgentHostOptions.SectionName).Get<AgentHostOptions>()
    ?? new AgentHostOptions();
if (agentOptions.MaxIterations is < 1 or > 20)
{
    throw new InvalidOperationException("Configuration 'Agent:MaxIterations' must be between 1 and 20.");
}

builder.Services.AddHttpContextAccessor();
builder.Services.AddCors(options => options.AddDefaultPolicy(policy =>
    policy.WithOrigins(webOrigin)
        .WithMethods("GET", "POST", "OPTIONS")
        .WithHeaders("Authorization", "Content-Type", "Idempotency-Key")));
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
builder.Services.AddSingleton(agentOptions);
builder.Services.AddSingleton<TimeProvider>(TimeProvider.System);
builder.Services.AddSingleton(_ => new HttpClient
{
    BaseAddress = ollamaBaseUrl,
    Timeout = TimeSpan.FromMinutes(4)
});
builder.Services.AddSingleton<IChatClient>(serviceProvider =>
    new OllamaApiClient(
        serviceProvider.GetRequiredService<HttpClient>(),
        ollamaModel));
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
builder.Services.AddScoped<AgentDownstreamClient>();
builder.Services.AddScoped<IAgentLeaveRequestOrchestrator, AgentLeaveRequestOrchestrator>();
builder.Services.AddScoped<ILeaveRequestOrchestrator, LeaveRequestOrchestrator>();
builder.Services.AddScoped<AgentExecutionService>();
builder.Services.AddSingleton<IAgentMcpSessionFactory>(serviceProvider =>
    new McpAgentSessionFactory(
        mcpEndpoint,
        serviceProvider.GetRequiredService<ILoggerFactory>()));
builder.Services.AddScoped<AgentChatLoop>();
builder.Services.AddMcpServer()
    .WithHttpTransport(options => options.SessionMode = HttpServerSessionMode.Stateless)
    .WithTools<LeaveAgentTools>();

var app = builder.Build();

app.UseCors();
app.UseAuthentication();
app.UseMiddleware<AgentSessionMiddleware>();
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
            detail: exception.Message);
    }
    catch (HttpRequestException exception)
    {
        logger.LogWarning(exception, "The configured LLM provider is unavailable.");
        return Results.Problem(
            statusCode: StatusCodes.Status503ServiceUnavailable,
            title: "llm_unavailable",
            detail: "Mô hình ngôn ngữ hiện không khả dụng.");
    }
    catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
    {
        logger.LogWarning(exception, "The configured LLM provider timed out.");
        return Results.Problem(
            statusCode: StatusCodes.Status504GatewayTimeout,
            title: "llm_timeout",
            detail: "Mô hình ngôn ngữ phản hồi quá thời gian.");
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
