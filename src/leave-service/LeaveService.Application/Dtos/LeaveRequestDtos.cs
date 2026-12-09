using System.Text.Json.Serialization;
using LeaveService.Domain.Entities;

namespace LeaveService.Application.Dtos;

public sealed record CreateLeaveRequest(
    int LeaveTypeId,
    DateOnly StartDate,
    DateOnly EndDate,
    string Reason);

public sealed record LeaveRequestValidationResponse(decimal WorkingDays);

public sealed record LeaveWindowCheckRequest(
    DateOnly StartDate,
    int? WorkingDays,
    DateOnly? EndDate,
    bool AllowPastDates = false);

public sealed record LeaveWindowCheckResponse(
    DateOnly StartDate,
    DateOnly EndDate,
    decimal WorkingDays,
    IReadOnlyDictionary<int, decimal> WorkingDaysByYear,
    DateOnly ReturnDate,
    IReadOnlyList<LeaveWindowNonWorkingDayResponse> NonWorkingDays,
    IReadOnlyList<LeaveWindowOverlapResponse> Overlapping);

public sealed record LeaveWindowNonWorkingDayResponse(DateOnly Date, string Reason);

public sealed record LeaveWindowOverlapResponse(DateOnly StartDate, DateOnly EndDate, string Status);

public sealed record HrConfirmedAgentAction(
    Guid Id,
    string ActionType,
    string Payload);

public sealed record LeaveDecisionRequest(string? Note);

public sealed record LeaveDecisionCommand(string Decision, string? Note);

public sealed record LeaveRequestHistoryResponse(
    Guid Id,
    Guid ActorId,
    string Action,
    string? FromStatus,
    string ToStatus,
    string? Note,
    DateTime CreatedAtUtc);

public sealed record LeaveRequestSummaryResponse(
    int Pending,
    int? Approved,
    int? Total,
    int? PendingEmployeeCount = null,
    int? ApprovedEmployeeCount = null,
    int? RejectedEmployeeCount = null,
    int? CancelledEmployeeCount = null,
    int? TotalEmployeeCount = null,
    int? Rejected = null,
    int? Cancelled = null);

public sealed record CancelLeaveRequest(string? Note);

public sealed record LeaveBalanceResponse(
    int LeaveTypeId,
    int Year,
    decimal Entitled,
    decimal Used,
    decimal Pending,
    decimal Available,
    decimal PolicyDays = 0m);

public sealed record LeaveRequestResponse(
    Guid Id,
    Guid EmployeeId,
    Guid? ApproverId,
    int DepartmentId,
    int LeaveTypeId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal TotalDays,
    string Reason,
    LeaveRequestStatus Status,
    DateTime CreatedAtUtc,
    IReadOnlyList<LeaveBalanceResponse> Balances,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<LeaveRequestHistoryResponse>? History = null);

/// <summary>
/// Projection rút gọn cho lịch nghỉ: không tải số dư hoặc lịch sử của từng đơn.
/// </summary>
public sealed record LeaveCalendarItemResponse(
    Guid Id,
    Guid EmployeeId,
    Guid? ApproverId,
    int DepartmentId,
    int LeaveTypeId,
    DateOnly StartDate,
    DateOnly EndDate,
    decimal TotalDays,
    string Reason,
    LeaveRequestStatus Status,
    DateTime CreatedAtUtc);

public sealed record HrEmployeeSnapshot(
    Guid Id,
    string Code,
    string FullName,
    string Role,
    bool IsActive,
    int DepartmentId,
    Guid? ManagerId);

public sealed record HrLeaveType(
    int Id,
    string Code,
    string Name,
    bool IsPaid,
    bool DeductsBalance,
    bool IsActive);

public sealed record HrLeavePolicy(
    int Id,
    int LeaveTypeId,
    string LeaveTypeCode,
    string LeaveTypeName,
    int Year,
    decimal DaysPerYear,
    DateOnly EffectiveFrom = default,
    DateTime CreatedAtUtc = default,
    string Reason = "");

public sealed record HrLeaveCatalog(
    IReadOnlyList<HrLeaveType> LeaveTypes,
    IReadOnlyList<HrLeavePolicy> LeavePolicies);

public sealed record LeaveBalanceEntitlement(int LeaveTypeId, decimal Entitled, int Year = 0);

public sealed record HrHoliday(int Id, DateOnly HolidayDate, string Name);

public sealed record AnnualLeaveAllocation(int Year, decimal Days, decimal Entitled, int? PolicyVersionId = null);

public sealed record LeaveBalanceUsage(int LeaveTypeId, decimal Used, decimal Pending);
