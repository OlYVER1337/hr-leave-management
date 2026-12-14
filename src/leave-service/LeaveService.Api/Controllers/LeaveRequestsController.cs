using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using LeaveService.Api.Authorization;
using LeaveService.Application.Dtos;
using LeaveService.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LeaveService.Api.Controllers;

[ApiController]
[Authorize]
[Route("api/v1/leave-requests")]
public sealed class LeaveRequestsController(LeaveRequestService leaveRequestService) : ControllerBase
{
    [HttpGet]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesRead)]
    public async Task<ActionResult<IReadOnlyList<LeaveRequestResponse>>> GetVisible(
        [FromQuery, Range(1, int.MaxValue)] int? page,
        [FromQuery, Range(1, 100)] int? pageSize,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] int? leaveTypeId = null,
        [FromQuery(Name = "employeeId")] Guid? employeeIdFilter = null,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] string? employeeIds = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPagination(page, pageSize))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid pagination",
                Detail = "Both page and pageSize are required. page must be at least 1 and pageSize must be between 1 and 100."
            });
        }

        if (!TryParseEmployeeIds(employeeIds, out var employeeIdFilters))
            return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "Invalid employee IDs", Detail = "employeeIds must contain at most 100 comma-separated GUID values." });

        var employeeId = GetCurrentEmployeeId();
        if (!employeeId.HasValue)
        {
            return Unauthorized();
        }

        var authorization = Request.Headers["Authorization"].ToString();
        var access = LeaveAccess.FromClaims(User);

        var paged = await leaveRequestService.GetVisiblePagedAsync(
            employeeId.Value,
            authorization,
            access,
            page!.Value,
            pageSize!.Value,
            search,
            status,
            leaveTypeId,
            cancellationToken,
            employeeIdFilter,
            from,
            to,
            employeeIdFilters);
        Response.Headers["X-Total-Count"] = paged.TotalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Ok(paged.Items);
    }

    [HttpGet("calendar")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesRead)]
    public async Task<ActionResult<IReadOnlyList<LeaveCalendarItemResponse>>> GetCalendar(
        [FromQuery] DateOnly? from,
        [FromQuery] DateOnly? to,
        CancellationToken cancellationToken)
    {
        var employeeId = GetCurrentEmployeeId();
        if (!employeeId.HasValue)
        {
            return Unauthorized();
        }

        var requests = await leaveRequestService.GetCalendarAsync(
            employeeId.Value,
            Request.Headers.Authorization.ToString(),
            LeaveAccess.FromClaims(User),
            from,
            to,
            cancellationToken);
        return Ok(requests);
    }

    [HttpPost("check-window")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesRead)]
    public async Task<ActionResult<LeaveWindowCheckResponse>> CheckWindow(
        [FromBody] LeaveWindowCheckRequest request,
        CancellationToken cancellationToken)
    {
        var employeeId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!employeeId.HasValue || string.IsNullOrWhiteSpace(authorization))
            return Unauthorized();

        var access = LeaveAccess.FromClaims(User);
        var result = await leaveRequestService.CheckWindowAsync(
            employeeId.Value, authorization, access, request, cancellationToken);
        return Ok(result);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesRead)]
    public async Task<ActionResult<LeaveRequestResponse>> GetById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var employeeId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!employeeId.HasValue || string.IsNullOrWhiteSpace(authorization))
        {
            return Unauthorized();
        }

        var details = await leaveRequestService.GetVisibleByIdAsync(
            employeeId.Value,
            authorization,
            id,
            LeaveAccess.FromClaims(User),
            cancellationToken);
        return Ok(details);
    }

    [HttpGet("mine")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesReadSelfOrAll)]
    public async Task<ActionResult<IReadOnlyList<LeaveRequestResponse>>> GetMine(
        [FromQuery, Range(1, int.MaxValue)] int? page,
        [FromQuery, Range(1, 100)] int? pageSize,
        [FromQuery] string? search = null,
        [FromQuery] string? status = null,
        [FromQuery] int? leaveTypeId = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPagination(page, pageSize))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid pagination",
                Detail = "Both page and pageSize are required. page must be at least 1 and pageSize must be between 1 and 100."
            });
        }

        var employeeId = GetCurrentEmployeeId();
        if (!employeeId.HasValue)
        {
            return Unauthorized();
        }

        var paged = await leaveRequestService.GetMinePagedAsync(
            employeeId.Value, page!.Value, pageSize!.Value, search, status, leaveTypeId, cancellationToken);
        Response.Headers["X-Total-Count"] = paged.TotalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Ok(paged.Items);
    }

    [HttpPost("validate")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesCreate)]
    public async Task<ActionResult<LeaveRequestValidationResponse>> Validate(
        [FromBody] CreateLeaveRequest request,
        CancellationToken cancellationToken)
    {
        var employeeId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!employeeId.HasValue || string.IsNullOrWhiteSpace(authorization))
            return Unauthorized();

        var result = await leaveRequestService.ValidateAsync(
            employeeId.Value, authorization, request, cancellationToken);
        return Ok(result);
    }

    [HttpPost]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesCreate)]
    public async Task<ActionResult<LeaveRequestResponse>> Create(
        [FromBody] CreateLeaveRequest request,
        CancellationToken cancellationToken)
    {
        var employeeId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!employeeId.HasValue || string.IsNullOrWhiteSpace(authorization))
        {
            return Unauthorized();
        }

        Guid? clientRequestId = null;
        if (User.FindFirstValue("token_use") == "agent")
        {
            if (!Guid.TryParse(Request.Headers["Idempotency-Key"], out var idempotencyKey) ||
                idempotencyKey == Guid.Empty)
            {
                return BadRequest(new ProblemDetails
                {
                    Status = StatusCodes.Status400BadRequest,
                    Title = "Idempotency key required",
                    Detail = "Agent requests require an Idempotency-Key GUID."
                });
            }

            clientRequestId = idempotencyKey;
        }

        var created = await leaveRequestService.CreateAsync(
            employeeId.Value,
            authorization,
            request,
            clientRequestId,
            cancellationToken);
        return CreatedAtAction(nameof(GetById), new { id = created.Id }, created);
    }

    [Authorize(Policy = LeavePermissionPolicies.LeavesDecide)]
    [HttpGet("pending-approval")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    public async Task<ActionResult<IReadOnlyList<LeaveRequestResponse>>> GetPendingApproval(
        [FromQuery, Range(1, int.MaxValue)] int? page,
        [FromQuery, Range(1, 100)] int? pageSize,
        [FromQuery] string? search = null,
        [FromQuery] string? employeeIds = null,
        CancellationToken cancellationToken = default)
    {
        if (!IsValidPagination(page, pageSize))
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid pagination",
                Detail = "Both page and pageSize are required. page must be at least 1 and pageSize must be between 1 and 100."
            });
        }

        if (!TryParseEmployeeIds(employeeIds, out var employeeIdFilters))
            return BadRequest(new ProblemDetails { Status = StatusCodes.Status400BadRequest, Title = "Invalid employee IDs", Detail = "employeeIds must contain at most 100 comma-separated GUID values." });

        var actorId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!actorId.HasValue || string.IsNullOrWhiteSpace(authorization))
        {
            return Unauthorized();
        }

        var paged = await leaveRequestService.GetPendingPagedAsync(
            actorId.Value,
            authorization,
            LeaveAccess.FromClaims(User),
            page!.Value,
            pageSize!.Value,
            search,
            cancellationToken,
            employeeIdFilters);
        Response.Headers["X-Total-Count"] = paged.TotalCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Ok(paged.Items);
    }

    [Authorize(Policy = LeavePermissionPolicies.LeavesSummary)]
    [HttpGet("summary")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    public async Task<ActionResult<LeaveRequestSummaryResponse>> GetSummary(
        CancellationToken cancellationToken,
        [FromQuery] DateOnly? from = null,
        [FromQuery] DateOnly? to = null,
        [FromQuery] string? status = null)
    {
        var actorId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!actorId.HasValue || string.IsNullOrWhiteSpace(authorization))
            return Unauthorized();

        var summary = await leaveRequestService.GetSummaryAsync(
            actorId.Value,
            authorization,
            LeaveAccess.FromClaims(User),
            cancellationToken,
            from,
            to,
            status);
        return Ok(summary);
    }

    [Authorize(Policy = LeavePermissionPolicies.LeavesDecide)]
    [HttpPatch("{id:guid}/decision")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    public async Task<ActionResult<LeaveRequestResponse>> Decide(
        Guid id,
        [FromBody] LeaveDecisionCommand request,
        CancellationToken cancellationToken)
    {
        var approve = request.Decision?.Trim().ToLowerInvariant() switch
        {
            "approve" or "approved" => true,
            "reject" or "rejected" => false,
            _ => (bool?)null
        };

        if (!approve.HasValue)
        {
            return BadRequest(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Invalid leave decision",
                Detail = "decision must be either 'approve' or 'reject'."
            });
        }

        return await DecideAsync(id, new LeaveDecisionRequest(request.Note), approve.Value, cancellationToken);
    }

    [HttpPost("{id:guid}/cancel")]
    [Authorize(Policy = AgentPolicies.Accessible)]
    [Authorize(Policy = LeavePermissionPolicies.LeavesCancel)]
    public async Task<ActionResult<LeaveRequestResponse>> Cancel(
        Guid id,
        [FromBody] CancelLeaveRequest request,
        CancellationToken cancellationToken)
    {
        var employeeId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!employeeId.HasValue || string.IsNullOrWhiteSpace(authorization))
        {
            return Unauthorized();
        }

        var cancelled = await leaveRequestService.CancelAsync(
            employeeId.Value,
            authorization,
            id,
            request.Note,
            cancellationToken);
        return Ok(cancelled);
    }

    private async Task<ActionResult<LeaveRequestResponse>> DecideAsync(
        Guid id,
        LeaveDecisionRequest request,
        bool approve,
        CancellationToken cancellationToken)
    {
        var actorId = GetCurrentEmployeeId();
        var authorization = Request.Headers.Authorization.ToString();
        if (!actorId.HasValue || string.IsNullOrWhiteSpace(authorization))
        {
            return Unauthorized();
        }

        var updated = await leaveRequestService.DecideAsync(
            actorId.Value,
            authorization,
            id,
            approve,
            LeaveAccess.FromClaims(User),
            request.Note,
            cancellationToken);
        return Ok(updated);
    }

    private static bool IsValidPagination(int? page, int? pageSize) =>
        page.HasValue && page.Value >= 1 &&
        pageSize.HasValue && pageSize.Value is >= 1 and <= 100;

    private static bool TryParseEmployeeIds(
        string? value,
        out IReadOnlyCollection<Guid>? employeeIds)
    {
        // Missing employeeIds means no employee filter; an empty collection would match no rows.
        employeeIds = null;
        if (string.IsNullOrWhiteSpace(value))
            return true;

        var parts = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length is 0 or > 100)
            return false;

        var parsed = new List<Guid>(parts.Length);
        foreach (var part in parts)
        {
            if (!Guid.TryParse(part, out var id) || id == Guid.Empty)
                return false;
            parsed.Add(id);
        }

        employeeIds = parsed.Distinct().ToArray();
        return true;
    }

    private Guid? GetCurrentEmployeeId()
    {
        var employeeIdValue = User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? User.FindFirstValue("sub");
        return Guid.TryParse(employeeIdValue, out var employeeId) ? employeeId : null;
    }
}
