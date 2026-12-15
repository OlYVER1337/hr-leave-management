using System.Text.Json;

namespace AgentService.Api.Services;

internal static class AgentToolEnvelope
{
    internal static string Error(string code, string message, bool retryable = false) =>
        Serialize("error", code, message, retryable);

    internal static string Serialize(
        string status,
        string code,
        string message,
        bool retryable,
        IReadOnlyDictionary<string, object?>? extra = null)
    {
        var payload = new Dictionary<string, object?>
        {
            ["status"] = status,
            ["code"] = code,
            ["message"] = message,
            ["retryable"] = retryable
        };

        if (extra is not null)
        {
            foreach (var item in extra)
                payload[item.Key] = item.Value;
        }

        return JsonSerializer.Serialize(payload, AgentHttpRequest.JsonOptions);
    }

    internal static bool IsRetryableCode(string code) =>
        code is "downstream_unavailable"
            or "downstream_timeout"
            or "downstream_rate_limited"
            or "downstream_upstream_error";
}
