using System.Security.Claims;
using HrService.Api.Authorization;

namespace HrService.Api.Middleware;

public sealed class AgentAudienceGateMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        if (context.User.FindFirst("token_use")?.Value == "agent" &&
            !IsAllowed(context.Request.Method, context.Request.Path, context.User))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            await context.Response.WriteAsJsonAsync(new
            {
                title = "Agent token is not allowed for this endpoint.",
                status = StatusCodes.Status403Forbidden
            }, context.RequestAborted);
            return;
        }

        await next(context);
    }

    private static bool IsLeaveTeamScopePath(PathString path)
    {
        if (!path.StartsWithSegments("/api/v1/leave-scope/managers", out var remainder))
            return false;

        var segments = remainder.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments is { Length: 2 } &&
               Guid.TryParse(segments[0], out var managerId) &&
               managerId != Guid.Empty &&
               string.Equals(segments[1], "employee-ids", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAllowed(string method, PathString path, ClaimsPrincipal user)
    {
        if (HttpMethods.IsGet(method) && path == "/api/v1/agent-sessions/current")
            return true;
        if (HttpMethods.IsGet(method) &&
            (path == "/api/v1/employees" ||
             path == "/api/v1/employees/overview" ||
             path == "/api/v1/employees/department-summary"))
            return true;
        if (HttpMethods.IsGet(method) && path == "/api/v1/holidays")
            return true;
        if (HttpMethods.IsGet(method) && path == "/api/v1/leave-catalog")
            return true;
        if (HttpMethods.IsGet(method) && path == "/api/v1/leave-types")
            return true;
        if (HttpMethods.IsGet(method) && path == "/api/v1/leave-policies")
            return true;
        if (HttpMethods.IsPost(method) && path == "/api/v1/lookup/employees/batch")
            return true;
        if (HttpMethods.IsGet(method) &&
            path.StartsWithSegments("/api/v1/lookup/employees", out var employeeRemainder) &&
            Guid.TryParse(employeeRemainder.Value?.Trim('/'), out var targetEmployeeId) &&
            targetEmployeeId != Guid.Empty)
        {
            return true;
        }
        if (HttpMethods.IsGet(method) &&
            path.StartsWithSegments("/api/v1/leave-types", out var leaveTypeRemainder) &&
            int.TryParse(
                leaveTypeRemainder.Value?.Trim('/'),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var leaveTypeId) &&
            leaveTypeId > 0)
        {
            return true;
        }
        if (HttpMethods.IsGet(method) && IsLeaveTeamScopePath(path))
            return true;
        if (HttpMethods.IsPost(method) &&
            (path == "/api/v1/agent-actions" ||
             path == "/api/v1/agent-actions/cancel-leave" ||
             path == "/api/v1/agent-actions/decision-leave"))
            return true;

        if (!path.StartsWithSegments("/api/v1/agent-actions", out var remainder))
            return false;

        var segments = remainder.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments is null || segments.Length < 2 || !Guid.TryParse(segments[0], out _))
            return false;

        if (segments.Length == 3)
        {
            return HttpMethods.IsPost(method) &&
                   segments[1] == "execution" &&
                   segments[2] == "claim";
        }

        if (segments.Length != 2)
            return false;

        if (HttpMethods.IsGet(method) && segments[1] == "idempotency")
            return true;

        return HttpMethods.IsPost(method) &&
               segments[1] is "confirm" or "cancel" or "result";
    }
}
