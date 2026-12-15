using LeaveService.Application.Abstractions;
using LeaveService.Application.Common;
using LeaveService.Application.Dtos;
using LeaveService.Domain.Entities;
using System.Text.Json;

namespace LeaveService.Application.Services;

public sealed class LeaveRequestService(
    ILeaveRequestRepository repository,
    ILeaveHrClient hrClient,
    TimeProvider timeProvider)
{
    private const int MaximumReasonLength = 1000;
    private const int MaximumRangeDays = 366;
    private const int MaximumCalendarRangeDays = 62;

    public Task<LeaveRequestResponse> CreateAsync(
        Guid employeeId,
        string authorization,
        CreateLeaveRequest request,
        CancellationToken cancellationToken = default) =>
        CreateAsync(employeeId, authorization, request, null, cancellationToken);

    public async Task<LeaveRequestValidationResponse> ValidateAsync(
        Guid employeeId,
        string authorization,
        CreateLeaveRequest request,
        CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareCreateAsync(
            employeeId, authorization, request, null, cancellationToken);
        await repository.ValidateCreateAsync(
            prepared.Employee.Id, request.LeaveTypeId, request.StartDate, request.EndDate,
            prepared.Allocations, cancellationToken);
        return new LeaveRequestValidationResponse(prepared.TotalDays);
    }

    public async Task<LeaveRequestResponse> CreateAsync(
        Guid employeeId,
        string authorization,
        CreateLeaveRequest request,
        Guid? clientRequestId,
        CancellationToken cancellationToken = default)
    {
        var prepared = await PrepareCreateAsync(
            employeeId, authorization, request, clientRequestId, cancellationToken);
        var entity = new LeaveRequest
        {
            EmployeeId = prepared.Employee.Id,
            ClientRequestId = clientRequestId,
            ApproverId = prepared.Employee.ManagerId,
            DepartmentId = prepared.Employee.DepartmentId,
            LeaveTypeId = prepared.LeaveType.Id,
            StartDate = request.StartDate,
            EndDate = request.EndDate,
            TotalDays = prepared.TotalDays,
            Reason = request.Reason.Trim(),
            Status = LeaveRequestStatus.Pending,
            CreatedAtUtc = prepared.CreatedAtUtc
        };
        var history = new LeaveRequestHistory
        {
            LeaveRequestId = entity.Id,
            ActorId = prepared.Employee.Id,
            Action = "Created",
            ToStatus = LeaveRequestStatus.Pending,
            CreatedAtUtc = prepared.CreatedAtUtc
        };

        var (created, balances) = await repository.CreateAsync(
            entity, prepared.Allocations, history, cancellationToken);
        return ToResponse(created, balances);
    }

    private async Task<PreparedLeaveRequest> PrepareCreateAsync(
        Guid employeeId,
        string authorization,
        CreateLeaveRequest request,
        Guid? clientRequestId,
        CancellationToken cancellationToken)
    {
        if (clientRequestId == Guid.Empty)
            throw Invalid("idempotencyKey", "Idempotency key must be a non-empty GUID.");

        var createdAt = timeProvider.GetUtcNow();
        var createdAtBusinessDate = DateOnly.FromDateTime(createdAt.ToOffset(BusinessOffset).DateTime);
        ValidateRequest(request, createdAtBusinessDate);
        if (clientRequestId.HasValue)
            await ValidateConfirmedAgentActionAsync(
                clientRequestId.Value, authorization, request, cancellationToken);

        var employee = await hrClient.GetEmployeeAsync(employeeId, authorization, cancellationToken);
        if (!employee.IsActive)
            throw new LeaveConflictException("Inactive employees cannot submit leave requests.");

        var leaveType = await hrClient.GetLeaveTypeAsync(request.LeaveTypeId, authorization, cancellationToken);
        if (!leaveType.IsActive)
            throw new LeaveConflictException("The selected leave type is inactive.");

        var holidays = await hrClient.GetHolidaysAsync(
            request.StartDate, request.EndDate, authorization, cancellationToken);
        var daysByYear = CalculateDaysByYear(request.StartDate, request.EndDate, holidays);
        if (daysByYear.Count == 0)
            throw Invalid("startDate", "The requested period contains no working days.");

        var allocations = new List<AnnualLeaveAllocation>();
        if (leaveType.DeductsBalance)
        {
            foreach (var (year, days) in daysByYear)
            {
                var firstPolicyDate = new DateOnly(year, 1, 1);
                var policyAsOfDate = createdAtBusinessDate > firstPolicyDate
                    ? createdAtBusinessDate
                    : firstPolicyDate;
                var policies = await hrClient.GetLeavePoliciesAsync(
                    year, policyAsOfDate, authorization, cancellationToken);
                var policy = policies.FirstOrDefault(item => item.LeaveTypeId == leaveType.Id)
                    ?? throw new LeaveNoPolicyForYearException(leaveType.Id, year, policyAsOfDate);
                allocations.Add(new AnnualLeaveAllocation(year, days, policy.DaysPerYear, policy.Id));
            }
        }

        return new PreparedLeaveRequest(
            employee, leaveType, allocations, daysByYear.Values.Sum(), createdAt.UtcDateTime);
    }

    private sealed record PreparedLeaveRequest(
        HrEmployeeSnapshot Employee,
        HrLeaveType LeaveType,
        IReadOnlyList<AnnualLeaveAllocation> Allocations,
        decimal TotalDays,
        DateTime CreatedAtUtc);

    private async Task ValidateConfirmedAgentActionAsync(
        Guid actionId,
        string authorization,
        CreateLeaveRequest request,
        CancellationToken cancellationToken)
    {
        var action = await hrClient.GetConfirmedAgentActionAsync(
            actionId,
            authorization,
            cancellationToken);
        ConfirmedLeaveActionPayload? payload;
        try
        {
            payload = JsonSerializer.Deserialize<ConfirmedLeaveActionPayload>(
                action.Payload,
                new JsonSerializerOptions(JsonSerializerDefaults.Web));
        }
        catch (JsonException exception)
        {
            throw new DependencyUnavailableException("HR service", exception);
        }

        if (action.Id != actionId ||
            !string.Equals(action.ActionType, "LEAVE_CREATE", StringComparison.Ordinal) ||
            payload is null ||
            string.IsNullOrWhiteSpace(payload.Reason) ||
            payload.LeaveTypeId != request.LeaveTypeId ||
            payload.StartDate != request.StartDate ||
            payload.EndDate != request.EndDate ||
            !string.Equals(payload.Reason.Trim(), request.Reason.Trim(), StringComparison.Ordinal))
        {
            throw new LeaveForbiddenException(
                "The leave request does not match a confirmed agent action.");
        }
    }

    private sealed record ConfirmedLeaveActionPayload(
        int LeaveTypeId,
        DateOnly StartDate,
        DateOnly EndDate,
        string Reason);

    public async Task<IReadOnlyList<LeaveRequestResponse>> GetMineAsync(
        Guid employeeId,
        CancellationToken cancellationToken = default)
    {
        var requests = await repository.ListByEmployeeAsync(employeeId, cancellationToken);
        return requests.Select(item => ToResponse(item.Request, item.Balances)).ToArray();
    }

    public async Task<PagedLeaveRequestResponse> GetMinePagedAsync(
        Guid employeeId,
        int page,
        int pageSize,
        string? search,
        string? status,
        int? leaveTypeId,
        CancellationToken cancellationToken = default)
    {
        if (leaveTypeId is <= 0)
            throw Invalid("leaveTypeId", "Leave type ID must be a positive integer.");

        var (rows, totalCount) = await repository.ListByEmployeePageAsync(
            employeeId,
            ParseStatusFilter(status),
            leaveTypeId,
            search,
            Math.Max(1, page),
            Math.Clamp(pageSize, 1, 100),
            cancellationToken);

        return new PagedLeaveRequestResponse(
            rows.Select(item => ToResponse(item.Request, item.Balances)).ToArray(),
            totalCount);
    }

    public async Task<LeaveRequestResponse> GetVisibleByIdAsync(
        Guid employeeId,
        string authorization,
        Guid requestId,
        LeaveAccess access,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanRead)
        {
            throw new LeaveForbiddenException("The caller does not have leaves.read permission.");
        }

        var teamEmployeeIds = access.CanReadTeam && !access.CanReadAll
            ? await hrClient.GetTeamEmployeeIdsAsync(employeeId, authorization, cancellationToken)
            : Array.Empty<Guid>();

        var result = await repository.GetVisibleByIdAsync(
            employeeId,
            requestId,
            access,
            teamEmployeeIds,
            cancellationToken);

        if (!result.HasValue)
        {
            // Không tiết lộ đơn không tồn tại hay đơn nằm ngoài phạm vi của người gọi.
            throw new LeaveNotFoundException($"Leave request with id '{requestId}' was not found.");
        }

        var history = result.Value.Request.Histories
            .OrderBy(item => item.CreatedAtUtc)
            .ThenBy(item => item.Id)
            .Select(item => new LeaveRequestHistoryResponse(
                item.Id,
                item.ActorId,
                item.Action,
                item.FromStatus?.ToString(),
                item.ToStatus.ToString(),
                item.Note,
                item.CreatedAtUtc)).ToArray();

        return ToResponse(result.Value.Request, result.Value.Balances) with
        {
            History = history
        };
    }

    public async Task<IReadOnlyList<LeaveRequestResponse>> GetPendingAsync(
        Guid actorId,
        string authorization,
        LeaveAccess access,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (access.CanDecideAll)
        {
            var all = await repository.ListPendingAsync(cancellationToken);
            return all.Select(item => ToResponse(item.Request, item.Balances)).ToArray();
        }

        if (!access.CanDecideTeam)
        {
            throw new LeaveForbiddenException("The caller does not have leaves.decide permission.");
        }

        // Team membership is resolved from HR at request time. ApproverId is only a snapshot
        // and may be stale after an employee is reassigned.
        var teamEmployeeIds = await hrClient.GetTeamEmployeeIdsAsync(
            actorId,
            authorization,
            cancellationToken);
        var requests = await repository.ListPendingByEmployeesAsync(
            teamEmployeeIds,
            cancellationToken);
        return requests.Select(item => ToResponse(item.Request, item.Balances)).ToArray();
    }

    public async Task<PagedLeaveRequestResponse> GetVisiblePagedAsync(
        Guid employeeId,
        string authorization,
        LeaveAccess access,
        int page,
        int pageSize,
        string? search,
        string? status,
        int? leaveTypeId,
        CancellationToken cancellationToken = default,
        Guid? employeeIdFilter = null,
        DateOnly? from = null,
        DateOnly? to = null,
        IReadOnlyCollection<Guid>? employeeIdFilters = null)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanRead)
            throw new LeaveForbiddenException("The caller does not have leaves.read permission.");
        if (leaveTypeId is <= 0)
            throw Invalid("leaveTypeId", "Leave type ID must be a positive integer.");
        if (from.HasValue && to.HasValue &&
            (to.Value < from.Value || to.Value.DayNumber - from.Value.DayNumber + 1 > 366))
            throw Invalid("dateRange", "Khoảng ngày lọc đơn nghỉ phải hợp lệ và không vượt quá 366 ngày.");

        var teamEmployeeIds = access.CanReadTeam && !access.CanReadAll
            ? await hrClient.GetTeamEmployeeIdsAsync(employeeId, authorization, cancellationToken)
            : Array.Empty<Guid>();

        var (rows, totalCount) = await repository.ListVisiblePageAsync(
            employeeId,
            access,
            teamEmployeeIds,
            calendarOnly: false,
            from,
            to,
            ParseStatusFilter(status),
            leaveTypeId,
            search,
            Math.Max(1, page),
            Math.Clamp(pageSize, 1, 100),
            cancellationToken,
            employeeIdFilter,
            employeeIdFilters);

        return new PagedLeaveRequestResponse(
            rows.Select(item => ToResponse(item.Request, item.Balances)).ToArray(),
            totalCount);
    }

    public async Task<PagedLeaveRequestResponse> GetPendingPagedAsync(
        Guid actorId,
        string authorization,
        LeaveAccess access,
        int page,
        int pageSize,
        string? search,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<Guid>? employeeIdFilters = null)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanDecide)
            throw new LeaveForbiddenException("The caller does not have leaves.decide permission.");

        var includeAll = access.CanDecideAll;
        var teamEmployeeIds = includeAll
            ? Array.Empty<Guid>()
            : await hrClient.GetTeamEmployeeIdsAsync(actorId, authorization, cancellationToken);

        var (rows, totalCount) = await repository.ListPendingPageAsync(
            teamEmployeeIds,
            includeAll,
            search,
            Math.Max(1, page),
            Math.Clamp(pageSize, 1, 100),
            cancellationToken,
            employeeIdFilters);

        return new PagedLeaveRequestResponse(
            rows.Select(item => ToResponse(item.Request, item.Balances)).ToArray(),
            totalCount);
    }

    public async Task<LeaveRequestSummaryResponse> GetSummaryAsync(
        Guid employeeId,
        string authorization,
        LeaveAccess access,
        CancellationToken cancellationToken = default,
        DateOnly? from = null,
        DateOnly? to = null,
        string? statusText = null)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanDecide)
            throw new LeaveForbiddenException("The caller does not have leaves.decide permission.");
        if (from.HasValue != to.HasValue)
            throw Invalid("dateRange", "Cần cung cấp cả ngày bắt đầu và ngày kết thúc để thống kê theo khoảng ngày.");
        if (from.HasValue &&
            (to!.Value < from.Value || to.Value.DayNumber - from.Value.DayNumber + 1 > 366))
            throw Invalid("dateRange", "Khoảng ngày thống kê phải hợp lệ và không vượt quá 366 ngày.");

        LeaveRequestStatus? status = null;
        if (!string.IsNullOrWhiteSpace(statusText))
        {
            if (!Enum.TryParse<LeaveRequestStatus>(statusText.Trim(), ignoreCase: true, out var parsedStatus) ||
                !Enum.IsDefined(parsedStatus))
                throw Invalid("status", "Trạng thái phải là Pending, Approved, Rejected hoặc Cancelled.");
            status = parsedStatus;
        }

        // Read and decision scopes can differ. Read-only counters are hidden when
        // the caller has no leaves.read grant; the approval inbox still works.
        var needsTeam = (access.CanReadTeam && !access.CanReadAll) ||
                        (access.CanDecideTeam && !access.CanDecideAll);
        var teamEmployeeIds = needsTeam
            ? await hrClient.GetTeamEmployeeIdsAsync(employeeId, authorization, cancellationToken)
            : Array.Empty<Guid>();

        var counts = await repository.GetSummaryAsync(
            employeeId,
            access,
            teamEmployeeIds,
            cancellationToken,
            from,
            to,
            status);
        var employeeCounts = await repository.GetEmployeeCountsAsync(
            employeeId,
            access,
            teamEmployeeIds,
            cancellationToken,
            from,
            to,
            status);

        return new LeaveRequestSummaryResponse(
            counts.Pending,
            access.CanRead ? counts.Approved : null,
            access.CanRead ? counts.Total : null,
            access.CanDecide ? employeeCounts.Pending : null,
            access.CanRead ? employeeCounts.Approved : null,
            access.CanRead ? employeeCounts.Rejected : null,
            access.CanRead ? employeeCounts.Cancelled : null,
            access.CanRead || access.CanDecide ? employeeCounts.Total : null,
            access.CanRead ? counts.Rejected : null,
            access.CanRead ? counts.Cancelled : null);
    }

    public async Task<IReadOnlyList<LeaveCalendarItemResponse>> GetCalendarAsync(
        Guid employeeId,
        string authorization,
        LeaveAccess access,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanRead)
        {
            throw new LeaveForbiddenException("The caller does not have leaves.read permission.");
        }

        if (!from.HasValue || !to.HasValue)
        {
            throw Invalid("from", "Calendar queries require both from and to dates.");
        }

        if (from.Value > to.Value)
        {
            throw Invalid("from", "The start date must not be later than the end date.");
        }

        if (to.Value.DayNumber - from.Value.DayNumber + 1 > MaximumCalendarRangeDays)
        {
            throw Invalid("to", $"Calendar queries cannot exceed {MaximumCalendarRangeDays} days.");
        }

        // Team scope luôn được xác minh với HR hiện tại; lỗi HR thì fail closed.
        var teamEmployeeIds = access.CanReadTeam && !access.CanReadAll
            ? await hrClient.GetTeamEmployeeIdsAsync(employeeId, authorization, cancellationToken)
            : Array.Empty<Guid>();

        return await repository.ListCalendarAsync(
            employeeId,
            access,
            teamEmployeeIds,
            from.Value,
            to.Value,
            cancellationToken);
    }

    public async Task<LeaveWindowCheckResponse> CheckWindowAsync(
        Guid employeeId,
        string authorization,
        LeaveAccess access,
        LeaveWindowCheckRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanRead)
            throw new LeaveForbiddenException("The caller does not have leaves.read permission.");
        if (request.StartDate == default)
            throw Invalid("startDate", "Start date is required.");

        if (!request.EndDate.HasValue &&
            request.StartDate > DateOnly.MaxValue.AddDays(-379))
            throw Invalid("startDate", "The requested working-day window exceeds the supported date range.");
        if (!request.AllowPastDates && request.StartDate < BusinessToday())
            throw Invalid("startDate", "Start date must be today or later.");
        if (request.WorkingDays.HasValue == request.EndDate.HasValue)
            throw Invalid("dateRange", "Provide either workingDays or endDate, but not both.");
        if (request.WorkingDays is < 1 or > MaximumRangeDays)
            throw Invalid("workingDays", $"Working days must be between 1 and {MaximumRangeDays}.");

        DateOnly endDate;
        IReadOnlyList<HrHoliday> holidays;
        if (request.EndDate.HasValue)
        {
            endDate = request.EndDate.Value;
            ValidateWindowEndDate(request.StartDate, endDate);
            holidays = await hrClient.GetHolidaysAsync(
                request.StartDate, endDate.AddDays(14), authorization, cancellationToken);
        }
        else
        {
            holidays = await hrClient.GetHolidaysAsync(
                request.StartDate, request.StartDate.AddDays(379), authorization, cancellationToken);
            if (!TryGetEndDateByWorkingDays(
                    request.StartDate, request.WorkingDays!.Value, holidays, out endDate))
                throw Invalid("workingDays", "Could not find the requested working-day window within 366 calendar days.");
            ValidateWindowEndDate(request.StartDate, endDate);
        }

        var daysByYear = CalculateDaysByYear(request.StartDate, endDate, holidays);

        // Window checks are read-only: return weekend/holiday details even when
        // the interval has zero working days. ValidateAsync/CreateAsync still
        // reject zero-working-day requests in PrepareCreateAsync.
        var teamEmployeeIds = access.CanReadTeam && !access.CanReadAll
            ? await hrClient.GetTeamEmployeeIdsAsync(employeeId, authorization, cancellationToken)
            : Array.Empty<Guid>();
        var requests = await repository.ListCalendarAsync(
            employeeId, access, teamEmployeeIds, request.StartDate, endDate, cancellationToken);

        var holidayDates = holidays.Select(item => item.HolidayDate).ToHashSet();
        var nonWorkingDays = Enumerable.Range(0, endDate.DayNumber - request.StartDate.DayNumber + 1)
            .Select(offset => request.StartDate.AddDays(offset))
            .Where(date =>
                date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(date))
            .Select(date => new LeaveWindowNonWorkingDayResponse(
                date, holidayDates.Contains(date) ? "HRHoliday" : "Weekend"))
            .ToArray();

        var returnDate = endDate.AddDays(1);
        var searchLimit = endDate.AddDays(14);
        while (returnDate <= searchLimit &&
               (returnDate.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(returnDate)))
            returnDate = returnDate.AddDays(1);
        if (returnDate > searchLimit)
            throw Invalid("endDate", "Could not determine the next working day.");

        var overlapping = requests
            .OrderBy(item => item.StartDate)
            .Select(item => new LeaveWindowOverlapResponse(
                item.StartDate, item.EndDate, item.Status.ToString()))
            .ToArray();

        return new LeaveWindowCheckResponse(
            request.StartDate,
            endDate,
            daysByYear.Values.Sum(),
            daysByYear,
            returnDate,
            nonWorkingDays,
            overlapping);
    }

    private static void ValidateWindowEndDate(DateOnly startDate, DateOnly endDate)
    {
        if (endDate < startDate)
            throw Invalid("endDate", "The end date must not be earlier than the start date.");
        if (endDate > DateOnly.MaxValue.AddDays(-14))
            throw Invalid("endDate", "The end date is too close to the maximum supported date.");
        if (endDate.DayNumber - startDate.DayNumber + 1 > MaximumRangeDays)
            throw Invalid("endDate", $"A leave window cannot span more than {MaximumRangeDays} calendar days.");
    }

    private static bool TryGetEndDateByWorkingDays(
        DateOnly startDate,
        int requestedWorkingDays,
        IReadOnlyList<HrHoliday> holidays,
        out DateOnly endDate)
    {
        var holidayDates = holidays.Select(item => item.HolidayDate).ToHashSet();
        var countedWorkingDays = 0;
        for (var offset = 0; offset < MaximumRangeDays; offset++)
        {
            var date = startDate.AddDays(offset);
            if (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday ||
                holidayDates.Contains(date))
                continue;

            if (++countedWorkingDays == requestedWorkingDays)
            {
                endDate = date;
                return true;
            }
        }

        endDate = default;
        return false;
    }

    public async Task<IReadOnlyList<LeaveRequestResponse>> GetVisibleAsync(
        Guid employeeId,
        string authorization,
        LeaveAccess access,
        bool calendarOnly,
        DateOnly? from,
        DateOnly? to,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanRead)
        {
            throw new LeaveForbiddenException("The caller does not have leaves.read permission.");
        }

        if (calendarOnly && (!from.HasValue || !to.HasValue))
        {
            throw Invalid("from", "Calendar queries require both from and to dates.");
        }

        if (from.HasValue && to.HasValue && from.Value > to.Value)
        {
            throw Invalid("from", "The start date must not be later than the end date.");
        }

        if (calendarOnly &&
            to!.Value.DayNumber - from!.Value.DayNumber + 1 > MaximumCalendarRangeDays)
        {
            throw Invalid("to", $"Calendar queries cannot exceed {MaximumCalendarRangeDays} days.");
        }

        // Team scope is resolved from HR at request time (current manager), not from ApproverId.
        var teamEmployeeIds = access.CanReadTeam && !access.CanReadAll
            ? await hrClient.GetTeamEmployeeIdsAsync(employeeId, authorization, cancellationToken)
            : Array.Empty<Guid>();

        var requests = await repository.ListVisibleAsync(
            employeeId,
            access,
            teamEmployeeIds,
            calendarOnly,
            from,
            to,
            cancellationToken);
        return requests.Select(item => ToResponse(item.Request, item.Balances)).ToArray();
    }

    public async Task<LeaveRequestResponse> DecideAsync(
        Guid actorId,
        string authorization,
        Guid requestId,
        bool approve,
        LeaveAccess access,
        string? note,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(access);
        if (!access.CanDecide)
        {
            throw new LeaveForbiddenException("The caller does not have leaves.decide permission.");
        }

        var request = await repository.GetForDecisionAsync(requestId, cancellationToken)
            ?? throw new LeaveNotFoundException($"Leave request with id '{requestId}' was not found.");
        EnsurePending(request);
        if (request.EmployeeId == actorId)
        {
            throw new LeaveForbiddenException("You cannot approve or reject your own leave request.");
        }

        Guid? verifiedApproverId = null;
        if (!access.CanDecideAll)
        {
            // Team decisions always re-check the employee's current manager in HR.
            // Do not trust the approver snapshot stored on the leave request.
            var employee = await hrClient.GetEmployeeAsync(request.EmployeeId, authorization, cancellationToken);
            if (!employee.IsActive || employee.ManagerId != actorId)
            {
                throw new LeaveForbiddenException(
                    "Only the current active manager can decide a Team request.");
            }

            verifiedApproverId = employee.ManagerId;
        }

        ValidateNote(note);
        IReadOnlyList<LeaveBalanceEntitlement>? currentPolicyDays = request.YearAllocations.Count == 0
            ? null
            : await GetCurrentPolicyDaysAsync(request, authorization, cancellationToken);

        var result = await repository.TransitionAsync(
            requestId,
            actorId,
            access,
            approve ? LeaveRequestStatus.Approved : LeaveRequestStatus.Rejected,
            NormalizeNote(note),
            timeProvider.GetUtcNow().UtcDateTime,
            verifiedApproverId,
            cancellationToken,
            currentPolicyDays);
        return ToResponse(result.Request, result.Balances);
    }

    public Task<int> GetPolicyVersionReferenceCountAsync(
        int policyVersionId,
        CancellationToken cancellationToken = default) =>
        repository.CountPolicyVersionReferencesAsync(policyVersionId, cancellationToken);

    public async Task<LeaveRequestResponse> CancelAsync(
        Guid employeeId,
        string authorization,
        Guid requestId,
        string? note,
        CancellationToken cancellationToken = default)
    {
        ValidateNote(note);
        var request = await repository.GetForDecisionAsync(requestId, cancellationToken);
        if (request is null || request.EmployeeId != employeeId)
        {
            throw new LeaveNotFoundException($"Leave request with id '{requestId}' was not found.");
        }

        if (request.Status != LeaveRequestStatus.Pending)
        {
            throw new LeaveConflictException("Only pending leave requests can be cancelled.");
        }

        var currentPolicyDays = request.YearAllocations.Count == 0
            ? null
            : await GetCurrentPolicyDaysAsync(request, authorization, cancellationToken);

        var result = await repository.CancelAsync(
            employeeId,
            requestId,
            NormalizeNote(note),
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken,
            currentPolicyDays);
        return ToResponse(result.Request, result.Balances);
    }

    private async Task<IReadOnlyList<LeaveBalanceEntitlement>> GetCurrentPolicyDaysAsync(
        LeaveRequest request,
        string authorization,
        CancellationToken cancellationToken)
    {
        var effectiveOn = BusinessToday();
        var result = new List<LeaveBalanceEntitlement>(request.YearAllocations.Count);
        foreach (var allocation in request.YearAllocations.OrderBy(item => item.Year))
        {
            var firstPolicyDate = new DateOnly(allocation.Year, 1, 1);
            var policyAsOfDate = effectiveOn > firstPolicyDate ? effectiveOn : firstPolicyDate;
            var policies = await hrClient.GetLeavePoliciesAsync(
                allocation.Year,
                policyAsOfDate,
                authorization,
                cancellationToken);
            var policy = policies.FirstOrDefault(item => item.LeaveTypeId == request.LeaveTypeId)
                ?? throw new LeaveConflictException(
                    $"HR has no effective leave policy for type '{request.LeaveTypeId}' in {allocation.Year} on {policyAsOfDate}.");

            if (policy.DaysPerYear is < 0m or > 366m ||
                decimal.Round(policy.DaysPerYear, 1) != policy.DaysPerYear)
            {
                throw new LeaveConflictException("HR returned an invalid leave-policy entitlement.");
            }

            result.Add(new LeaveBalanceEntitlement(
                request.LeaveTypeId,
                policy.DaysPerYear,
                allocation.Year));
        }

        return result;
    }

    private static LeaveRequestStatus? ParseStatusFilter(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
            return null;

        if (!Enum.TryParse<LeaveRequestStatus>(status, ignoreCase: true, out var parsed) ||
            !Enum.IsDefined(parsed))
        {
            throw Invalid("status", "Status must be Pending, Approved, Rejected, or Cancelled.");
        }

        return parsed;
    }

    private static void EnsurePending(LeaveRequest request)
    {
        if (request.Status != LeaveRequestStatus.Pending)
        {
            throw new LeaveConflictException("Only pending leave requests can be decided.");
        }
    }

    private static void ValidateNote(string? note)
    {
        if (note?.Trim().Length > MaximumReasonLength)
        {
            throw Invalid("note", $"Note must be at most {MaximumReasonLength} characters.");
        }
    }

    private static string? NormalizeNote(string? note) =>
        string.IsNullOrWhiteSpace(note) ? null : note.Trim();

    private static Dictionary<int, decimal> CalculateDaysByYear(
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<HrHoliday> holidays)
    {
        var holidaysByDate = holidays.Select(item => item.HolidayDate).ToHashSet();
        var result = new Dictionary<int, decimal>();
        var date = startDate;
        while (true)
        {
            if (date.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) &&
                !holidaysByDate.Contains(date))
            {
                result[date.Year] = result.GetValueOrDefault(date.Year) + 1m;
            }

            if (date == endDate)
            {
                break;
            }

            date = date.AddDays(1);
        }

        return result;
    }

    // Múi giờ nghiệp vụ (Việt Nam, UTC+7). Dùng offset cố định để không phụ thuộc
    // TimeZoneInfo khác nhau giữa Windows và Linux container.
    public static readonly TimeSpan BusinessOffset = TimeSpan.FromHours(7);

    private DateOnly BusinessToday() =>
        DateOnly.FromDateTime(timeProvider.GetUtcNow().ToOffset(BusinessOffset).DateTime);

    private void ValidateRequest(CreateLeaveRequest request, DateOnly today)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.LeaveTypeId <= 0)
        {
            errors["leaveTypeId"] = ["Leave type must be a positive integer."];
        }

        if (request.EndDate < request.StartDate)
        {
            errors["endDate"] = ["End date must be on or after start date."];
        }

        if (request.EndDate >= request.StartDate &&
            request.EndDate.DayNumber - request.StartDate.DayNumber + 1 > MaximumRangeDays)
        {
            errors["endDate"] = [$"A leave request cannot span more than {MaximumRangeDays} days."];
        }

        if (request.StartDate < today)
        {
            errors["startDate"] = ["Start date must be today or later."];
        }

        if (string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Trim().Length > MaximumReasonLength)
        {
            errors["reason"] = [$"Reason is required and must be at most {MaximumReasonLength} characters."];
        }

        if (errors.Count > 0)
        {
            throw new LeaveValidationException(errors);
        }
    }

    private static LeaveValidationException Invalid(string field, string message) =>
        new(new Dictionary<string, string[]> { [field] = [message] });

    private static LeaveRequestResponse ToResponse(
        LeaveRequest request,
        IReadOnlyList<LeaveBalance> balances) =>
        new(
            request.Id,
            request.EmployeeId,
            request.ApproverId,
            request.DepartmentId,
            request.LeaveTypeId,
            request.StartDate,
            request.EndDate,
            request.TotalDays,
            request.Reason,
            request.Status,
            request.CreatedAtUtc,
            balances.Select(balance => new LeaveBalanceResponse(
                balance.LeaveTypeId,
                balance.Year,
                balance.Entitled,
                balance.Used,
                balance.Pending,
                balance.Entitled - balance.Used - balance.Pending,
                balance.PolicyDays)).ToArray());
}

public sealed record PagedLeaveRequestResponse(IReadOnlyList<LeaveRequestResponse> Items, int TotalCount);
