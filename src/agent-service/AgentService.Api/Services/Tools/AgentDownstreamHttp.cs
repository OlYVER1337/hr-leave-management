using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AgentService.Application;

namespace AgentService.Api.Services;

public sealed partial class AgentDownstreamClient
{
    private async Task<(T? Value, string? Error)> SendJsonAsync<T>(
        string clientName,
        HttpRequestMessage request,
        CancellationToken cancellationToken,
        Action<HttpResponseMessage>? onSuccess = null)
        where T : class
    {
        try
        {
            if (httpContextAccessor.HttpContext is { } httpContext)
            {
                if (httpContext.Request.Headers.TryGetValue(
                        "X-Correlation-ID",
                        out var correlationIds))
                {
                    request.Headers.Remove("X-Correlation-ID");
                    request.Headers.TryAddWithoutValidation(
                        "X-Correlation-ID",
                        correlationIds.ToString());
                }

                if (httpContext.Request.Headers.TryGetValue("traceparent", out var traceParents))
                {
                    request.Headers.Remove("traceparent");
                    request.Headers.TryAddWithoutValidation("traceparent", traceParents.ToString());
                }
            }

            using var response = await httpClientFactory
                .CreateClient(clientName)
                .SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var requestUri = request.RequestUri;
                var requestPath = requestUri is null
                    ? "(unknown)"
                    : requestUri.IsAbsoluteUri
                        ? requestUri.AbsolutePath
                        : requestUri.OriginalString.Split('?', 2)[0];

                logger.LogWarning(
                    "Agent downstream request failed: client={ClientName}, method={Method}, path={Path}, status={StatusCode}.",
                    clientName,
                    request.Method.Method,
                    requestPath,
                    (int)response.StatusCode);

                var body = await response.Content.ReadAsStringAsync(cancellationToken);
                var problemCode = ReadProblemCode(body);
                var errorCode = AgentErrorMapper.MapDownstreamErrorCode(response.StatusCode, problemCode);
                return (null, AgentToolEnvelope.Error(
                    errorCode,
                    AgentErrorMapper.GetToolErrorMessage(errorCode),
                    AgentToolEnvelope.IsRetryableCode(errorCode)));
            }

            onSuccess?.Invoke(response);
            var value = await response.Content.ReadFromJsonAsync<T>(AgentHttpRequest.JsonOptions, cancellationToken);
            return value is null
                ? (null, AgentToolEnvelope.Error("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ."))
                : (value, null);
        }
        catch (HttpRequestException exception)
        {
            logger.LogWarning(
                "Downstream service {ClientName} is unavailable; exceptionType={ExceptionType}.",
                clientName,
                exception.GetType().Name);
            return (null, AgentToolEnvelope.Error(
                "downstream_unavailable",
                "Dịch vụ cần thiết hiện không khả dụng.",
                true));
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Downstream service {ClientName} timed out; exceptionType={ExceptionType}.",
                clientName,
                exception.GetType().Name);
            return (null, AgentToolEnvelope.Error(
                "downstream_timeout",
                "Dịch vụ cần thiết phản hồi quá thời gian.",
                true));
        }
        catch (JsonException exception)
        {
            logger.LogWarning(exception, "Downstream service {ClientName} returned invalid JSON.", clientName);
            return (null, AgentToolEnvelope.Error("invalid_response", "Dịch vụ trả về dữ liệu không hợp lệ."));
        }
    }

    private bool TryGetAuthorization(out string authorization)
    {
        authorization = httpContextAccessor.HttpContext?.Request.Headers.Authorization.ToString() ?? string.Empty;
        return AuthenticationHeaderValue.TryParse(authorization, out var header) &&
               string.Equals(header.Scheme, "Bearer", StringComparison.OrdinalIgnoreCase);
    }

    private string GetPermissionScope(string permissionCode)
    {
        var permissionJson = httpContextAccessor.HttpContext?.User.FindFirst("perm")?.Value;
        if (string.IsNullOrWhiteSpace(permissionJson))
            return "Unknown";

        try
        {
            using var document = JsonDocument.Parse(permissionJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
                return "Unknown";

            var scopes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var grant in document.RootElement.EnumerateArray())
            {
                if (grant.ValueKind != JsonValueKind.Object ||
                    !grant.TryGetProperty("p", out var code) ||
                    code.ValueKind != JsonValueKind.String ||
                    !string.Equals(code.GetString(), permissionCode, StringComparison.OrdinalIgnoreCase) ||
                    !grant.TryGetProperty("s", out var scopeValues) ||
                    scopeValues.ValueKind != JsonValueKind.Array)
                    continue;

                foreach (var scope in scopeValues.EnumerateArray())
                {
                    if (scope.ValueKind == JsonValueKind.String &&
                        !string.IsNullOrWhiteSpace(scope.GetString()))
                        scopes.Add(scope.GetString()!);
                }
            }

            if (scopes.Contains("All")) return "All";
            if (scopes.Contains("Team")) return "Team";
            if (scopes.Contains("Self")) return "Self";
            return "None";
        }
        catch (JsonException)
        {
            return "Unknown";
        }
    }

    private static string? ReadProblemCode(string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            foreach (var propertyName in new[] { "code", "title" })
            {
                if (AgentToolResultParser.TryGetPropertyIgnoreCase(document.RootElement, propertyName, out var value) &&
                    value.ValueKind == JsonValueKind.String &&
                    !string.IsNullOrWhiteSpace(value.GetString()))
                    return value.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static string ReadErrorMessage(string error, string fallback)
    {
        try
        {
            using var document = JsonDocument.Parse(error);
            return document.RootElement.TryGetProperty("message", out var message) &&
                   message.ValueKind == JsonValueKind.String &&
                   !string.IsNullOrWhiteSpace(message.GetString())
                ? message.GetString()!
                : fallback;
        }
        catch (JsonException)
        {
            return fallback;
        }
    }

    private static string Error(string code, string message) =>
        AgentToolEnvelope.Error(
            code,
            message,
            AgentToolEnvelope.IsRetryableCode(code));
}
