using System.Security.Claims;
using HrService.Api.Authorization;
using HrService.Application.Dtos;
using HrService.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrService.Api.Controllers;

[ApiController]
[Authorize(Policy = AgentPolicies.CreateLeave)]
[Route("api/v1/agent-actions")]
public sealed class PendingAgentActionsController(
    PendingAgentActionService actionService) : ControllerBase
{
    [HttpPost]
    public async Task<ActionResult<PendingAgentActionResponse>> CreateLeave(
        [FromBody] CreatePendingLeaveActionRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        var action = await actionService.CreateLeaveAsync(
            employeeId,
            sid,
            request,
            cancellationToken);
        return CreatedAtAction(nameof(GetConfirmed), new { id = action.Id }, action);
    }

    [HttpPost("{id:guid}/confirm")]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        await actionService.ConfirmAsync(id, employeeId, sid, cancellationToken);
        return NoContent();
    }

    [HttpPost("confirm-pending")]
    public async Task<ActionResult<AgentPendingActionConfirmationResponse>> ConfirmPending(
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        var actionId = await actionService.ConfirmSinglePendingAsync(
            employeeId,
            sid,
            cancellationToken);
        return Ok(new AgentPendingActionConfirmationResponse(actionId));
    }

    [HttpPost("{id:guid}/cancel")]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        await actionService.CancelAsync(id, employeeId, sid, cancellationToken);
        return NoContent();
    }

    [HttpGet("{id:guid}/confirmed")]
    public async Task<ActionResult<ConfirmedAgentActionResponse>> GetConfirmed(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        return Ok(await actionService.GetConfirmedAsync(id, employeeId, sid, cancellationToken));
    }

    [HttpGet("{id:guid}/idempotency")]
    public async Task<ActionResult<ConfirmedAgentActionResponse>> GetReplayable(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        return Ok(await actionService.GetReplayableAsync(id, employeeId, sid, cancellationToken));
    }

    [HttpPost("{id:guid}/result")]
    public async Task<IActionResult> SetResult(
        Guid id,
        [FromBody] AgentActionResultRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        await actionService.SetResultAsync(id, employeeId, sid, request, cancellationToken);
        return NoContent();
    }

    private bool TryGetAgentIdentity(out Guid employeeId, out Guid sid)
    {
        var employeeIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? User.FindFirstValue("sub");
        var sidValue = User.FindFirstValue("sid");
        employeeId = Guid.Empty;
        sid = Guid.Empty;
        return User.FindFirstValue("token_use") == "agent" &&
               Guid.TryParse(employeeIdValue, out employeeId) &&
               employeeId != Guid.Empty &&
               Guid.TryParse(sidValue, out sid) &&
               sid != Guid.Empty;
    }
}
