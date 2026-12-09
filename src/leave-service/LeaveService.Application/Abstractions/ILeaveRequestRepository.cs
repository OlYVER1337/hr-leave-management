using LeaveService.Application.Dtos;
using LeaveService.Domain.Entities;

namespace LeaveService.Application.Abstractions;

public interface ILeaveRequestRepository
{
    Task<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)> CreateAsync(
        LeaveRequest request,
        IReadOnlyList<AnnualLeaveAllocation> allocations,
        LeaveRequestHistory history,
        CancellationToken cancellationToken = default);

    Task ValidateCreateAsync(
        Guid employeeId,
        int leaveTypeId,
        DateOnly startDate,
        DateOnly endDate,
        IReadOnlyList<AnnualLeaveAllocation> allocations,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>>
        ListByEmployeeAsync(Guid employeeId, CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)> Items, int TotalCount)>
        ListByEmployeePageAsync(
            Guid employeeId,
            LeaveRequestStatus? status,
            int? leaveTypeId,
            string? search,
            int page,
            int pageSize,
            CancellationToken cancellationToken = default);

    Task<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)?> GetByIdAsync(
        Guid employeeId,
        Guid requestId,
        CancellationToken cancellationToken = default);

    Task<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)?> GetVisibleByIdAsync(
        Guid employeeId,
        Guid requestId,
        LeaveAccess access,
        IReadOnlyCollection<Guid> teamEmployeeIds,
        CancellationToken cancellationToken = default);

    Task<(int Pending, int Approved, int Rejected, int Cancelled, int Total)> GetSummaryAsync(
        Guid employeeId,
        LeaveAccess access,
        IReadOnlyCollection<Guid> teamEmployeeIds,
        CancellationToken cancellationToken = default,
        DateOnly? from = null,
        DateOnly? to = null,
        LeaveRequestStatus? status = null);

    Task<(int Pending, int Approved, int Rejected, int Cancelled, int Total)> GetEmployeeCountsAsync(
        Guid employeeId,
        LeaveAccess access,
        IReadOnlyCollection<Guid> teamEmployeeIds,
        CancellationToken cancellationToken = default,
        DateOnly? from = null,
        DateOnly? to = null,
        LeaveRequestStatus? status = null);

    Task<IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>>
        ListPendingAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LeaveCalendarItemResponse>> ListCalendarAsync(
        Guid employeeId,
        LeaveAccess access,
        IReadOnlyCollection<Guid> teamEmployeeIds,
        DateOnly from,
        DateOnly to,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>>
        ListVisibleAsync(
            Guid employeeId,
            LeaveAccess access,
            IReadOnlyCollection<Guid> teamEmployeeIds,
            bool calendarOnly,
            DateOnly? from,
            DateOnly? to,
            CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)> Items, int TotalCount)>
        ListVisiblePageAsync(
            Guid employeeId,
            LeaveAccess access,
            IReadOnlyCollection<Guid> teamEmployeeIds,
            bool calendarOnly,
            DateOnly? from,
            DateOnly? to,
            LeaveRequestStatus? status,
            int? leaveTypeId,
            string? search,
            int page,
            int pageSize,
            CancellationToken cancellationToken = default,
            Guid? employeeIdFilter = null,
            IReadOnlyCollection<Guid>? employeeIdFilters = null);

    Task<(IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)> Items, int TotalCount)>
        ListPendingPageAsync(
            IReadOnlyCollection<Guid> employeeIds,
            bool includeAll,
            string? search,
            int page,
            int pageSize,
            CancellationToken cancellationToken = default,
            IReadOnlyCollection<Guid>? employeeIdFilters = null);

    Task<IReadOnlyList<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)>>
        ListPendingByEmployeesAsync(
            IReadOnlyCollection<Guid> employeeIds,
            CancellationToken cancellationToken = default);

    Task<LeaveRequest?> GetForDecisionAsync(Guid requestId, CancellationToken cancellationToken = default);

    Task<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)> TransitionAsync(
        Guid requestId,
        Guid actorId,
        LeaveAccess access,
        LeaveRequestStatus status,
        string? note,
        DateTime decidedAtUtc,
        Guid? verifiedApproverId = null,
        CancellationToken cancellationToken = default,
        IReadOnlyList<LeaveBalanceEntitlement>? currentPolicyDays = null);

    Task<(LeaveRequest Request, IReadOnlyList<LeaveBalance> Balances)> CancelAsync(
        Guid employeeId,
        Guid requestId,
        string? note,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default,
        IReadOnlyList<LeaveBalanceEntitlement>? currentPolicyDays = null);

    Task<IReadOnlyList<LeaveBalance>> ListBalancesAsync(
        Guid employeeId,
        int year,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LeaveBalanceUsage>> ListBalanceUsageAsync(
        Guid employeeId,
        int year,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<LeaveBalance>> SynchronizeBalancesAsync(
        Guid employeeId,
        int year,
        IReadOnlyList<LeaveBalanceEntitlement> entitlements,
        CancellationToken cancellationToken = default);

    // Đếm số phân bổ năm đang tham chiếu tới phiên bản chính sách.
    Task<int> CountPolicyVersionReferencesAsync(
        int policyVersionId,
        CancellationToken cancellationToken = default);
}

public interface ILeaveHrClient
{
    Task<HrEmployeeSnapshot> GetEmployeeAsync(
        Guid employeeId,
        string authorization,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Guid>> GetTeamEmployeeIdsAsync(
        Guid managerId,
        string authorization,
        CancellationToken cancellationToken = default);

    Task<HrLeaveType> GetLeaveTypeAsync(
        int leaveTypeId,
        string authorization,
        CancellationToken cancellationToken = default);

    Task<HrLeaveCatalog> GetLeaveCatalogAsync(
        int year,
        string authorization,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HrLeavePolicy>> GetLeavePoliciesAsync(
        int year,
        DateOnly asOfDate,
        string authorization,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HrHoliday>> GetHolidaysAsync(
        DateOnly from,
        DateOnly to,
        string authorization,
        CancellationToken cancellationToken = default);

    Task<HrConfirmedAgentAction> GetConfirmedAgentActionAsync(
        Guid actionId,
        string authorization,
        CancellationToken cancellationToken = default);
}
