using System.IdentityModel.Tokens.Jwt;
using Microsoft.IdentityModel.Tokens;

namespace LeaveService.Api.Authorization;

public static class AgentTokenAuthentication
{
    public const string HumanScheme = "HumanBearer";
    public const string AgentScheme = "AgentBearer";

    public static string SelectScheme(HttpContext context)
    {
        var value = context.Request.Headers.Authorization.ToString();
        if (!value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return HumanScheme;

        var token = value["Bearer ".Length..].Trim();
        var handler = new JwtSecurityTokenHandler();
        if (!handler.CanReadToken(token))
            return HumanScheme;

        try
        {
            return handler.ReadJwtToken(token).Audiences.Contains("agent", StringComparer.Ordinal)
                ? AgentScheme
                : HumanScheme;
        }
        catch (Exception exception) when (
            exception is ArgumentException or SecurityTokenException)
        {
            return HumanScheme;
        }
    }
}
