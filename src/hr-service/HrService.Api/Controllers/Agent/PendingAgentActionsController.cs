using System.Security.Claims;
using HrService.Api.Authorization;
using HrService.Application.Dtos;
using HrService.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrService.Api.Controllers;

[ApiController]
[Route("api/v1/agent-actions")]
public sealed class PendingAgentActionsController(
    PendingAgentActionService actionService) : ControllerBase
{
    [HttpPost]
    [Authorize(Policy = AgentPolicies.CreateLeave)]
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
        return StatusCode(StatusCodes.Status201Created, action);
    }

    [HttpPost("cancel-leave")]
    [Authorize(Policy = AgentPolicies.CancelLeave)]
    public async Task<ActionResult<PendingAgentActionResponse>> CreateCancelLeave(
        [FromBody] CreatePendingLeaveCancellationActionRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        var action = await actionService.CreateCancelLeaveAsync(
            employeeId,
            sid,
            request,
            cancellationToken);
        return StatusCode(StatusCodes.Status201Created, action);
    }

    [HttpPost("decision-leave")]
    [Authorize(Policy = AgentPolicies.DecideLeave)]
    public async Task<ActionResult<PendingAgentActionResponse>> CreateLeaveDecision(
        [FromBody] CreatePendingLeaveDecisionActionRequest request,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        var action = await actionService.CreateLeaveDecisionAsync(
            employeeId,
            sid,
            request,
            cancellationToken);
        return StatusCode(StatusCodes.Status201Created, action);
    }

    [HttpPost("{id:guid}/confirm")]
    [Authorize(Policy = AgentPolicies.AgentSession)]
    public async Task<IActionResult> Confirm(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        await actionService.ConfirmAsync(id, employeeId, sid, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AgentPolicies.AgentSession)]
    public async Task<IActionResult> Cancel(Guid id, CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        await actionService.CancelAsync(id, employeeId, sid, cancellationToken);
        return NoContent();
    }

    [HttpPost("{id:guid}/execution/claim")]
    [Authorize(Policy = AgentPolicies.AgentSession)]
    public async Task<ActionResult<AgentActionExecutionClaimResponse>> ClaimExecution(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        return Ok(await actionService.ClaimExecutionAsync(
            id,
            employeeId,
            sid,
            cancellationToken));
    }

    [HttpGet("{id:guid}/idempotency")]
    [Authorize(Policy = AgentPolicies.CreateLeave)]
    public async Task<ActionResult<AgentActionIdempotencyResponse>> GetExecutingActionForIdempotency(
        Guid id,
        CancellationToken cancellationToken)
    {
        if (!TryGetAgentIdentity(out var employeeId, out var sid))
            return Unauthorized();

        return Ok(await actionService.GetExecutingLeaveActionAsync(
            id,
            employeeId,
            sid,
            cancellationToken));
    }

    [HttpPost("{id:guid}/result")]
    [Authorize(Policy = AgentPolicies.AgentSession)]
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
