using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace AgentService.Api.Services;

internal static class AgentHttpRequest
{
    internal static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal static HttpRequestMessage Create(
        HttpMethod method,
        string path,
        string authorization,
        object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
        if (body is not null)
            request.Content = JsonContent.Create(body, options: JsonOptions);

        return request;
    }
}
