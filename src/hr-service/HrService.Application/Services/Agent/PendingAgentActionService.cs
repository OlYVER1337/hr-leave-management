using System.Text.Json;
using System.Globalization;
using HrService.Application.Abstractions;
using HrService.Application.Common;
using HrService.Application.Dtos;
using HrService.Domain.Entities;

namespace HrService.Application.Services;

public sealed class PendingAgentActionService(
    IAgentRepository repository,
    AuthorizationService authorizationService,
    AgentOptions options,
    TimeProvider timeProvider)
{
    private const string LeaveCreateAction = "LEAVE_CREATE";
    private const string LeaveCancelAction = "LEAVE_CANCEL";
    private const string LeaveDecisionAction = "LEAVE_DECISION";

    public async Task<PendingAgentActionResponse> CreateLeaveAsync(
        Guid employeeId,
        Guid sid,
        CreatePendingLeaveActionRequest request,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(request);
        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        if (!authorization.HasScope("leaves.create", "Self"))
            throw new ForbiddenException("The assistant requires leaves.create with Self scope.");

        var now = timeProvider.GetUtcNow();
        var session = await repository.GetValidSessionAsync(
            sid,
            employeeId,
            now.UtcDateTime,
            cancellationToken)
            ?? throw new UnauthorizedException("The agent session is expired or revoked.");
        var expiresAtUtc = Min(
            now.AddMinutes(options.PendingActionMinutes).UtcDateTime,
            session.ExpiresAtUtc);
        var payload = JsonSerializer.Serialize(new
        {
            request.LeaveTypeId,
            request.StartDate,
            request.EndDate,
            Reason = request.Reason.Trim()
        });
        var summary = string.Format(
            CultureInfo.InvariantCulture,
            "{0} từ {1:yyyy-MM-dd} đến {2:yyyy-MM-dd} ({3:0.##} ngày làm việc). Lý do: {4}",
            request.LeaveTypeName.Trim(),
            request.StartDate,
            request.EndDate,
            request.WorkingDays,
            request.Reason.Trim());
        var action = new PendingAgentAction
        {
            EmployeeId = employeeId,
            SessionSid = sid,
            ActionType = LeaveCreateAction,
            Payload = payload,
            Summary = summary,
            Status = AgentActionStatus.Pending,
            ExpiresAtUtc = expiresAtUtc
        };

        await repository.AddPendingActionAsync(action, cancellationToken);
        return ToResponse(action);
    }

    public async Task<PendingAgentActionResponse> CreateCancelLeaveAsync(
        Guid employeeId,
        Guid sid,
        CreatePendingLeaveCancellationActionRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.LeaveRequestId == Guid.Empty ||
            string.IsNullOrWhiteSpace(request.Summary) ||
            request.Summary.Trim().Length > 500 ||
            request.Note?.Trim().Length > 1000)
        {
            throw new RequestValidationException(new Dictionary<string, string[]>
            {
                [nameof(request.LeaveRequestId)] = ["A valid leave request ID is required."]
            });
        }

        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        if (!authorization.HasScope("leaves.cancel", "Self"))
            throw new ForbiddenException("The assistant requires leaves.cancel with Self scope.");

        var now = timeProvider.GetUtcNow();
        var session = await repository.GetValidSessionAsync(
            sid,
            employeeId,
            now.UtcDateTime,
            cancellationToken)
            ?? throw new UnauthorizedException("The agent session is expired or revoked.");
        var action = new PendingAgentAction
        {
            EmployeeId = employeeId,
            SessionSid = sid,
            ActionType = LeaveCancelAction,
            Payload = JsonSerializer.Serialize(new
            {
                request.LeaveRequestId,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()
            }),
            Summary = request.Summary.Trim(),
            Status = AgentActionStatus.Pending,
            ExpiresAtUtc = Min(
                now.AddMinutes(options.PendingActionMinutes).UtcDateTime,
                session.ExpiresAtUtc)
        };

        await repository.AddPendingActionAsync(action, cancellationToken);
        return ToResponse(action);
    }

    public async Task<PendingAgentActionResponse> CreateLeaveDecisionAsync(
        Guid employeeId,
        Guid sid,
        CreatePendingLeaveDecisionActionRequest request,
        CancellationToken cancellationToken = default)
    {
        var decision = request.Decision?.Trim().ToLowerInvariant();
        if (request.LeaveRequestId == Guid.Empty ||
            decision is not ("approve" or "reject") ||
            string.IsNullOrWhiteSpace(request.Summary) ||
            request.Summary.Trim().Length > 500 ||
            request.Note?.Trim().Length > 1000)
        {
            throw new RequestValidationException(new Dictionary<string, string[]>
            {
                [nameof(request.LeaveRequestId)] = ["A valid pending leave request ID is required."],
                [nameof(request.Decision)] = ["Decision must be approve or reject."]
            });
        }

        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        if (!authorization.HasScope("leaves.decide", "Team") &&
            !authorization.HasScope("leaves.decide", "All"))
            throw new ForbiddenException("The assistant requires leaves.decide with Team or All scope.");

        var now = timeProvider.GetUtcNow();
        var session = await repository.GetValidSessionAsync(
            sid,
            employeeId,
            now.UtcDateTime,
            cancellationToken)
            ?? throw new UnauthorizedException("The agent session is expired or revoked.");
        var action = new PendingAgentAction
        {
            EmployeeId = employeeId,
            SessionSid = sid,
            ActionType = LeaveDecisionAction,
            Payload = JsonSerializer.Serialize(new
            {
                request.LeaveRequestId,
                Decision = decision,
                Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
                ActorId = employeeId
            }),
            Summary = request.Summary.Trim(),
            Status = AgentActionStatus.Pending,
            ExpiresAtUtc = Min(
                now.AddMinutes(options.PendingActionMinutes).UtcDateTime,
                session.ExpiresAtUtc)
        };

        await repository.AddPendingActionAsync(action, cancellationToken);
        return ToResponse(action);
    }

    public async Task ConfirmAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (await repository.GetValidSessionAsync(sid, employeeId, now, cancellationToken) is null)
            throw new UnauthorizedException("The agent session is expired or revoked.");

        var result = await repository.ConfirmPendingActionAsync(
            actionId,
            employeeId,
            sid,
            now,
            cancellationToken);
        switch (result)
        {
            case ConfirmAgentActionResult.Confirmed:
                return;
            case ConfirmAgentActionResult.Expired:
                throw new GoneException("The pending action has expired.");
            case ConfirmAgentActionResult.NotFound:
                throw new NotFoundException("The pending action was not found.");
            default:
                throw new ConflictException("The pending action has already been used.");
        }
    }

    public async Task CancelAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (await repository.GetValidSessionAsync(sid, employeeId, now, cancellationToken) is null)
            throw new UnauthorizedException("The agent session is expired or revoked.");

        var result = await repository.CancelPendingActionAsync(
            actionId,
            employeeId,
            sid,
            now,
            cancellationToken);
        if (result == ConfirmAgentActionResult.Expired)
            throw new GoneException("The pending action has expired.");
        if (result == ConfirmAgentActionResult.NotFound)
            throw new NotFoundException("The pending action was not found.");
        if (result != ConfirmAgentActionResult.Cancelled)
            throw new ConflictException("The pending action has already been used.");
    }

    public async Task<AgentActionExecutionClaimResponse> ClaimExecutionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (await repository.GetValidSessionAsync(sid, employeeId, now, cancellationToken) is null)
            throw new UnauthorizedException("The agent session is expired or revoked.");

        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        var pending = await repository.GetActionAsync(
            actionId,
            employeeId,
            sid,
            cancellationToken)
            ?? throw new NotFoundException("The pending action was not found.");

        var hasPermission = pending.ActionType switch
        {
            LeaveCreateAction => authorization.HasScope("leaves.create", "Self"),
            LeaveCancelAction => authorization.HasScope("leaves.cancel", "Self"),
            LeaveDecisionAction => authorization.HasScope("leaves.decide", "Team") ||
                                   authorization.HasScope("leaves.decide", "All"),
            _ => false
        };
        if (!hasPermission)
            throw new ForbiddenException("The assistant does not have permission to execute this action.");

        var action = await repository.ClaimActionExecutionAsync(
            actionId,
            employeeId,
            sid,
            now,
            now.AddMinutes(-2),
            cancellationToken);
        if (action is not null)
        {
            return new AgentActionExecutionClaimResponse(
                action.Id,
                action.ActionType,
                action.Payload,
                "claimed",
                null);
        }

        var existing = await repository.GetActionAsync(
            actionId,
            employeeId,
            sid,
            cancellationToken)
            ?? throw new NotFoundException("The pending action was not found.");

        return existing.Status switch
        {
            AgentActionStatus.Succeeded => new AgentActionExecutionClaimResponse(
                existing.Id,
                existing.ActionType,
                existing.Payload,
                "succeeded",
                existing.LeaveRequestId),
            AgentActionStatus.Executing => new AgentActionExecutionClaimResponse(
                existing.Id,
                existing.ActionType,
                string.Empty,
                "in_progress",
                null),
            AgentActionStatus.Failed => new AgentActionExecutionClaimResponse(
                existing.Id,
                existing.ActionType,
                string.Empty,
                "failed",
                null),
            _ => throw new ConflictException("The action is not confirmed or is no longer executable.")
        };
    }

    public async Task<AgentActionIdempotencyResponse> GetExecutingLeaveActionAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (await repository.GetValidSessionAsync(sid, employeeId, now, cancellationToken) is null)
            throw new UnauthorizedException("The agent session is expired or revoked.");

        var action = await repository.GetActionAsync(
            actionId,
            employeeId,
            sid,
            cancellationToken)
            ?? throw new NotFoundException("The pending action was not found.");

        // Chỉ Leave Service đang thực thi mới được đọc payload để đối chiếu idempotency.
        if (!string.Equals(action.ActionType, LeaveCreateAction, StringComparison.Ordinal) ||
            action.Status != AgentActionStatus.Executing ||
            string.IsNullOrWhiteSpace(action.Payload))
        {
            throw new ConflictException("The agent action is not currently being executed.");
        }

        return new AgentActionIdempotencyResponse(
            action.Id,
            action.ActionType,
            action.Payload);
    }

    public async Task SetResultAsync(
        Guid actionId,
        Guid employeeId,
        Guid sid,
        AgentActionResultRequest request,
        CancellationToken cancellationToken = default)
    {
        var isSuccessStatusCode = request.ResultCode is 200 or 201;
        if ((request.OutcomeUnknown && (request.Succeeded || isSuccessStatusCode)) ||
            (!request.OutcomeUnknown && request.Succeeded != isSuccessStatusCode) ||
            (!request.Succeeded && request.LeaveRequestId.HasValue))
        {
            throw new RequestValidationException(new Dictionary<string, string[]>
            {
                [nameof(request.ResultCode)] = ["Result status must match the downstream HTTP result."]
            });
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;
        if (await repository.GetValidSessionAsync(sid, employeeId, now, cancellationToken) is null)
            throw new UnauthorizedException("The agent session is expired or revoked.");

        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        var action = await repository.GetActionAsync(
            actionId,
            employeeId,
            sid,
            cancellationToken)
            ?? throw new NotFoundException("The pending action was not found.");
        var hasPermission = action.ActionType switch
        {
            LeaveCreateAction => authorization.HasScope("leaves.create", "Self"),
            LeaveCancelAction => authorization.HasScope("leaves.cancel", "Self"),
            LeaveDecisionAction => authorization.HasScope("leaves.decide", "Team") ||
                                   authorization.HasScope("leaves.decide", "All"),
            _ => false
        };
        if (!hasPermission)
            throw new ForbiddenException("The assistant does not have permission to record this action result.");

        var updated = await repository.SetActionResultAsync(
            actionId,
            employeeId,
            sid,
            request.Succeeded,
            request.OutcomeUnknown,
            request.ResultCode,
            request.LeaveRequestId,
            cancellationToken);
        if (!updated)
            throw new ConflictException("The action is not confirmed or has already completed.");
    }

    private static void ValidateRequest(CreatePendingLeaveActionRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.LeaveTypeId <= 0)
            errors[nameof(request.LeaveTypeId)] = ["Leave type ID must be positive."];
        if (string.IsNullOrWhiteSpace(request.LeaveTypeName) || request.LeaveTypeName.Trim().Length > 100)
            errors[nameof(request.LeaveTypeName)] = ["Leave type name is required and must be at most 100 characters."];
        if (request.WorkingDays is <= 0 or > 366)
            errors[nameof(request.WorkingDays)] = ["Working days must be greater than zero and at most 366."];
        if (request.StartDate == default || request.EndDate == default || request.EndDate < request.StartDate)
            errors[nameof(request.EndDate)] = ["End date must be on or after start date."];
        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > 1000)
            errors[nameof(request.Reason)] = ["Reason is required and must be at most 1000 characters."];
        if (errors.Count > 0)
            throw new RequestValidationException(errors);
    }

    private static PendingAgentActionResponse ToResponse(PendingAgentAction action) =>
        new(action.Id, action.ActionType, action.Summary, action.Status.ToString(), action.ExpiresAtUtc);

    private static DateTime Min(DateTime left, DateTime right) => left <= right ? left : right;
}
