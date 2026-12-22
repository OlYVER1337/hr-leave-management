using System.Security.Claims;
using HrService.Api.Authorization;
using HrService.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrService.Api.Controllers;

[ApiController]
[Route("api/v1/agent-sessions")]
public sealed class AgentSessionsController(AgentSessionService agentSessionService) : ControllerBase
{
    [HttpPost]
    [Authorize(AuthenticationSchemes = AgentAuthenticationDefaults.HumanScheme)]
    public async Task<IActionResult> Create(CancellationToken cancellationToken)
    {
        var employeeId = GetEmployeeId();
        if (!employeeId.HasValue)
            return Unauthorized();

        var session = await agentSessionService.CreateAsync(
            employeeId.Value,
            HttpContext.TraceIdentifier,
            cancellationToken);
        return Ok(session);
    }

    [HttpGet("current")]
    [Authorize(Policy = AgentPolicies.AgentSession)]
    public IActionResult ValidateCurrentSession() => NoContent();

    [HttpPost("revoke")]
    [Authorize(AuthenticationSchemes = AgentAuthenticationDefaults.HumanScheme)]
    public async Task<IActionResult> Revoke(CancellationToken cancellationToken)
    {
        var employeeId = GetEmployeeId();
        if (!employeeId.HasValue)
            return Unauthorized();

        await agentSessionService.RevokeAllAsync(employeeId.Value, cancellationToken);
        return NoContent();
    }

    private Guid? GetEmployeeId()
    {
        var value = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        return Guid.TryParse(value, out var employeeId) && employeeId != Guid.Empty
            ? employeeId
            : null;
    }
}
