using LeaveService.Application.Abstractions;
using LeaveService.Application.Common;
using LeaveService.Application.Dtos;
using LeaveService.Application.Services;
using LeaveService.Domain.Entities;
using Moq;
using Xunit;

namespace LeaveService.Tests;

public sealed class LeaveRequestServiceTests
{

    [Fact]
    public async Task ValidateAsync_StillRejectsLeaveRequestWithOnlyWeekendDays()
    {
        var employeeId = Guid.NewGuid();
        var startDate = new DateOnly(2027, 1, 2);
        var endDate = new DateOnly(2027, 1, 3);
        var leaveType = new HrLeaveType(3, "UNPAID", "Nghỉ không lương", false, false, true);
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetEmployeeAsync(
                employeeId, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 7, null));
        hrClient.Setup(item => item.GetLeaveTypeAsync(
                leaveType.Id, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(leaveType);
        hrClient.Setup(item => item.GetHolidaysAsync(
                startDate, endDate, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero)));

        var exception = await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.ValidateAsync(
                employeeId,
                "Bearer token",
                new CreateLeaveRequest(leaveType.Id, startDate, endDate, "Việc gia đình")));

        Assert.Contains(
            exception.Errors["startDate"],
            message => message.Contains("no working days", StringComparison.OrdinalIgnoreCase));
        repository.Verify(item => item.ValidateCreateAsync(
            It.IsAny<Guid>(),
            It.IsAny<int>(),
            It.IsAny<DateOnly>(),
            It.IsAny<DateOnly>(),
            It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
            It.IsAny<CancellationToken>()), Times.Never);
        repository.Verify(item => item.CreateAsync(
            It.IsAny<LeaveRequest>(),
            It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
            It.IsAny<LeaveRequestHistory>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ValidateAsync_UsesCreateBusinessRulesWithoutCreatingRequest()
    {
        var employeeId = Guid.NewGuid();
        var utcNow = new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero);
        var startDate = new DateOnly(2026, 12, 2);
        var endDate = new DateOnly(2026, 12, 4);
        var employee = new HrEmployeeSnapshot(
            employeeId, "E1", "Employee", "Employee", true, 7, null);
        var leaveType = new HrLeaveType(3, "UNPAID", "Nghỉ không lương", false, false, true);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ValidateCreateAsync(
                employeeId, leaveType.Id, startDate, endDate,
                It.Is<IReadOnlyList<AnnualLeaveAllocation>>(allocations => allocations.Count == 0),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetEmployeeAsync(
                employeeId, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        hrClient.Setup(item => item.GetLeaveTypeAsync(
                leaveType.Id, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(leaveType);
        hrClient.Setup(item => item.GetHolidaysAsync(
                startDate, endDate, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new LeaveRequestService(
            repository.Object, hrClient.Object, new FixedTimeProvider(utcNow));

        var result = await service.ValidateAsync(
            employeeId, "Bearer token",
            new CreateLeaveRequest(leaveType.Id, startDate, endDate, "Preview only"));

        Assert.Equal(3m, result.WorkingDays);
        repository.Verify(item => item.ValidateCreateAsync(
            employeeId, leaveType.Id, startDate, endDate,
            It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
            It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.CreateAsync(
            It.IsAny<LeaveRequest>(),
            It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
            It.IsAny<LeaveRequestHistory>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ValidateAsync_ReturnsSpecificErrorWhenNoEffectivePolicyExistsForYear()
    {
        var employeeId = Guid.NewGuid();
        var date = new DateOnly(2027, 1, 4);
        var leaveType = new HrLeaveType(4, "ANNUAL", "Annual leave", true, true, true);
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetEmployeeAsync(employeeId, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 7, null));
        hrClient.Setup(item => item.GetLeaveTypeAsync(leaveType.Id, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(leaveType);
        hrClient.Setup(item => item.GetHolidaysAsync(date, date, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        hrClient.Setup(item => item.GetLeavePoliciesAsync(
                2027, new DateOnly(2027, 1, 1), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var exception = await Assert.ThrowsAsync<LeaveNoPolicyForYearException>(() =>
            service.ValidateAsync(
                employeeId,
                "Bearer token",
                new CreateLeaveRequest(leaveType.Id, date, date, "Missing policy")));

        Assert.Equal("no_policy_for_year", exception.Code);
        Assert.Equal(422, exception.StatusCode);
        Assert.Equal(leaveType.Id, exception.LeaveTypeId);
        Assert.Equal(2027, exception.Year);
        Assert.Equal(new DateOnly(2027, 1, 1), exception.AsOfDate);
        repository.Verify(item => item.ValidateCreateAsync(
            It.IsAny<Guid>(),
            It.IsAny<int>(),
            It.IsAny<DateOnly>(),
            It.IsAny<DateOnly>(),
            It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ValidateAsync_PreservesBusinessRuleCodeWhenBalanceIsInsufficient()
    {
        var employeeId = Guid.NewGuid();
        var date = new DateOnly(2026, 12, 2);
        var leaveType = new HrLeaveType(1, "ANNUAL", "Annual leave", true, true, true);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ValidateCreateAsync(
                employeeId, leaveType.Id, date, date,
                It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new LeaveInsufficientBalanceException(2026, 1m, 2m));
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetEmployeeAsync(employeeId, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 7, null));
        hrClient.Setup(item => item.GetLeaveTypeAsync(leaveType.Id, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(leaveType);
        hrClient.Setup(item => item.GetHolidaysAsync(date, date, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        hrClient.Setup(item => item.GetLeavePoliciesAsync(
                2026, It.IsAny<DateOnly>(), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new HrLeavePolicy(10, 1, "ANNUAL", "Annual leave", 2026, 12m, new DateOnly(2026, 1, 1))]);

        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var exception = await Assert.ThrowsAsync<LeaveInsufficientBalanceException>(() =>
            service.ValidateAsync(
                employeeId,
                "Bearer token",
                new CreateLeaveRequest(leaveType.Id, date, date, "Insufficient balance")));

        Assert.Equal("business_rule", exception.Code);
        Assert.Equal(422, exception.StatusCode);
    }

    // Mô phỏng hợp đồng HR: với năm và asOfDate, trả đúng một chính sách mỗi loại nghỉ
    // (phiên bản EffectiveFrom mới nhất nhưng không sau asOfDate, trong đúng năm).
    private static IReadOnlyList<HrLeavePolicy> EffectiveForHr(
        int year,
        DateOnly asOfDate,
        IEnumerable<HrLeavePolicy> all) =>
        all
            .Where(policy => policy.Year == year &&
                             policy.EffectiveFrom >= new DateOnly(year, 1, 1) &&
                             policy.EffectiveFrom <= asOfDate)
            .GroupBy(policy => policy.LeaveTypeId)
            .Select(group => group.OrderByDescending(policy => policy.EffectiveFrom)
                .ThenByDescending(policy => policy.Id)
                .First())
            .ToArray();

    // Tính số ngày làm việc sau khi loại cuối tuần/ngày lễ, sau đó chia allocation theo năm và reserve balance.
    [Fact]
    public async Task CreateAsync_CalculatesWorkingDaysAndCreatesAnnualBalanceAllocations()
    {
        var employeeId = Guid.NewGuid();
        var managerId = Guid.NewGuid();
        var employee = new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 7, managerId);
        var leaveType = new HrLeaveType(4, "ANNUAL", "Annual leave", true, true, true);
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        repository
            .Setup(item => item.CreateAsync(
                It.IsAny<LeaveRequest>(),
                It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
                It.IsAny<LeaveRequestHistory>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((LeaveRequest request, IReadOnlyList<AnnualLeaveAllocation> allocations,
                LeaveRequestHistory _, CancellationToken _) =>
            {
                var balances = allocations.Select(allocation => new LeaveBalance
                {
                    EmployeeId = employeeId,
                    LeaveTypeId = leaveType.Id,
                    Year = allocation.Year,
                    Entitled = allocation.Entitled,
                    Pending = allocation.Days
                }).ToArray();
                return (request, (IReadOnlyList<LeaveBalance>)balances);
            });
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        hrClient
            .Setup(item => item.GetLeaveTypeAsync(leaveType.Id, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(leaveType);
        hrClient
            .Setup(item => item.GetHolidaysAsync(
                new DateOnly(2026, 12, 31),
                new DateOnly(2027, 1, 4),
                "Bearer token",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([new HrHoliday(1, new DateOnly(2027, 1, 1), "New Year")]);
        hrClient
            .Setup(item => item.GetLeavePoliciesAsync(2026, It.IsAny<DateOnly>(), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync((int year, DateOnly asOfDate, string authorization, CancellationToken cancellationToken) =>
                EffectiveForHr(year, asOfDate, [
                new HrLeavePolicy(1, 4, "ANNUAL", "Annual leave", 2026, 12m, new DateOnly(2026, 1, 1)),
                new HrLeavePolicy(3, 4, "ANNUAL", "Annual leave", 2026, 13m, new DateOnly(2026, 10, 28))]));
        hrClient
            .Setup(item => item.GetLeavePoliciesAsync(2027, It.IsAny<DateOnly>(), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync((int year, DateOnly asOfDate, string authorization, CancellationToken cancellationToken) =>
                EffectiveForHr(year, asOfDate, [
                // Dữ liệu legacy có EffectiveFrom trước năm policy phải bị bỏ qua.
                new HrLeavePolicy(99, 4, "ANNUAL", "Annual leave", 2027, 99m, new DateOnly(2026, 11, 18)),
                new HrLeavePolicy(2, 4, "ANNUAL", "Annual leave", 2027, 15m, new DateOnly(2027, 1, 1)),
                new HrLeavePolicy(4, 4, "ANNUAL", "Annual leave", 2027, 18m, new DateOnly(2027, 12, 1))]));
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.Zero)));

        var result = await service.CreateAsync(
            employeeId,
            "Bearer token",
            new CreateLeaveRequest(4, new DateOnly(2026, 12, 31), new DateOnly(2027, 1, 4), "  Family event  "));

        Assert.Equal(2m, result.TotalDays);
        Assert.Equal("Family event", result.Reason);
        Assert.Equal(managerId, result.ApproverId);
        Assert.Equal(2, result.Balances.Count);
        Assert.Equal([2026, 2027], result.Balances.Select(balance => balance.Year));
        repository.Verify(
            item => item.CreateAsync(
                It.Is<LeaveRequest>(request =>
                    request.DepartmentId == 7 &&
                    request.EmployeeId == employeeId &&
                    request.Status == LeaveRequestStatus.Pending),
                It.Is<IReadOnlyList<AnnualLeaveAllocation>>(allocations =>
                    allocations.Count == 2 &&
                    allocations[0].Days == 1m &&
                    allocations[0].Entitled == 12m &&
                    allocations[0].PolicyVersionId == 1 &&
                    allocations[1].Days == 1m &&
                    allocations[1].Entitled == 15m &&
                    allocations[1].PolicyVersionId == 2),
                It.IsAny<LeaveRequestHistory>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Đơn được tạo sau ngày policy mới có hiệu lực phải sử dụng policy mới,
// kể cả khi ngày nghỉ nằm trong tương lai.
[Fact]
public async Task CreateAsync_UsesPolicyEffectiveOnCreationDate()
{
    var employeeId = Guid.NewGuid();
    var managerId = Guid.NewGuid();

    var employee = new HrEmployeeSnapshot(
        employeeId, "E1", "Employee", "Employee", true, 7, managerId);

    var leaveType = new HrLeaveType(
        1, "ANNUAL", "Annual leave", true, true, true);

    var repository = new Mock<ILeaveRequestRepository>();
    var hrClient = new Mock<ILeaveHrClient>();

    // Mô phỏng lưu đơn và allocation vào repository.
    repository
        .Setup(item => item.CreateAsync(
            It.IsAny<LeaveRequest>(),
            It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
            It.IsAny<LeaveRequestHistory>(),
            It.IsAny<CancellationToken>()))
        .ReturnsAsync((
            LeaveRequest request,
            IReadOnlyList<AnnualLeaveAllocation> allocations,
            LeaveRequestHistory _,
            CancellationToken _) =>
        {
            var balances = allocations.Select(allocation => new LeaveBalance
            {
                EmployeeId = employeeId,
                LeaveTypeId = leaveType.Id,
                Year = allocation.Year,
                Entitled = allocation.Entitled,
                Pending = allocation.Days
            }).ToArray();

            return (request, (IReadOnlyList<LeaveBalance>)balances);
        });

    hrClient
        .Setup(item => item.GetEmployeeAsync(
            employeeId, "Bearer token", It.IsAny<CancellationToken>()))
        .ReturnsAsync(employee);

    hrClient
        .Setup(item => item.GetLeaveTypeAsync(
            leaveType.Id, "Bearer token", It.IsAny<CancellationToken>()))
        .ReturnsAsync(leaveType);

    // 10/05/2027 là thứ Hai, không phải ngày lễ.
    hrClient
        .Setup(item => item.GetHolidaysAsync(
            new DateOnly(2027, 5, 10),
            new DateOnly(2027, 5, 10),
            "Bearer token",
            It.IsAny<CancellationToken>()))
        .ReturnsAsync([]);

    // HR trả về ba phiên bản chính sách.
    hrClient
        .Setup(item => item.GetLeavePoliciesAsync(
            2027,
            It.IsAny<DateOnly>(),
            "Bearer token",
            It.IsAny<CancellationToken>()))
        .ReturnsAsync((
            int year,
            DateOnly asOfDate,
            string authorization,
            CancellationToken cancellationToken) =>
            EffectiveForHr(year, asOfDate, [
                new HrLeavePolicy(
                    3004, 1, "ANNUAL", "Annual leave",
                    2027, 10m, new DateOnly(2027, 1, 1)),

                new HrLeavePolicy(
                    3003, 1, "ANNUAL", "Annual leave",
                    2027, 10m, new DateOnly(2027, 3, 1)),

                new HrLeavePolicy(
                    3006, 1, "ANNUAL", "Annual leave",
                    2027, 12m, new DateOnly(2027, 4, 1))
            ]));

    // Giả lập ngày tạo đơn là 02/04/2027.
    var service = new LeaveRequestService(
        repository.Object,
        hrClient.Object,
        new FixedTimeProvider(
            new DateTimeOffset(2027, 4, 2, 0, 0, 0, TimeSpan.Zero)));

    // Ngày nghỉ là 10/05/2027.
    var result = await service.CreateAsync(
        employeeId,
        "Bearer token",
        new CreateLeaveRequest(
            1,
            new DateOnly(2027, 5, 10),
            new DateOnly(2027, 5, 10),
            "Policy version test"));

    Assert.Equal(1m, result.TotalDays);
    Assert.Equal(LeaveRequestStatus.Pending, result.Status);

    // Xác nhận HR được hỏi chính sách tại ngày tạo đơn 02/04/2027.
    hrClient.Verify(
        item => item.GetLeavePoliciesAsync(
            2027,
            new DateOnly(2027, 4, 2),
            "Bearer token",
            It.IsAny<CancellationToken>()),
        Times.Once);

    // Xác nhận allocation lưu PolicyVersionId 3006 và định mức 12 ngày.
    repository.Verify(
        item => item.CreateAsync(
            It.Is<LeaveRequest>(request =>
                request.EmployeeId == employeeId &&
                request.StartDate == new DateOnly(2027, 5, 10) &&
                request.Status == LeaveRequestStatus.Pending),
            It.Is<IReadOnlyList<AnnualLeaveAllocation>>(allocations =>
                allocations.Count == 1 &&
                allocations[0].Year == 2027 &&
                allocations[0].Days == 1m &&
                allocations[0].Entitled == 12m &&
                allocations[0].PolicyVersionId == 3006),
            It.IsAny<LeaveRequestHistory>(),
            It.IsAny<CancellationToken>()),
        Times.Once);
}
    // Khoảng ngày không hợp lệ phải bị chặn trước khi gọi HR để tránh request dependency thừa.
    [Fact]
    public async Task CreateAsync_RejectsInvalidDateRangeBeforeCallingHr()
    {
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(
            new Mock<ILeaveRequestRepository>().Object,
            hrClient.Object,
            TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.CreateAsync(
                Guid.NewGuid(),
                "Bearer token",
                new CreateLeaveRequest(4, new DateOnly(2026, 2, 2), new DateOnly(2026, 2, 1), "reason")));

        hrClient.VerifyNoOtherCalls();
    }

    // Ngày bắt đầu đã qua theo business date Việt Nam phải bị từ chối trước khi gọi HR.
    [Fact]
    public async Task CreateAsync_RejectsPastStartDateBeforeCallingHr()
    {
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(
            new Mock<ILeaveRequestRepository>().Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.Zero)));

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.CreateAsync(
                Guid.NewGuid(),
                "******",
                new CreateLeaveRequest(4, new DateOnly(2026, 10, 26), new DateOnly(2026, 10, 28), "reason")));

        hrClient.VerifyNoOtherCalls();
    }

    // Khoảng ngày lọc calendar không hợp lệ phải bị chặn trước khi truy vấn repository.
    [Fact]
    public async Task GetVisibleAsync_RejectsInvalidDateRangeBeforeCallingRepository()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var service = new LeaveRequestService(
            repository.Object,
            new Mock<ILeaveHrClient>().Object,
            TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetVisibleAsync(
                Guid.NewGuid(),
                "Bearer test",
                ManagerAccess(),
                calendarOnly: true,
                from: new DateOnly(2026, 2, 2),
                to: new DateOnly(2026, 2, 1)));

        repository.VerifyNoOtherCalls();
    }

    // Calendar yêu cầu cả from và to; thiếu một trong hai không được tự suy diễn khoảng ngày.
    [Fact]
    public async Task GetVisibleAsync_CalendarRequiresBothDateBounds()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetVisibleAsync(
                Guid.NewGuid(),
                "Bearer test",
                ManagerAccess(),
                calendarOnly: true,
                from: null,
                to: new DateOnly(2026, 2, 1)));

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetVisibleAsync(
                Guid.NewGuid(),
                "Bearer test",
                ManagerAccess(),
                calendarOnly: true,
                from: new DateOnly(2026, 2, 1),
                to: null));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    // Giới hạn calendar tối đa 62 ngày để tránh truy vấn/phản hồi quá rộng.
    [Fact]
    public async Task GetVisibleAsync_CalendarRejectsRangesLongerThan62Days()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetVisibleAsync(
                Guid.NewGuid(),
                "Bearer test",
                ManagerAccess(),
                calendarOnly: true,
                from: new DateOnly(2026, 1, 1),
                to: new DateOnly(2026, 3, 4)));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    // Nhân viên inactive không được tạo đơn nghỉ.
    [Fact]
    public async Task CreateAsync_RejectsInactiveEmployee()
    {
        var employeeId = Guid.NewGuid();
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", false, 1, null));
        var service = new LeaveRequestService(
            new Mock<ILeaveRequestRepository>().Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.Zero)));

        await Assert.ThrowsAsync<LeaveConflictException>(() =>
            service.CreateAsync(
                employeeId,
                "Bearer token",
                new CreateLeaveRequest(4, new DateOnly(2026, 10, 28), new DateOnly(2026, 10, 28), "reason")));

        hrClient.Verify(
            item => item.GetLeaveTypeAsync(It.IsAny<int>(), It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // HR không khả dụng thì Leave phải fail closed và không lưu request/balance/history.
    [Fact]
    public async Task CreateAsync_DoesNotPersistWhenHrServiceIsUnavailable()
    {
        var employeeId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer test", It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DependencyUnavailableException("HR service"));
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.Zero)));

        await Assert.ThrowsAsync<DependencyUnavailableException>(() =>
            service.CreateAsync(
                employeeId,
                "Bearer test",
                new CreateLeaveRequest(4, new DateOnly(2026, 10, 28), new DateOnly(2026, 10, 28), "reason")));

        repository.Verify(
            item => item.CreateAsync(
                It.IsAny<LeaveRequest>(),
                It.IsAny<IReadOnlyList<AnnualLeaveAllocation>>(),
                It.IsAny<LeaveRequestHistory>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    // Chỉ đúng người duyệt được xác minh từ HR mới được approve/reject request.
    [Theory]
    [InlineData(true, LeaveRequestStatus.Approved)]
    [InlineData(false, LeaveRequestStatus.Rejected)]
    public async Task DecideAsync_RequiresAssignedManagerAndTransitionsRequest(
        bool approve,
        LeaveRequestStatus expectedStatus)
    {
        var actorId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            ApproverId = actorId,
            Status = LeaveRequestStatus.Pending
        };
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        repository
            .Setup(item => item.TransitionAsync(
                request.Id,
                actorId,
                It.IsAny<LeaveAccess>(),
                expectedStatus,
                "Reviewed",
                It.IsAny<DateTime>(),
                (Guid?)actorId,
                It.IsAny<CancellationToken>(),
                null))
            .ReturnsAsync(() =>
            {
                request.Status = expectedStatus;
                return (request, (IReadOnlyList<LeaveBalance>)[]);
            });
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 1, actorId));
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.DecideAsync(
            actorId,
            "Bearer manager",
            request.Id,
            approve,
            ManagerAccess(),
            " Reviewed ");

        Assert.Equal(expectedStatus, result.Status);
        repository.Verify(
            item => item.TransitionAsync(
                request.Id,
                actorId,
                It.IsAny<LeaveAccess>(),
                expectedStatus,
                "Reviewed",
                It.IsAny<DateTime>(),
                (Guid?)actorId,
                It.IsAny<CancellationToken>(),
                null),
            Times.Once);
        hrClient.Verify(
            item => item.GetEmployeeAsync(employeeId, "Bearer manager", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Manager không còn là quản lý hiện tại của nhân viên phải bị từ chối dù request lưu snapshot cũ.
    [Fact]
    public async Task DecideAsync_RejectsManagerWhoIsNoLongerTheEmployeesManager()
    {
        var actorId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            ApproverId = actorId, // stale snapshot: the employee has since been reassigned
            Status = LeaveRequestStatus.Pending
        };
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 1, Guid.NewGuid()));
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
            service.DecideAsync(actorId, "Bearer manager", request.Id, approve: true, ManagerAccess(), note: null));

        AssertNoTransition(repository);
    }

    // Nhân viên inactive không thể được xử lý đơn chỉ dựa trên approver snapshot còn khớp.
    [Fact]
    public async Task DecideAsync_RejectsInactiveEmployeeEvenWhenManagerSnapshotMatches()
    {
        var actorId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            ApproverId = actorId,
            Status = LeaveRequestStatus.Pending
        };
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetEmployeeAsync(employeeId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", false, 1, actorId));
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
            service.DecideAsync(actorId, "Bearer manager", request.Id, approve: true, ManagerAccess(), note: null));

        AssertNoTransition(repository);
    }

    // Manager mới theo reporting line hiện tại vẫn được quyết định dù ApproverId lúc tạo đơn đã cũ.
    [Fact]
    public async Task DecideAsync_AllowsNewManagerAfterReassignmentEvenWhenSnapshotIsStale()
    {
        var newManagerId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            ApproverId = Guid.NewGuid(), // previous manager
            Status = LeaveRequestStatus.Pending
        };
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        repository
            .Setup(item => item.TransitionAsync(
                request.Id,
                newManagerId,
                It.IsAny<LeaveAccess>(),
                LeaveRequestStatus.Approved,
                null,
                It.IsAny<DateTime>(),
                (Guid?)newManagerId,
                It.IsAny<CancellationToken>(),
                null))
            .ReturnsAsync(() =>
            {
                request.Status = LeaveRequestStatus.Approved;
                return (request, (IReadOnlyList<LeaveBalance>)[]);
            });
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 1, newManagerId));
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.DecideAsync(
            newManagerId, "Bearer manager", request.Id, approve: true, ManagerAccess(), note: null);

        Assert.Equal(LeaveRequestStatus.Approved, result.Status);
    }

    // Không cho phép employee/manager tự phê duyệt đơn của chính mình, kể cả có global scope.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DecideAsync_RejectsDecidingYourOwnRequest(bool hasGlobalAccess)
    {
        var actorId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = actorId,
            ApproverId = actorId,
            Status = LeaveRequestStatus.Pending
        };
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
            service.DecideAsync(
                actorId,
                "Bearer token",
                request.Id,
                approve: true,
                hasGlobalAccess ? GlobalAccess() : ManagerAccess(),
                note: null));

        hrClient.VerifyNoOtherCalls();
        AssertNoTransition(repository);
    }

    // Khoảng nghỉ quá một năm bị chặn sớm để giới hạn số policy/holiday cần truy vấn.
    [Fact]
    public async Task CreateAsync_RejectsRangeLongerThanOneYearBeforeCallingHr()
    {
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(
            new Mock<ILeaveRequestRepository>().Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 10, 27, 0, 0, 0, TimeSpan.Zero)));

        var exception = await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.CreateAsync(
                Guid.NewGuid(),
                "Bearer token",
                new CreateLeaveRequest(4, new DateOnly(2026, 11, 1), new DateOnly(9999, 12, 31), "reason")));

        Assert.True(exception.Errors.ContainsKey("endDate"));
        hrClient.VerifyNoOtherCalls();
    }

    // Scope Self chỉ cần kiểm tra ownership; không cần gọi HR để xác định team.
    [Fact]
    public async Task GetVisibleByIdAsync_SelfScopeReturnsOwnRequestWithoutCallingHr()
    {
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            LeaveTypeId = 2,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 1)
        };
        request.Histories.Add(new LeaveRequestHistory
        {
            Id = Guid.NewGuid(),
            LeaveRequestId = request.Id,
            ActorId = employeeId,
            Action = "Created",
            ToStatus = LeaveRequestStatus.Pending,
            CreatedAtUtc = DateTime.UtcNow
        });
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetVisibleByIdAsync(
                employeeId,
                request.Id,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((request, (IReadOnlyList<LeaveBalance>)[]));
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetVisibleByIdAsync(
            employeeId, "Bearer employee", request.Id, access);

        Assert.Equal(request.Id, result.Id);
        var historyItems = result.History
            ?? throw new InvalidOperationException("API chi tiết phải trả danh sách lịch sử.");
        var history = Assert.Single(historyItems);
        Assert.Equal("Created", history.Action);
        Assert.Equal(employeeId, history.ActorId);
        hrClient.VerifyNoOtherCalls();
        repository.Verify(item => item.GetVisibleByIdAsync(
            employeeId, request.Id, access,
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Scope Team phải lấy danh sách thành viên hiện tại từ HR trước khi truy vấn đơn.
    [Fact]
    public async Task GetVisibleByIdAsync_TeamScopeResolvesCurrentTeamFromHr()
    {
        var managerId = Guid.NewGuid();
        var teamEmployeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = teamEmployeeId,
            LeaveTypeId = 2,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 1)
        };
        var access = ManagerAccess();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetVisibleByIdAsync(
                managerId,
                request.Id,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamEmployeeId)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((request, (IReadOnlyList<LeaveBalance>)[]));
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetTeamEmployeeIdsAsync(
                managerId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync([teamEmployeeId]);
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetVisibleByIdAsync(
            managerId, "Bearer manager", request.Id, access);

        Assert.Equal(request.Id, result.Id);
        hrClient.Verify(item => item.GetTeamEmployeeIdsAsync(
            managerId, "Bearer manager", It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.GetVisibleByIdAsync(
            managerId, request.Id, access,
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamEmployeeId)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Scope All không cần tra cứu reporting line ở HR.
    [Fact]
    public async Task GetVisibleByIdAsync_AllScopeDoesNotCallHr()
    {
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = Guid.NewGuid(),
            LeaveTypeId = 2,
            StartDate = new DateOnly(2026, 12, 1),
            EndDate = new DateOnly(2026, 12, 1)
        };
        var access = GlobalAccess();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetVisibleByIdAsync(
                employeeId,
                request.Id,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((request, (IReadOnlyList<LeaveBalance>)[]));
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetVisibleByIdAsync(
            employeeId, "Bearer hr", request.Id, access);

        Assert.Equal(request.Id, result.Id);
        hrClient.VerifyNoOtherCalls();
    }

    // Thiếu permission thì từ chối ngay, không gọi HR hoặc database.
    [Fact]
    public async Task GetVisibleByIdAsync_RejectsMissingPermissionBeforeCallingHrOrRepository()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() => service.GetVisibleByIdAsync(
            Guid.NewGuid(), "Bearer no-permission", Guid.NewGuid(), LeaveAccess.Empty));

        hrClient.VerifyNoOtherCalls();
        repository.VerifyNoOtherCalls();
    }

    // Reject invalid search ranges before contacting HR or querying the repository.
    [Fact]
    public async Task GetVisiblePagedAsync_RejectsInvalidDateRangeBeforeCallingDependencies()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["All"])
        ]);

        await Assert.ThrowsAsync<LeaveValidationException>(() => service.GetVisiblePagedAsync(
            Guid.NewGuid(),
            "Bearer hr",
            access,
            1,
            10,
            null,
            null,
            null,
            CancellationToken.None,
            null,
            new DateOnly(2026, 12, 10),
            new DateOnly(2026, 12, 1)));

        await Assert.ThrowsAsync<LeaveValidationException>(() => service.GetVisiblePagedAsync(
            Guid.NewGuid(),
            "Bearer hr",
            access,
            1,
            10,
            null,
            null,
            null,
            CancellationToken.None,
            null,
            new DateOnly(2026, 1, 1),
            new DateOnly(2027, 1, 2)));

        hrClient.VerifyNoOtherCalls();
        repository.VerifyNoOtherCalls();
    }

    // List/calendar phải xác minh read permission trước khi gọi repository.
    [Fact]
    public async Task GetVisibleAsync_RejectsMissingReadPermissionBeforeRepository()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var service = new LeaveRequestService(
            repository.Object,
            new Mock<ILeaveHrClient>().Object,
            TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
            service.GetVisibleAsync(
                Guid.NewGuid(),
                "Bearer test",
                LeaveAccess.Empty,
                calendarOnly: false,
                from: null,
                to: null));

        repository.VerifyNoOtherCalls();
    }

    // Team filter dùng employee IDs HR trả về ở thời điểm truy vấn.
    [Fact]
    public async Task GetVisibleAsync_UsesCurrentTeamIdsFromHrForTeamScope()
    {
        var managerId = Guid.NewGuid();
        var teamEmployeeId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.ListVisibleAsync(
                managerId,
                It.Is<LeaveAccess>(access => access.CanReadSelf && access.CanReadTeam),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamEmployeeId)),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetTeamEmployeeIdsAsync(
                managerId,
                "Bearer manager",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([teamEmployeeId]);
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetVisibleAsync(
            managerId,
            "Bearer manager",
            ManagerAccess(),
            calendarOnly: false,
            from: null,
            to: null);

        Assert.Empty(result);
        hrClient.Verify(
            item => item.GetTeamEmployeeIdsAsync(
                managerId,
                "Bearer manager",
                It.IsAny<CancellationToken>()),
            Times.Once);
        repository.Verify(
            item => item.ListVisibleAsync(
                managerId,
                It.IsAny<LeaveAccess>(),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamEmployeeId)),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Scope Self không được gọi HR dư thừa để lấy team membership.
    [Fact]
    public async Task GetVisibleAsync_SelfScopeDoesNotCallHr()
    {
        var employeeId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.ListVisibleAsync(
                employeeId,
                It.IsAny<LeaveAccess>(),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);
        var selfAccess = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);

        var result = await service.GetVisibleAsync(
            employeeId,
            "Bearer employee",
            selfAccess,
            calendarOnly: false,
            from: null,
            to: null);

        Assert.Empty(result);
        hrClient.VerifyNoOtherCalls();
        repository.Verify(
            item => item.ListVisibleAsync(
                employeeId,
                selfAccess,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Scope All truy vấn trực tiếp theo phạm vi toàn cục, không cần HR team lookup.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetVisibleAsync_AllScopeDoesNotCallHr(bool alsoHasTeamScope)
    {
        var employeeId = Guid.NewGuid();
        var readScopes = alsoHasTeamScope ? new[] { "All", "Team" } : new[] { "All" };
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", readScopes)
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.ListVisibleAsync(
                employeeId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetVisibleAsync(
            employeeId,
            "Bearer global",
            access,
            calendarOnly: false,
            from: null,
            to: null);

        Assert.Empty(result);
        hrClient.VerifyNoOtherCalls();
        repository.Verify(
            item => item.ListVisibleAsync(
                employeeId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // HR team lookup lỗi thì fail closed, không chạy truy vấn với phạm vi thiếu.
    [Fact]
    public async Task GetVisibleAsync_HrTeamLookupFailureDoesNotQueryRepository()
    {
        var managerId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetTeamEmployeeIdsAsync(
                managerId,
                "Bearer manager",
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new DependencyUnavailableException("HR service"));
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<DependencyUnavailableException>(() =>
            service.GetVisibleAsync(
                managerId,
                "Bearer manager",
                ManagerAccess(),
                calendarOnly: false,
                from: null,
                to: null));

        repository.VerifyNoOtherCalls();
    }

    // Team không có thành viên truyền danh sách rỗng xuống repository, không được bỏ điều kiện lọc.
    [Fact]
    public async Task GetVisibleAsync_TeamLookupWithNoMembersPassesEmptyScopeToRepository()
    {
        var managerId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.ListVisibleAsync(
                managerId,
                It.IsAny<LeaveAccess>(),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetTeamEmployeeIdsAsync(
                managerId,
                "Bearer manager",
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetVisibleAsync(
            managerId,
            "Bearer manager",
            ManagerAccess(),
            calendarOnly: false,
            from: null,
            to: null);

        Assert.Empty(result);
        repository.Verify(
            item => item.ListVisibleAsync(
                managerId,
                It.IsAny<LeaveAccess>(),
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                false,
                null,
                null,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Người có quyền decide All lấy inbox toàn cục mà không cần gọi HR.
    [Fact]
    public async Task GetPendingAsync_ForGlobalDeciderDoesNotCallHr()
    {
        var actorId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListPendingAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetPendingAsync(actorId, "Bearer global", GlobalAccess());

        Assert.Empty(result);
        repository.Verify(item => item.ListPendingAsync(It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(
            item => item.ListPendingByEmployeesAsync(
                It.IsAny<IReadOnlyCollection<Guid>>(), It.IsAny<CancellationToken>()),
            Times.Never);
        hrClient.VerifyNoOtherCalls();
    }

    // Không có leaves.decide thì không được truy cập inbox chờ duyệt.
    [Fact]
    public async Task GetPendingAsync_RejectsCallerWithoutDecisionPermission()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
            service.GetPendingAsync(Guid.NewGuid(), "Bearer token", LeaveAccess.Empty));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    // HR/global decider được xử lý theo All scope mà không cần manager membership lookup.
    [Fact]
    public async Task DecideAsync_ForGlobalDeciderDoesNotCallHr()
    {
        var actorId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            ApproverId = Guid.NewGuid(),
            Status = LeaveRequestStatus.Pending
        };
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        repository.Setup(item => item.TransitionAsync(
                request.Id,
                actorId,
                It.IsAny<LeaveAccess>(),
                LeaveRequestStatus.Approved,
                null,
                It.IsAny<DateTime>(),
                (Guid?)null,
                It.IsAny<CancellationToken>(),
                null))
            .ReturnsAsync(() =>
            {
                request.Status = LeaveRequestStatus.Approved;
                return (request, (IReadOnlyList<LeaveBalance>)[]);
            });
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.DecideAsync(
            actorId, "Bearer global", request.Id, approve: true, GlobalAccess(), note: null);

        Assert.Equal(LeaveRequestStatus.Approved, result.Status);
        repository.Verify(item => item.TransitionAsync(
            request.Id,
            actorId,
            It.Is<LeaveAccess>(access => access.CanDecideAll),
            LeaveRequestStatus.Approved,
            null,
            It.IsAny<DateTime>(),
            (Guid?)null,
            It.IsAny<CancellationToken>(),
            null), Times.Once);
        hrClient.VerifyNoOtherCalls();
    }

    // Inbox của Manager phải dựa vào team membership hiện tại từ HR.
    [Fact]
    public async Task GetPendingAsync_ForManagerUsesCurrentTeamFromHr()
    {
        var managerId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        repository
            .Setup(item => item.ListPendingByEmployeesAsync(
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(memberId)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient
            .Setup(item => item.GetTeamEmployeeIdsAsync(managerId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync([memberId]);
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetPendingAsync(managerId, "Bearer manager", ManagerAccess());

        Assert.Empty(result);
        repository.Verify(
            item => item.ListPendingByEmployeesAsync(
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
        repository.Verify(
            item => item.ListPendingAsync(It.IsAny<CancellationToken>()),
            Times.Never);
        hrClient.Verify(
            item => item.GetTeamEmployeeIdsAsync(managerId, "Bearer manager", It.IsAny<CancellationToken>()),
            Times.Once);
    }

    // Thiếu decision permission thì summary không gọi HR/repository.
    [Fact]
    public async Task GetSummaryAsync_RejectsCallerWithoutDecisionPermissionBeforeCallingDependencies()
    {
        var actorId = Guid.NewGuid();
        var readOnly = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);

        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveForbiddenException>(() =>
            service.GetSummaryAsync(actorId, "Bearer token", readOnly));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }


    [Fact]
    public async Task GetSummaryAsync_ForwardsDateRangeToRepository()
    {
        var actorId = Guid.NewGuid();
        var from = new DateOnly(2026, 12, 9);
        var to = new DateOnly(2026, 12, 20);
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["All"]),
            new LeavePermissionGrant("leaves.decide", ["All"])
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetSummaryAsync(
                actorId,
                access,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>(),
                from,
                to))
            .ReturnsAsync((Pending: 2, Approved: 5, Rejected: 2, Cancelled: 3, Total: 11));
        repository.Setup(item => item.GetEmployeeCountsAsync(
                actorId,
                access,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>(),
                from,
                to))
            .ReturnsAsync((Pending: 2, Approved: 4, Rejected: 1, Cancelled: 3, Total: 8));

        var service = new LeaveRequestService(
            repository.Object,
            new Mock<ILeaveHrClient>().Object,
            TimeProvider.System);

        var result = await service.GetSummaryAsync(
            actorId, "Bearer actor", access, CancellationToken.None, from, to);

        Assert.Equal(new LeaveRequestSummaryResponse(2, 5, 11, 2, 4, 1, 3, 8, 2, 3), result);
        repository.Verify(item => item.GetSummaryAsync(
            actorId,
            access,
            It.IsAny<IReadOnlyCollection<Guid>>(),
            It.IsAny<CancellationToken>(),
            from,
            to), Times.Once);
    }

    [Fact]
    public async Task GetSummaryAsync_ForwardsStatusFilterToRepository()
    {
        var actorId = Guid.NewGuid();
        var access = GlobalAccess();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetSummaryAsync(
                actorId,
                access,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>(),
                null,
                null,
                LeaveRequestStatus.Cancelled))
            .ReturnsAsync((Pending: 0, Approved: 0, Rejected: 0, Cancelled: 3, Total: 3));
        repository.Setup(item => item.GetEmployeeCountsAsync(
                actorId,
                access,
                It.IsAny<IReadOnlyCollection<Guid>>(),
                It.IsAny<CancellationToken>(),
                null,
                null,
                LeaveRequestStatus.Cancelled))
            .ReturnsAsync((Pending: 0, Approved: 0, Rejected: 0, Cancelled: 1, Total: 1));

        var service = new LeaveRequestService(
            repository.Object,
            new Mock<ILeaveHrClient>().Object,
            TimeProvider.System);

        var result = await service.GetSummaryAsync(
            actorId, "Bearer actor", access, CancellationToken.None,
            statusText: "Cancelled");

        Assert.Equal(new LeaveRequestSummaryResponse(0, 0, 3, 0, 0, 0, 1, 1, 0, 3), result);
        repository.Verify(item => item.GetSummaryAsync(
            actorId,
            access,
            It.IsAny<IReadOnlyCollection<Guid>>(),
            It.IsAny<CancellationToken>(),
            null,
            null,
            LeaveRequestStatus.Cancelled), Times.Once);
    }

    [Fact]
    public async Task GetSummaryAsync_RejectsInvalidStatusBeforeCallingRepository()
    {
        var actorId = Guid.NewGuid();
        var repository = new Mock<ILeaveRequestRepository>();
        var service = new LeaveRequestService(
            repository.Object,
            new Mock<ILeaveHrClient>().Object,
            TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetSummaryAsync(
                actorId, "Bearer actor", GlobalAccess(), CancellationToken.None,
                statusText: "Archived"));

        repository.VerifyNoOtherCalls();
    }

    // Caller chỉ có quyền decide nhận Pending count; các thống kê cần read scope phải để null.
    [Fact]
    public async Task GetSummaryAsync_DecisionOnlyCallerReceivesPendingCountAndNoReadMetrics()
    {
        var actorId = Guid.NewGuid();
        var teamMemberId = Guid.NewGuid();
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetSummaryAsync(
                actorId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamMemberId)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pending: 2, Approved: 0, Rejected: 0, Cancelled: 0, Total: 0));
        repository.Setup(item => item.GetEmployeeCountsAsync(
                actorId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamMemberId)),
                It.IsAny<CancellationToken>(),
                null,
                null,
                null))
            .ReturnsAsync((Pending: 2, Approved: 0, Rejected: 0, Cancelled: 0, Total: 2));

        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetTeamEmployeeIdsAsync(
                actorId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync([teamMemberId]);

        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetSummaryAsync(actorId, "Bearer manager", access);

        Assert.Equal(new LeaveRequestSummaryResponse(2, null, null, 2, null, null, null, 2, null, null), result);
        hrClient.Verify(item => item.GetTeamEmployeeIdsAsync(
            actorId, "Bearer manager", It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.GetSummaryAsync(
            actorId,
            access,
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamMemberId)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Team membership được lấy từ HR; Pending và Approved/Total phải áp dụng đúng scope riêng.
    [Fact]
    public async Task GetSummaryAsync_UsesCurrentTeamAndKeepsReadAndDecisionScopesSeparate()
    {
        var actorId = Guid.NewGuid();
        var teamMemberId = Guid.NewGuid();
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["All"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetSummaryAsync(
                actorId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamMemberId)),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pending: 2, Approved: 5, Rejected: 1, Cancelled: 2, Total: 11));
        repository.Setup(item => item.GetEmployeeCountsAsync(
                actorId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamMemberId)),
                It.IsAny<CancellationToken>(),
                null,
                null,
                null))
            .ReturnsAsync((Pending: 2, Approved: 5, Rejected: 1, Cancelled: 2, Total: 9));

        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetTeamEmployeeIdsAsync(
                actorId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync([teamMemberId]);

        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetSummaryAsync(actorId, "Bearer manager", access);

        Assert.Equal(new LeaveRequestSummaryResponse(2, 5, 11, 2, 5, 1, 2, 9, 1, 2), result);
        hrClient.Verify(item => item.GetTeamEmployeeIdsAsync(
            actorId, "Bearer manager", It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.GetSummaryAsync(
            actorId,
            access,
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamMemberId)),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    // Các global scope xử lý trực tiếp mà không cần truy vấn HR team.
    [Fact]
    public async Task GetSummaryAsync_GlobalScopesDoNotCallHr()
    {
        var actorId = Guid.NewGuid();
        var access = GlobalAccess();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.GetSummaryAsync(
                actorId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Pending: 3, Approved: 7, Rejected: 4, Cancelled: 5, Total: 15));
        repository.Setup(item => item.GetEmployeeCountsAsync(
                actorId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                It.IsAny<CancellationToken>(),
                null,
                null,
                null))
            .ReturnsAsync((Pending: 3, Approved: 7, Rejected: 2, Cancelled: 3, Total: 12));

        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        var result = await service.GetSummaryAsync(actorId, "Bearer hr", access);

        Assert.Equal(new LeaveRequestSummaryResponse(3, 7, 15, 3, 7, 2, 3, 12, 4, 5), result);
        hrClient.VerifyNoOtherCalls();
    }

    private static void AssertNoTransition(Mock<ILeaveRequestRepository> repository) =>
        repository.Verify(
            item => item.TransitionAsync(
                It.IsAny<Guid>(),
                It.IsAny<Guid>(),
                It.IsAny<LeaveAccess>(),
                It.IsAny<LeaveRequestStatus>(),
                It.IsAny<string?>(),
                It.IsAny<DateTime>(),
                It.IsAny<Guid?>(),
                It.IsAny<CancellationToken>(),
                null),
            Times.Never);

    // Approve/reject lấy policy version có hiệu lực tại ngày xử lý và truyền quota mới vào cùng transaction.
    [Fact]
    public async Task DecideAsync_RefreshesCurrentPolicyBeforeTransition()
    {
        var actorId = Guid.NewGuid();
        var employeeId = Guid.NewGuid();
        var request = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            LeaveTypeId = 4,
            Status = LeaveRequestStatus.Pending,
            YearAllocations =
            [
                new LeaveRequestYearAllocation
                {
                    LeaveRequestId = Guid.NewGuid(),
                    Year = 2027,
                    Days = 2m
                }
            ]
        };
        var updatedRequest = new LeaveRequest
        {
            Id = request.Id,
            EmployeeId = employeeId,
            LeaveTypeId = 4,
            Status = LeaveRequestStatus.Rejected
        };
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        repository
            .Setup(item => item.GetForDecisionAsync(request.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(request);
        hrClient
            .Setup(item => item.GetEmployeeAsync(employeeId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync(new HrEmployeeSnapshot(employeeId, "E1", "Employee", "Employee", true, 1, actorId));
        hrClient
            .Setup(item => item.GetLeavePoliciesAsync(2027, It.IsAny<DateOnly>(), "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync((int year, DateOnly asOfDate, string authorization, CancellationToken cancellationToken) =>
                EffectiveForHr(year, asOfDate, [
                new HrLeavePolicy(51, 4, "ANNUAL", "Annual leave", 2027, 15m, new DateOnly(2027, 1, 1)),
                new HrLeavePolicy(52, 4, "ANNUAL", "Annual leave", 2027, 8m, new DateOnly(2027, 11, 17)),
                new HrLeavePolicy(53, 4, "ANNUAL", "Annual leave", 2027, 20m, new DateOnly(2027, 11, 20))]));
        repository
            .Setup(item => item.TransitionAsync(
                request.Id,
                actorId,
                It.IsAny<LeaveAccess>(),
                LeaveRequestStatus.Rejected,
                "No coverage",
                It.IsAny<DateTime>(),
                (Guid?)actorId,
                It.IsAny<CancellationToken>(),
                It.Is<IReadOnlyList<LeaveBalanceEntitlement>>(values =>
                    values.Count == 1 &&
                    values[0] == new LeaveBalanceEntitlement(4, 8m, 2027))))
            .ReturnsAsync((updatedRequest, (IReadOnlyList<LeaveBalance>)[]));
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2027, 11, 18, 2, 0, 0, TimeSpan.Zero)));

        var result = await service.DecideAsync(
            actorId,
            "Bearer manager",
            request.Id,
            approve: false,
            ManagerAccess(),
            " No coverage ");

        Assert.Equal(LeaveRequestStatus.Rejected, result.Status);
        repository.Verify(item => item.TransitionAsync(
            request.Id,
            actorId,
            It.IsAny<LeaveAccess>(),
            LeaveRequestStatus.Rejected,
            "No coverage",
            It.IsAny<DateTime>(),
            (Guid?)actorId,
            It.IsAny<CancellationToken>(),
            It.Is<IReadOnlyList<LeaveBalanceEntitlement>>(values =>
                values.Count == 1 &&
                values[0] == new LeaveBalanceEntitlement(4, 8m, 2027))),
            Times.Once);
    }

    // Pending cancellation refreshes the current HR quota and passes it to the balance transaction.
    [Fact]
    public async Task CancelAsync_RecordsEmployeeCancellationAndRefreshesPolicyWhenNeeded()
    {
        var employeeId = Guid.NewGuid();
        var pendingRequest = new LeaveRequest
        {
            Id = Guid.NewGuid(),
            EmployeeId = employeeId,
            LeaveTypeId = 4,
            Status = LeaveRequestStatus.Pending,
            YearAllocations =
            [
                new LeaveRequestYearAllocation
                {
                    LeaveRequestId = Guid.NewGuid(),
                    Year = 2027,
                    Days = 2m
                }
            ]
        };
        var cancelledRequest = new LeaveRequest
        {
            Id = pendingRequest.Id,
            EmployeeId = employeeId,
            LeaveTypeId = 4,
            Status = LeaveRequestStatus.Cancelled
        };
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        repository
            .Setup(item => item.GetForDecisionAsync(pendingRequest.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pendingRequest);
        hrClient
            .Setup(item => item.GetLeavePoliciesAsync(2027, It.IsAny<DateOnly>(), "Bearer employee", It.IsAny<CancellationToken>()))
            .ReturnsAsync((int year, DateOnly asOfDate, string authorization, CancellationToken cancellationToken) =>
                EffectiveForHr(year, asOfDate, [
                new HrLeavePolicy(41, 4, "ANNUAL", "Annual leave", 2027, 12m, new DateOnly(2027, 1, 1)),
                new HrLeavePolicy(42, 4, "ANNUAL", "Annual leave", 2027, 8m, new DateOnly(2027, 11, 17)),
                new HrLeavePolicy(43, 4, "ANNUAL", "Annual leave", 2027, 20m, new DateOnly(2027, 11, 20))]));
        repository
            .Setup(item => item.CancelAsync(
                employeeId,
                pendingRequest.Id,
                "Changed plans",
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>(),
                It.Is<IReadOnlyList<LeaveBalanceEntitlement>>(values =>
                    values.Count == 1 &&
                    values[0] == new LeaveBalanceEntitlement(4, 8m, 2027))))
            .ReturnsAsync((cancelledRequest, (IReadOnlyList<LeaveBalance>)[]));
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2027, 11, 18, 2, 0, 0, TimeSpan.Zero)));

        var result = await service.CancelAsync(
            employeeId,
            "Bearer employee",
            pendingRequest.Id,
            " Changed plans ");

        Assert.Equal(LeaveRequestStatus.Cancelled, result.Status);
        repository.Verify(
            item => item.CancelAsync(
                employeeId,
                pendingRequest.Id,
                "Changed plans",
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>(),
                It.Is<IReadOnlyList<LeaveBalanceEntitlement>>(values =>
                    values.Count == 1 &&
                    values[0] == new LeaveBalanceEntitlement(4, 8m, 2027))),
            Times.Once);
    }

    [Fact]
    public async Task CheckWindowAsync_CalculatesCalendarAndReturnsOverlappingRequests()
    {
        var employeeId = Guid.NewGuid();
        var startDate = new DateOnly(2026, 12, 2);
        var endDate = new DateOnly(2026, 12, 4);
        var holidayDate = new DateOnly(2026, 12, 3);
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);
        var overlapping = new LeaveCalendarItemResponse(
            Guid.NewGuid(), employeeId, null, 7, 1,
            startDate, startDate, 1m, "Existing request",
            LeaveRequestStatus.Pending, DateTime.UtcNow);

        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListCalendarAsync(
                employeeId, access, It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                startDate, endDate, It.IsAny<CancellationToken>()))
            .ReturnsAsync([overlapping]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetHolidaysAsync(
                startDate, endDate.AddDays(14), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new HrHoliday(1, holidayDate, "Holiday")]);

        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var result = await service.CheckWindowAsync(
            employeeId, "Bearer token", access,
            new LeaveWindowCheckRequest(startDate, null, endDate),
            CancellationToken.None);

        Assert.Equal(startDate, result.StartDate);
        Assert.Equal(endDate, result.EndDate);
        Assert.Equal(2m, result.WorkingDays);
        Assert.Equal(2m, result.WorkingDaysByYear[2026]);
        Assert.Equal(new DateOnly(2026, 12, 7), result.ReturnDate);
        Assert.Single(result.NonWorkingDays);
        Assert.Equal(holidayDate, result.NonWorkingDays[0].Date);
        Assert.Equal("HRHoliday", result.NonWorkingDays[0].Reason);
        Assert.Single(result.Overlapping);
        Assert.Equal("Pending", result.Overlapping[0].Status);
    }

    [Fact]
    public async Task CheckWindowAsync_ResolvesEndDateFromWorkingDaysUsingHrHolidays()
    {
        var employeeId = Guid.NewGuid();
        var startDate = new DateOnly(2026, 12, 2);
        var endDate = new DateOnly(2026, 12, 4);
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListCalendarAsync(
                employeeId, access, It.IsAny<IReadOnlyCollection<Guid>>(),
                startDate, endDate, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetHolidaysAsync(
                startDate, startDate.AddDays(379), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([new HrHoliday(1, new DateOnly(2026, 12, 3), "Holiday")]);

        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var result = await service.CheckWindowAsync(
            employeeId, "Bearer token", access,
            new LeaveWindowCheckRequest(startDate, 2, null),
            CancellationToken.None);

        Assert.Equal(endDate, result.EndDate);
        Assert.Equal(2m, result.WorkingDays);
        Assert.Equal(new DateOnly(2026, 12, 7), result.ReturnDate);
    }

    [Fact]
    public async Task CheckWindowAsync_AllowsPastCalendarWindowContainingOnlyWeekends()
    {
        var employeeId = Guid.NewGuid();
        var startDate = new DateOnly(2026, 11, 28);
        var endDate = new DateOnly(2026, 11, 29);
        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListCalendarAsync(
                employeeId, access, It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                startDate, endDate, It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetHolidaysAsync(
                startDate, endDate.AddDays(14), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 1, 16, 30, 0, TimeSpan.Zero)));

        var result = await service.CheckWindowAsync(
            employeeId, "Bearer token", access,
            new LeaveWindowCheckRequest(startDate, null, endDate, AllowPastDates: true));

        Assert.Equal(0m, result.WorkingDays);
        Assert.Equal(new DateOnly(2026, 11, 30), result.ReturnDate);
        Assert.Collection(
            result.NonWorkingDays,
            day => Assert.Equal("Weekend", day.Reason),
            day => Assert.Equal("Weekend", day.Reason));
        Assert.Empty(result.Overlapping);
    }

    [Fact]
    public async Task CheckWindowAsync_ReturnsWeekendDetailsWhenRangeHasNoWorkingDays()
    {
        var employeeId = Guid.NewGuid();
        var startDate = new DateOnly(2027, 1, 2);
        var endDate = new DateOnly(2027, 1, 3);
        var access = new LeaveAccess([new LeavePermissionGrant("leaves.read", ["Self"])]);
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListCalendarAsync(
                employeeId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
                startDate,
                endDate,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetHolidaysAsync(
                startDate, endDate.AddDays(14), "Bearer token", It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 8, 1, 0, 0, TimeSpan.Zero)));

        var result = await service.CheckWindowAsync(
            employeeId,
            "Bearer token",
            access,
            new LeaveWindowCheckRequest(startDate, null, endDate));

        Assert.Equal(startDate, result.StartDate);
        Assert.Equal(endDate, result.EndDate);
        Assert.Equal(0m, result.WorkingDays);
        Assert.Empty(result.WorkingDaysByYear);
        Assert.Equal(new DateOnly(2027, 1, 4), result.ReturnDate);
        Assert.Collection(
            result.NonWorkingDays,
            day => { Assert.Equal(startDate, day.Date); Assert.Equal("Weekend", day.Reason); },
            day => { Assert.Equal(endDate, day.Date); Assert.Equal("Weekend", day.Reason); });
        Assert.Empty(result.Overlapping);

        repository.Verify(item => item.ListCalendarAsync(
            employeeId, access, It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 0),
            startDate, endDate, It.IsAny<CancellationToken>()), Times.Once);
        repository.VerifyNoOtherCalls();
        hrClient.Verify(item => item.GetHolidaysAsync(
            startDate, endDate.AddDays(14), "Bearer token", It.IsAny<CancellationToken>()), Times.Once);
        hrClient.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task CheckWindowAsync_RejectsPastStartDateForLeaveProposalBeforeCallingDependencies()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(
            repository.Object,
            hrClient.Object,
            new FixedTimeProvider(new DateTimeOffset(2026, 12, 2, 16, 30, 0, TimeSpan.Zero)));

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.CheckWindowAsync(
                Guid.NewGuid(),
                "Bearer token",
                new LeaveAccess([new LeavePermissionGrant("leaves.read", ["Self"])]),
                new LeaveWindowCheckRequest(new DateOnly(2026, 12, 1), 1, null)));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    // Calendar dùng repository projection riêng, chỉ truy vấn đúng team hiện tại và khoảng ngày.
    [Fact]
    public async Task GetCalendarAsync_UsesScopedProjectionAndDateRange()
    {
        var managerId = Guid.NewGuid();
        var teamEmployeeId = Guid.NewGuid();
        var from = new DateOnly(2026, 1, 1);
        var to = new DateOnly(2026, 1, 31);
        var expected = new[]
        {
            new LeaveCalendarItemResponse(
                Guid.NewGuid(), teamEmployeeId, managerId, 7, 1,
                new DateOnly(2026, 1, 5), new DateOnly(2026, 1, 5),
                1m, "Calendar fixture", LeaveRequestStatus.Pending, DateTime.UtcNow)
        };

        var access = ManagerAccess();
        var repository = new Mock<ILeaveRequestRepository>();
        repository.Setup(item => item.ListCalendarAsync(
                managerId,
                access,
                It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamEmployeeId)),
                from,
                to,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expected);

        var hrClient = new Mock<ILeaveHrClient>();
        hrClient.Setup(item => item.GetTeamEmployeeIdsAsync(
                managerId, "Bearer manager", It.IsAny<CancellationToken>()))
            .ReturnsAsync([teamEmployeeId]);

        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);
        var result = await service.GetCalendarAsync(
            managerId, "Bearer manager", access, from, to);

        Assert.Equal(expected, result);
        repository.Verify(item => item.ListCalendarAsync(
            managerId,
            access,
            It.Is<IReadOnlyCollection<Guid>>(ids => ids.Count == 1 && ids.Contains(teamEmployeeId)),
            from,
            to,
            It.IsAny<CancellationToken>()), Times.Once);
        hrClient.Verify(item => item.GetTeamEmployeeIdsAsync(
            managerId, "Bearer manager", It.IsAny<CancellationToken>()), Times.Once);
    }

    // Calendar không gọi HR hoặc database khi thiếu khoảng ngày bắt buộc.
    [Fact]
    public async Task GetCalendarAsync_RejectsMissingDateBoundsBeforeCallingDependencies()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetCalendarAsync(
                Guid.NewGuid(), "Bearer manager", ManagerAccess(),
                from: new DateOnly(2026, 1, 1), to: null));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    // Calendar giữ giới hạn 62 ngày để tránh trả về tập dữ liệu quá rộng.
    [Fact]
    public async Task GetCalendarAsync_RejectsRangesLongerThan62Days()
    {
        var repository = new Mock<ILeaveRequestRepository>();
        var hrClient = new Mock<ILeaveHrClient>();
        var service = new LeaveRequestService(repository.Object, hrClient.Object, TimeProvider.System);

        await Assert.ThrowsAsync<LeaveValidationException>(() =>
            service.GetCalendarAsync(
                Guid.NewGuid(), "Bearer manager", ManagerAccess(),
                from: new DateOnly(2026, 1, 1), to: new DateOnly(2026, 3, 4)));

        repository.VerifyNoOtherCalls();
        hrClient.VerifyNoOtherCalls();
    }

    private static LeaveAccess ManagerAccess() =>
        new([
            new LeavePermissionGrant("leaves.read", ["Self", "Team"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);

    private static LeaveAccess GlobalAccess() =>
        new([
            new LeavePermissionGrant("leaves.read", ["All"]),
            new LeavePermissionGrant("leaves.decide", ["All"])
        ]);

    private sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
    }
}
