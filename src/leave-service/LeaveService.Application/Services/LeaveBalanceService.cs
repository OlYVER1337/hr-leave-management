using LeaveService.Application.Abstractions;
using LeaveService.Application.Common;
using LeaveService.Application.Dtos;
using LeaveService.Domain.Entities;

namespace LeaveService.Application.Services;

/// <summary>
/// Initializes and reconciles an employee's leave balances from the authoritative HR catalog.
/// Existing usage is never overwritten.
/// </summary>
public sealed class LeaveBalanceService(
    ILeaveRequestRepository repository,
    ILeaveHrClient hrClient,
    TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<LeaveBalanceResponse>> SynchronizeMineAsync(
        Guid employeeId,
        int? requestedYear,
        string authorization,
        CancellationToken cancellationToken = default) =>
        (await SynchronizeMineWithMissingPoliciesAsync(
            employeeId,
            requestedYear,
            authorization,
            cancellationToken)).Balances;

    public async Task<MineBalancesResult> GetMineWithMissingPoliciesAsync(
        Guid employeeId,
        int? requestedYear,
        string authorization,
        CancellationToken cancellationToken = default)
    {
        ValidateEmployeeAndYear(employeeId, requestedYear, out var year);
        var catalog = await hrClient.GetLeaveCatalogAsync(year, authorization, cancellationToken);
        var selection = SelectEffectivePolicies(catalog, year);
        var balances = await repository.ListBalancesAsync(employeeId, year, cancellationToken);
        var usage = await repository.ListBalanceUsageAsync(employeeId, year, cancellationToken) ?? [];
        var balancesByType = balances.ToDictionary(item => item.LeaveTypeId);
        var usageByType = usage.ToDictionary(item => item.LeaveTypeId);
        var activeTypeIds = selection.ActiveDeductingTypes
            .Select(item => item.Id)
            .ToHashSet();
        var responses = new List<LeaveBalanceResponse>(balances.Count + selection.ActiveDeductingTypes.Count);

        foreach (var leaveType in selection.ActiveDeductingTypes)
        {
            if (!selection.PoliciesByType.TryGetValue(leaveType.Id, out var policy))
            {
                continue;
            }

            var policyDays = ValidatePolicyDays(leaveType.Code, year, policy.DaysPerYear);
            balancesByType.TryGetValue(leaveType.Id, out var balance);
            usageByType.TryGetValue(leaveType.Id, out var requestUsage);
            // Leave requests are the source of truth for consumption/reservations.
            // This also repairs reads when historical/test data created requests without
            // updating the denormalized LeaveBalances counters.
            var used = requestUsage?.Used ?? 0m;
            var pending = requestUsage?.Pending ?? 0m;
            var entitled = Math.Max(policyDays, used + pending);
            responses.Add(new LeaveBalanceResponse(
                leaveType.Id,
                year,
                entitled,
                used,
                pending,
                entitled - used - pending,
                policyDays));
        }

        responses.AddRange(balances
            .Where(item => !activeTypeIds.Contains(item.LeaveTypeId))
            .Select(ToResponse));

        return new MineBalancesResult(
            responses.OrderBy(item => item.LeaveTypeId).ToArray(),
            selection.MissingPolicyTypes);
    }

    // Loại nghỉ đang hoạt động nhưng thiếu chính sách hiệu lực sẽ được bỏ qua và báo lại,
    // không chặn số dư của các loại còn lại.
    public async Task<MineBalancesResult> SynchronizeMineWithMissingPoliciesAsync(
        Guid employeeId,
        int? requestedYear,
        string authorization,
        CancellationToken cancellationToken = default)
    {
        ValidateEmployeeAndYear(employeeId, requestedYear, out var year);

        var catalog = await hrClient.GetLeaveCatalogAsync(year, authorization, cancellationToken);
        var selection = SelectEffectivePolicies(catalog, year);
        var entitlements = new List<LeaveBalanceEntitlement>(selection.ActiveDeductingTypes.Count);
        foreach (var leaveType in selection.ActiveDeductingTypes)
        {
            if (!selection.PoliciesByType.TryGetValue(leaveType.Id, out var policy))
            {
                continue;
            }

            var days = ValidatePolicyDays(leaveType.Code, year, policy.DaysPerYear);
            entitlements.Add(new LeaveBalanceEntitlement(leaveType.Id, days, year));
        }

        // HR catalog đã được lấy và kiểm tra đầy đủ trước khi chạm vào Leave DB.
        // Không có loại nào đủ chính sách để đồng bộ thì không ghi gì.
        var balances = await repository.SynchronizeBalancesAsync(
            employeeId,
            year,
            entitlements,
            cancellationToken);

        var responses = balances
            .OrderBy(item => item.LeaveTypeId)
            .Select(ToResponse)
            .ToArray();

        return new MineBalancesResult(responses, selection.MissingPolicyTypes);
    }

    private EffectivePolicySelection SelectEffectivePolicies(HrLeaveCatalog catalog, int year)
    {
        var activeDeductingTypes = catalog.LeaveTypes
            .Where(item => item.IsActive && item.DeductsBalance)
            .ToArray();
        var today = DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(LeaveRequestService.BusinessOffset).DateTime);
        var firstPolicyDate = new DateOnly(year, 1, 1);
        var effectiveOn = today > firstPolicyDate ? today : firstPolicyDate;
        var policiesByType = catalog.LeavePolicies
            .Where(item =>
                item.Year == year &&
                item.EffectiveFrom >= firstPolicyDate &&
                item.EffectiveFrom <= effectiveOn)
            .GroupBy(item => item.LeaveTypeId)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(item => item.EffectiveFrom)
                    .ThenByDescending(item => item.CreatedAtUtc)
                    .ThenByDescending(item => item.Id)
                    .First());
        var missingPolicyTypes = activeDeductingTypes
            .Where(item => !policiesByType.ContainsKey(item.Id))
            .Select(item => item.Code)
            .ToArray();

        return new EffectivePolicySelection(activeDeductingTypes, policiesByType, missingPolicyTypes);
    }

    private static decimal ValidatePolicyDays(string leaveTypeCode, int year, decimal days)
    {
        if (days < 0m || days > 366m || decimal.Round(days, 1) != days)
        {
            throw new LeaveConflictException(
                $"The leave policy for '{leaveTypeCode}' in {year} has an invalid entitlement.");
        }

        return days;
    }

    private void ValidateEmployeeAndYear(Guid employeeId, int? requestedYear, out int year)
    {
        if (employeeId == Guid.Empty)
        {
            throw new LeaveForbiddenException("A valid employee identity is required.");
        }

        year = requestedYear ?? GetCurrentBusinessYear();
        if (year is < 1900 or > 9998)
        {
            throw new LeaveValidationException(new Dictionary<string, string[]>
            {
                ["year"] = ["Year must be between 1900 and 9998."]
            });
        }
    }

    private static LeaveBalanceResponse ToResponse(LeaveBalance item) =>
        new(
            item.LeaveTypeId,
            item.Year,
            item.Entitled,
            item.Used,
            item.Pending,
            item.Available,
            item.PolicyDays);

    private sealed record EffectivePolicySelection(
        IReadOnlyList<HrLeaveType> ActiveDeductingTypes,
        IReadOnlyDictionary<int, HrLeavePolicy> PoliciesByType,
        IReadOnlyList<string> MissingPolicyTypes);

    public int GetCurrentBusinessYear() =>
        DateOnly.FromDateTime(
            timeProvider.GetUtcNow().ToOffset(LeaveRequestService.BusinessOffset).DateTime).Year;
}

// Kết quả đồng bộ số dư của nhân viên: số dư các loại đã có chính sách và danh sách loại thiếu chính sách.
public sealed record MineBalancesResult(
    IReadOnlyList<LeaveBalanceResponse> Balances,
    IReadOnlyList<string> MissingPolicyLeaveTypes);
