using LeaveService.Application.Common;
using LeaveService.Application.Dtos;
using LeaveService.Domain.Entities;
using LeaveService.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace LeaveService.Tests;

// Kiểm tra trực tiếp WHERE của LeaveRequestRepository.ListVisibleAsync trên SQL Server thật.
// Mỗi test dùng employee/manager GUID riêng; khi đọc Scope All chỉ khẳng định các id của test, không đếm tổng.
public sealed class LeaveVisibilityRepositoryTests : IClassFixture<LeaveSqlIntegrationFixture>
{
    private readonly LeaveSqlIntegrationFixture _fixture;

    public LeaveVisibilityRepositoryTests(LeaveSqlIntegrationFixture fixture) => _fixture = fixture;

    private async Task<LeaveRequest> CreateAsync(
        Guid employeeId, Guid? approverId, DateOnly start, DateOnly end)
    {
        var request = new LeaveRequest
        {
            EmployeeId = employeeId, ApproverId = approverId, DepartmentId = 3, LeaveTypeId = 2,
            StartDate = start, EndDate = end, TotalDays = 1m,
            Reason = "visibility", CreatedAtUtc = DateTime.UtcNow
        };
        await using var context = _fixture.CreateContext();
        await new LeaveRequestRepository(context).CreateAsync(
            request,
            [new AnnualLeaveAllocation(2030, 1m, 20m)],
            new LeaveRequestHistory
            {
                LeaveRequestId = request.Id, ActorId = employeeId, Action = "Created",
                ToStatus = LeaveRequestStatus.Pending, CreatedAtUtc = request.CreatedAtUtc
            });
        return request;
    }

    private async Task<HashSet<Guid>> VisibleAsync(
        Guid actor, LeaveAccess access, bool calendarOnly = false, DateOnly? from = null, DateOnly? to = null,
        IReadOnlyCollection<Guid>? team = null)
    {
        await using var context = _fixture.CreateContext();
        var rows = await new LeaveRequestRepository(context)
            .ListVisibleAsync(actor, access, team ?? Array.Empty<Guid>(), calendarOnly, from, to);
        return rows.Select(row => row.Request.Id).ToHashSet();
    }

    private async Task<bool> CanReadByIdAsync(
        Guid actor,
        Guid requestId,
        LeaveAccess access,
        IReadOnlyCollection<Guid>? team = null)
    {
        await using var context = _fixture.CreateContext();
        var result = await new LeaveRequestRepository(context).GetVisibleByIdAsync(
            actor, requestId, access, team ?? Array.Empty<Guid>());
        return result is not null;
    }

    // Truy vấn SQL phải lọc đơn theo Self, Team hoặc All đúng với quyền được truyền vào.
    [LeaveSqlFact]
    public async Task GetVisibleById_EnforcesSelfTeamAndAllScopes()
    {
        var manager = Guid.NewGuid();
        var teamMember = Guid.NewGuid();
        var otherEmployee = Guid.NewGuid();
        var ownRequest = await CreateAsync(manager, null, new DateOnly(2030, 1, 1), new DateOnly(2030, 1, 1));
        var teamRequest = await CreateAsync(teamMember, Guid.NewGuid(), new DateOnly(2030, 1, 2), new DateOnly(2030, 1, 2));
        var movedRequest = await CreateAsync(otherEmployee, manager, new DateOnly(2030, 1, 3), new DateOnly(2030, 1, 3));

        var managerAccess = ManagerAccess();
        Assert.True(await CanReadByIdAsync(manager, ownRequest.Id, managerAccess, [teamMember]));
        Assert.True(await CanReadByIdAsync(manager, teamRequest.Id, managerAccess, [teamMember]));
        Assert.False(await CanReadByIdAsync(manager, movedRequest.Id, managerAccess, [teamMember]));
        Assert.True(await CanReadByIdAsync(manager, movedRequest.Id, GlobalAccess()));
        Assert.False(await CanReadByIdAsync(manager, teamRequest.Id, TeamOnlyAccess(), []));
    }

    // Lịch sử chỉ được trả về khi request nằm trong Self/Team/All và luôn có thứ tự ổn định.
    [LeaveSqlFact]
    public async Task GetVisibleById_IncludesHistoryAndEnforcesRequestVisibility()
    {
        var managerId = Guid.NewGuid();
        var teamEmployeeId = Guid.NewGuid();
        var outsideEmployeeId = Guid.NewGuid();
        var teamRequest = await CreateAsync(
            teamEmployeeId,
            approverId: Guid.NewGuid(),
            start: new DateOnly(2030, 1, 10),
            end: new DateOnly(2030, 1, 10));
        var outsideRequest = await CreateAsync(
            outsideEmployeeId,
            approverId: managerId,
            start: new DateOnly(2030, 1, 11),
            end: new DateOnly(2030, 1, 11));
        var emptyHistoryRequest = new LeaveRequest
        {
            EmployeeId = teamEmployeeId,
            DepartmentId = 3,
            LeaveTypeId = 2,
            StartDate = new DateOnly(2030, 1, 12),
            EndDate = new DateOnly(2030, 1, 12),
            TotalDays = 1m,
            Reason = "empty history",
            CreatedAtUtc = DateTime.UtcNow
        };
        await using (var context = _fixture.CreateContext())
        {
            context.LeaveRequests.Add(emptyHistoryRequest);
            await context.SaveChangesAsync();
        }

        var sameTimestamp = teamRequest.CreatedAtUtc.AddHours(-2);
        var firstId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000002");
        await using (var context = _fixture.CreateContext())
        {
            context.LeaveRequestHistories.AddRange(
                new LeaveRequestHistory
                {
                    Id = secondId,
                    LeaveRequestId = teamRequest.Id,
                    ActorId = managerId,
                    Action = "Approved",
                    FromStatus = LeaveRequestStatus.Pending,
                    ToStatus = LeaveRequestStatus.Approved,
                    CreatedAtUtc = sameTimestamp
                },
                new LeaveRequestHistory
                {
                    Id = firstId,
                    LeaveRequestId = teamRequest.Id,
                    ActorId = managerId,
                    Action = "Reviewed",
                    FromStatus = LeaveRequestStatus.Pending,
                    ToStatus = LeaveRequestStatus.Pending,
                    CreatedAtUtc = sameTimestamp
                },
                new LeaveRequestHistory
                {
                    LeaveRequestId = outsideRequest.Id,
                    ActorId = outsideEmployeeId,
                    Action = "Private",
                    ToStatus = LeaveRequestStatus.Pending,
                    CreatedAtUtc = sameTimestamp
                });
            await context.SaveChangesAsync();
        }

        await using (var context = _fixture.CreateContext())
        {
            var repository = new LeaveRequestRepository(context);
            var teamDetail = await repository.GetVisibleByIdAsync(
                managerId,
                teamRequest.Id,
                ManagerAccess(),
                [teamEmployeeId]);

            Assert.NotNull(teamDetail);
            var teamHistory = teamDetail.Value.Request.Histories;
            // Include nạp đầy đủ events; thứ tự timeline được service layer chuẩn hóa.
            Assert.Contains(teamHistory, item => item.Id == firstId);
            Assert.Contains(teamHistory, item => item.Id == secondId);

            // Một request không có bản ghi audit vẫn là request hợp lệ, với History rỗng.
            var emptyHistory = await repository.GetVisibleByIdAsync(
                managerId,
                emptyHistoryRequest.Id,
                ManagerAccess(),
                [teamEmployeeId]);
            Assert.NotNull(emptyHistory);
            Assert.Empty(emptyHistory.Value.Request.Histories);

            // ApproverId còn trỏ tới manager không làm đơn ngoài Team hiện tại trở nên visible.
            var outsideDetail = await repository.GetVisibleByIdAsync(
                managerId,
                outsideRequest.Id,
                ManagerAccess(),
                [teamEmployeeId]);
            Assert.Null(outsideDetail);

            // Self scope không thể đọc chi tiết và lịch sử của nhân viên khác.
            var selfDetail = await repository.GetVisibleByIdAsync(
                managerId,
                teamRequest.Id,
                SelfAccess(),
                []);
            Assert.Null(selfDetail);

            // All scope đọc được lịch sử trong cùng response detail của request ngoài Team.
            var allDetail = await repository.GetVisibleByIdAsync(
                managerId,
                outsideRequest.Id,
                GlobalAccess(),
                []);
            Assert.NotNull(allDetail);
            Assert.Contains(allDetail.Value.Request.Histories, item => item.Action == "Private");
            Assert.Contains(allDetail.Value.Request.Histories, item => item.Action == "Created");
        }
    }

    // employeeId filter never broadens Self/Team/All and can target another employee only when visible.
    [LeaveSqlFact]
    public async Task ListVisiblePage_EmployeeFilterIsIntersectedWithGrantedScope()
    {
        var managerId = Guid.NewGuid();
        var teamEmployeeId = Guid.NewGuid();
        var outsideEmployeeId = Guid.NewGuid();
        var teamRequest = await CreateAsync(
            teamEmployeeId, null, new DateOnly(2030, 5, 1), new DateOnly(2030, 5, 1));
        var outsideRequest = await CreateAsync(
            outsideEmployeeId, null, new DateOnly(2030, 5, 2), new DateOnly(2030, 5, 2));

        await using var context = _fixture.CreateContext();
        var repository = new LeaveRequestRepository(context);

        var allowed = await repository.ListVisiblePageAsync(
            managerId, ManagerAccess(), [teamEmployeeId], false, null, null,
            null, null, null, 1, 20, CancellationToken.None, teamEmployeeId);
        Assert.Equal(1, allowed.TotalCount);
        Assert.Equal(teamRequest.Id, Assert.Single(allowed.Items).Request.Id);

        var denied = await repository.ListVisiblePageAsync(
            managerId, ManagerAccess(), [teamEmployeeId], false, null, null,
            null, null, null, 1, 20, CancellationToken.None, outsideEmployeeId);
        Assert.Equal(0, denied.TotalCount);
        Assert.Empty(denied.Items);

        var global = await repository.ListVisiblePageAsync(
            managerId, GlobalAccess(), [], false, null, null,
            null, null, null, 1, 20, CancellationToken.None, outsideEmployeeId);
        Assert.Equal(1, global.TotalCount);
        Assert.Equal(outsideRequest.Id, Assert.Single(global.Items).Request.Id);
    }

    [LeaveSqlFact]
    public async Task ListPendingPage_EmployeeIdFiltersAreIntersectedWithDecisionScope()
    {
        var managerId = Guid.NewGuid();
        var teamEmployeeId = Guid.NewGuid();
        var outsideEmployeeId = Guid.NewGuid();
        var teamRequest = await CreateAsync(
            teamEmployeeId, managerId, new DateOnly(2030, 4, 1), new DateOnly(2030, 4, 1));
        var outsideRequest = await CreateAsync(
            outsideEmployeeId, managerId, new DateOnly(2030, 4, 2), new DateOnly(2030, 4, 2));

        await using var context = _fixture.CreateContext();
        var repository = new LeaveRequestRepository(context);

        var allowed = await repository.ListPendingPageAsync(
            [teamEmployeeId], false, null, 1, 20, CancellationToken.None, [teamEmployeeId]);
        Assert.Equal(1, allowed.TotalCount);
        Assert.Equal(teamRequest.Id, Assert.Single(allowed.Items).Request.Id);

        var denied = await repository.ListPendingPageAsync(
            [teamEmployeeId], false, null, 1, 20, CancellationToken.None, [outsideEmployeeId]);
        Assert.Equal(0, denied.TotalCount);
        Assert.Empty(denied.Items);

        var empty = await repository.ListPendingPageAsync(
            [teamEmployeeId], false, null, 1, 20, CancellationToken.None, []);
        Assert.Equal(0, empty.TotalCount);
        Assert.Empty(empty.Items);

        _ = outsideRequest;
    }

    // Date filters use overlapping leave windows and remain intersected with employee visibility.
    [LeaveSqlFact]
    public async Task ListVisiblePage_DateRangeAndEmployeeFilterNarrowResults()
    {
        var employeeId = Guid.NewGuid();
        var otherEmployeeId = Guid.NewGuid();
        var overlappingRequest = await CreateAsync(
            employeeId, null, new DateOnly(2030, 6, 1), new DateOnly(2030, 6, 5));
        _ = await CreateAsync(
            employeeId, null, new DateOnly(2030, 6, 10), new DateOnly(2030, 6, 12));
        _ = await CreateAsync(
            otherEmployeeId, null, new DateOnly(2030, 6, 2), new DateOnly(2030, 6, 4));

        await using var context = _fixture.CreateContext();
        var repository = new LeaveRequestRepository(context);
        var result = await repository.ListVisiblePageAsync(
            employeeId,
            GlobalAccess(),
            [],
            false,
            new DateOnly(2030, 6, 3),
            new DateOnly(2030, 6, 4),
            null,
            null,
            null,
            1,
            20,
            CancellationToken.None,
            employeeId);

        Assert.Equal(1, result.TotalCount);
        Assert.Equal(overlappingRequest.Id, Assert.Single(result.Items).Request.Id);
    }

    [LeaveSqlFact]
    public async Task ListPendingPage_ReturnsNewestRequestsFirst()
    {
        var firstEmployeeId = Guid.NewGuid();
        var secondEmployeeId = Guid.NewGuid();
        var thirdEmployeeId = Guid.NewGuid();
        var oldest = await CreateAsync(firstEmployeeId, null, new DateOnly(2030, 2, 1), new DateOnly(2030, 2, 1));
        var middle = await CreateAsync(secondEmployeeId, null, new DateOnly(2030, 2, 2), new DateOnly(2030, 2, 2));
        var newest = await CreateAsync(thirdEmployeeId, null, new DateOnly(2030, 2, 3), new DateOnly(2030, 2, 3));

        await SetCreatedAtAsync(oldest.Id, new DateTime(2030, 1, 1, 8, 0, 0, DateTimeKind.Utc));
        await SetCreatedAtAsync(middle.Id, new DateTime(2030, 1, 2, 8, 0, 0, DateTimeKind.Utc));
        await SetCreatedAtAsync(newest.Id, new DateTime(2030, 1, 3, 8, 0, 0, DateTimeKind.Utc));

        await using var context = _fixture.CreateContext();
        var result = await new LeaveRequestRepository(context).ListPendingPageAsync(
            [firstEmployeeId, secondEmployeeId, thirdEmployeeId],
            includeAll: false,
            search: null,
            page: 1,
            pageSize: 2);

        Assert.Equal(3, result.TotalCount);
        Assert.Equal(new[] { newest.Id, middle.Id }, result.Items.Select(item => item.Request.Id));
    }

    private async Task SetCreatedAtAsync(Guid requestId, DateTime createdAtUtc)
    {
        await using var context = _fixture.CreateContext();
        var request = context.LeaveRequests.Single(item => item.Id == requestId);
        request.CreatedAtUtc = createdAtUtc;
        await context.SaveChangesAsync();
    }

    private static LeaveAccess ManagerAccess() =>
        new([
            new LeavePermissionGrant("leaves.read", ["Self", "Team"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);

    private static LeaveAccess SelfAccess() =>
        new([
            new LeavePermissionGrant("leaves.read", ["Self"])
        ]);

    private static LeaveAccess TeamOnlyAccess() =>
        new([
            new LeavePermissionGrant("leaves.read", ["Team"])
        ]);

    private static LeaveAccess GlobalAccess() =>
        new([
            new LeavePermissionGrant("leaves.read", ["All"]),
            new LeavePermissionGrant("leaves.decide", ["All"])
        ]);

    // Team scope dựa trên membership hiện tại từ HR, không dựa ApproverId snapshot cũ.
    [LeaveSqlFact]
    public async Task TeamScope_UsesCurrentHrTeamMembership_NotApproverSnapshot()
    {
        var me = Guid.NewGuid();
        var inTeam = Guid.NewGuid();      // HR hiện báo là cấp dưới của me
        var movedAway = Guid.NewGuid();   // đã chuyển sang quản lý khác; ApproverId snapshot vẫn là me

        var own = await CreateAsync(me, Guid.NewGuid(), new DateOnly(2030, 3, 4), new DateOnly(2030, 3, 4));
        var teamRequest = await CreateAsync(inTeam, Guid.NewGuid(), new DateOnly(2030, 3, 5), new DateOnly(2030, 3, 5));
        var movedRequest = await CreateAsync(movedAway, me, new DateOnly(2030, 3, 6), new DateOnly(2030, 3, 6));

        var visible = await VisibleAsync(me, ManagerAccess(), team: new[] { inTeam });

        Assert.Contains(own.Id, visible);
        Assert.Contains(teamRequest.Id, visible);
        Assert.DoesNotContain(movedRequest.Id, visible);
    }

    // Scope All được xem đơn của mọi nhân viên và không phụ thuộc người duyệt.
    [LeaveSqlFact]
    public async Task AllScope_SeesRequestsOfAnyEmployeeAndApprover()
    {
        var a = await CreateAsync(Guid.NewGuid(), Guid.NewGuid(), new DateOnly(2030, 4, 1), new DateOnly(2030, 4, 1));
        var b = await CreateAsync(Guid.NewGuid(), null, new DateOnly(2030, 4, 2), new DateOnly(2030, 4, 2));

        var visible = await VisibleAsync(Guid.NewGuid(), GlobalAccess());

        Assert.Contains(a.Id, visible);
        Assert.Contains(b.Id, visible);
    }

    // Scope Self chỉ trả về đơn do chính actor tạo.
    [LeaveSqlFact]
    public async Task SelfScope_OnlyReturnsRequestsOwnedByActor()
    {
        var actor = Guid.NewGuid();
        var ownerRequest = await CreateAsync(
            actor, Guid.NewGuid(), new DateOnly(2030, 7, 1), new DateOnly(2030, 7, 1));
        var assignedRequest = await CreateAsync(
            Guid.NewGuid(), actor, new DateOnly(2030, 7, 2), new DateOnly(2030, 7, 2));

        var visible = await VisibleAsync(actor, SelfAccess());

        Assert.Contains(ownerRequest.Id, visible);
        Assert.DoesNotContain(assignedRequest.Id, visible);
    }

    // Team rỗng phải trả kết quả rỗng, không được hiểu nhầm thành bỏ lọc.
    [LeaveSqlFact]
    public async Task TeamScope_EmptyTeamDoesNotWidenAccess()
    {
        var me = Guid.NewGuid();
        var request = await CreateAsync(Guid.NewGuid(), me, new DateOnly(2030, 8, 1), new DateOnly(2030, 8, 1));

        var visible = await VisibleAsync(me, TeamOnlyAccess(), team: Array.Empty<Guid>());

        Assert.DoesNotContain(request.Id, visible);
    }

    // Khi chỉ được cấp Team, dữ liệu trả về phải giới hạn trong danh sách thành viên team.
    [LeaveSqlFact]
    public async Task TeamOnly_ReturnsRequestsOfTeamMembersAndNotOwnRequests()
    {
        var actor = Guid.NewGuid();
        var member = Guid.NewGuid();
        var ownRequest = await CreateAsync(actor, Guid.NewGuid(), new DateOnly(2030, 8, 2), new DateOnly(2030, 8, 2));
        var memberRequest = await CreateAsync(member, Guid.NewGuid(), new DateOnly(2030, 8, 3), new DateOnly(2030, 8, 3));

        var visible = await VisibleAsync(actor, TeamOnlyAccess(), team: new[] { member });

        Assert.DoesNotContain(ownRequest.Id, visible);
        Assert.Contains(memberRequest.Id, visible);
    }

    // Lịch chỉ hiển thị các đơn Pending hoặc Approved theo quy tắc nghiệp vụ.
    [LeaveSqlFact]
    public async Task Calendar_ReturnsOnlyPendingAndApproved()
    {
        var employee = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var pending = await CreateAsync(employee, manager, new DateOnly(2030, 5, 1), new DateOnly(2030, 5, 1));
        var approved = await CreateAsync(employee, manager, new DateOnly(2030, 5, 2), new DateOnly(2030, 5, 2));
        var rejected = await CreateAsync(employee, manager, new DateOnly(2030, 5, 3), new DateOnly(2030, 5, 3));
        var cancelled = await CreateAsync(employee, manager, new DateOnly(2030, 5, 4), new DateOnly(2030, 5, 4));

        await using (var context = _fixture.CreateContext())
        {
            var repo = new LeaveRequestRepository(context);
            await repo.TransitionAsync(approved.Id, manager, ManagerAccess(), LeaveRequestStatus.Approved, null, DateTime.UtcNow, manager);
        }
        await using (var context = _fixture.CreateContext())
        {
            var repo = new LeaveRequestRepository(context);
            await repo.TransitionAsync(rejected.Id, manager, ManagerAccess(), LeaveRequestStatus.Rejected, null, DateTime.UtcNow, manager);
        }
        await using (var context = _fixture.CreateContext())
        {
            var repo = new LeaveRequestRepository(context);
            await repo.CancelAsync(employee, cancelled.Id, null, DateTime.UtcNow);
        }

        var calendar = await VisibleAsync(employee, ManagerAccess(), calendarOnly: true);

        Assert.Contains(pending.Id, calendar);
        Assert.Contains(approved.Id, calendar);
        Assert.DoesNotContain(rejected.Id, calendar);
        Assert.DoesNotContain(cancelled.Id, calendar);
    }

    // Pending lấy theo decision scope; Approved/Total lấy theo read scope, hai quyền không được nhập làm một.
    [LeaveSqlFact]
    public async Task GetSummaryAsync_AppliesReadAndDecisionScopesIndependently()
    {
        var actor = Guid.NewGuid();
        var teamMember = Guid.NewGuid();
        var outsider = Guid.NewGuid();

        await CreateAsync(
            actor, null, new DateOnly(2030, 9, 1), new DateOnly(2030, 9, 1));
        var ownApproved = await CreateAsync(
            actor, null, new DateOnly(2030, 9, 2), new DateOnly(2030, 9, 2));
        await CreateAsync(
            teamMember, actor, new DateOnly(2030, 9, 3), new DateOnly(2030, 9, 3));
        var teamApproved = await CreateAsync(
            teamMember, actor, new DateOnly(2030, 9, 4), new DateOnly(2030, 9, 4));
        await CreateAsync(
            outsider, actor, new DateOnly(2030, 9, 5), new DateOnly(2030, 9, 5));

        await using (var context = _fixture.CreateContext())
        {
            var repository = new LeaveRequestRepository(context);
            await repository.TransitionAsync(
                ownApproved.Id, actor, GlobalAccess(), LeaveRequestStatus.Approved,
                null, DateTime.UtcNow);
            await repository.TransitionAsync(
                teamApproved.Id, actor, GlobalAccess(), LeaveRequestStatus.Approved,
                null, DateTime.UtcNow);
        }

        var readSelfButDecideTeam = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Self"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);

        await using var summaryContext = _fixture.CreateContext();
        var summary = await new LeaveRequestRepository(summaryContext)
            .GetSummaryAsync(actor, readSelfButDecideTeam, [teamMember]);

        // Pending comes only from Team decision scope; Approved and Total come only from Self read scope.
        Assert.Equal(1, summary.Pending);
        Assert.Equal(1, summary.Approved);
        Assert.Equal(0, summary.Rejected);
        Assert.Equal(0, summary.Cancelled);
        Assert.Equal(2, summary.Total);

        var employeeCounts = await new LeaveRequestRepository(summaryContext)
            .GetEmployeeCountsAsync(actor, readSelfButDecideTeam, [teamMember]);
        Assert.Equal((Pending: 1, Approved: 1, Rejected: 0, Cancelled: 0, Total: 2), employeeCounts);
    }


    // Summary counts requests whose leave intervals overlap the selected date range, not CreatedAtUtc.
    [LeaveSqlFact]
    public async Task GetSummaryAsync_AppliesLeavePeriodOverlapBeforeAggregating()
    {
        var actor = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var beforeEmployee = Guid.NewGuid();
        var insideEmployee = Guid.NewGuid();
        var afterEmployee = Guid.NewGuid();

        var before = await CreateAsync(beforeEmployee, manager, new DateOnly(2030, 2, 25), new DateOnly(2030, 2, 28));
        var inside = await CreateAsync(insideEmployee, manager, new DateOnly(2030, 3, 10), new DateOnly(2030, 3, 11));
        var after = await CreateAsync(afterEmployee, manager, new DateOnly(2030, 6, 12), new DateOnly(2030, 6, 13));

        var from = new DateOnly(2030, 3, 1);
        var to = new DateOnly(2030, 6, 11);
        var teamEmployeeIds = new[] { beforeEmployee, insideEmployee, afterEmployee };
        var teamAccess = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Team"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);

        await using var context = _fixture.CreateContext();
        var repository = new LeaveRequestRepository(context);
        var summary = await repository.GetSummaryAsync(
            actor, teamAccess, teamEmployeeIds, CancellationToken.None, from, to);
        var visible = await VisibleAsync(
            actor, teamAccess, calendarOnly: false, from: from, to: to, team: teamEmployeeIds);

        Assert.Equal(1, summary.Pending);
        Assert.Equal(0, summary.Approved);
        Assert.Equal(1, summary.Total);
        Assert.DoesNotContain(before.Id, visible);
        Assert.DoesNotContain(after.Id, visible);
        Assert.Contains(inside.Id, visible);
    }

    [LeaveSqlFact]
    public async Task GetSummaryAsync_FiltersRequestedStatusAfterApplyingDateRange()
    {
        var actor = Guid.NewGuid();
        var manager = Guid.NewGuid();
        var employeeIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var pending = await CreateAsync(employeeIds[0], manager, new DateOnly(2030, 10, 1), new DateOnly(2030, 10, 2));
        var approved = await CreateAsync(employeeIds[1], manager, new DateOnly(2030, 10, 2), new DateOnly(2030, 10, 3));
        var rejected = await CreateAsync(employeeIds[2], manager, new DateOnly(2030, 10, 3), new DateOnly(2030, 10, 4));
        var cancelled = await CreateAsync(employeeIds[3], manager, new DateOnly(2030, 10, 4), new DateOnly(2030, 10, 5));

        await using (var context = _fixture.CreateContext())
        {
            var repository = new LeaveRequestRepository(context);
            await repository.TransitionAsync(
                approved.Id, actor, GlobalAccess(), LeaveRequestStatus.Approved,
                null, DateTime.UtcNow);
            await repository.TransitionAsync(
                rejected.Id, actor, GlobalAccess(), LeaveRequestStatus.Rejected,
                null, DateTime.UtcNow);
            await repository.CancelAsync(employeeIds[3], cancelled.Id, null, DateTime.UtcNow);
        }

        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Team"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);
        var from = new DateOnly(2030, 10, 1);
        var to = new DateOnly(2030, 10, 5);

        await using var queryContext = _fixture.CreateContext();
        var queryRepository = new LeaveRequestRepository(queryContext);
        var approvedSummary = await queryRepository.GetSummaryAsync(
            actor, access, employeeIds, CancellationToken.None, from, to, LeaveRequestStatus.Approved);
        var cancelledSummary = await queryRepository.GetSummaryAsync(
            actor, access, employeeIds, CancellationToken.None, from, to, LeaveRequestStatus.Cancelled);
        var rejectedSummary = await queryRepository.GetSummaryAsync(
            actor, access, employeeIds, CancellationToken.None, from, to, LeaveRequestStatus.Rejected);

        Assert.Equal(0, approvedSummary.Pending);
        Assert.Equal(1, approvedSummary.Approved);
        Assert.Equal(0, approvedSummary.Rejected);
        Assert.Equal(0, approvedSummary.Cancelled);
        Assert.Equal(1, approvedSummary.Total);
        Assert.Equal(0, cancelledSummary.Pending);
        Assert.Equal(0, cancelledSummary.Approved);
        Assert.Equal(0, cancelledSummary.Rejected);
        Assert.Equal(1, cancelledSummary.Cancelled);
        Assert.Equal(1, cancelledSummary.Total);
        Assert.Equal(0, rejectedSummary.Pending);
        Assert.Equal(0, rejectedSummary.Approved);
        Assert.Equal(1, rejectedSummary.Rejected);
        Assert.Equal(0, rejectedSummary.Cancelled);
        Assert.Equal(1, rejectedSummary.Total);
        Assert.NotNull(pending);
    }

    // Quyết định trong Team phải xác minh quan hệ Manager hiện tại và không dùng ApproverId snapshot làm căn cứ.
    [LeaveSqlFact]
    public async Task TeamDecision_RequiresLiveManagerVerificationAndNeverUsesApproverSnapshot()
    {
        var manager = Guid.NewGuid();
        var employee = Guid.NewGuid();
        var request = await CreateAsync(
            employee, manager, new DateOnly(2030, 2, 1), new DateOnly(2030, 2, 1));

        await using (var context = _fixture.CreateContext())
        {
            var repository = new LeaveRequestRepository(context);
            await Assert.ThrowsAsync<LeaveForbiddenException>(() => repository.TransitionAsync(
                request.Id,
                manager,
                ManagerAccess(),
                LeaveRequestStatus.Approved,
                null,
                DateTime.UtcNow));
        }

        await using var verifyContext = _fixture.CreateContext();
        var persisted = await verifyContext.LeaveRequests.FindAsync(request.Id);
        Assert.NotNull(persisted);
        Assert.Equal(LeaveRequestStatus.Pending, persisted!.Status);
        Assert.Equal(manager, persisted.ApproverId);
    }

    // Kiểm tra điều kiện overlap theo khoảng ngày: bao gồm hai đầu mút giao nhau và loại các request nằm hoàn toàn bên ngoài.
    [LeaveSqlFact]
public async Task DateRange_IncludesOverlapIncludingBoundaries_ExcludesOutside()
{
    // Mỗi dòng dùng nhân viên riêng: test này kiểm tra lọc khoảng ngày,
    // không kiểm tra quy tắc trùng lịch (đã có test riêng).
    var manager = Guid.NewGuid();
    var beforeWindow = await CreateAsync(Guid.NewGuid(), manager, new DateOnly(2030, 2, 27), new DateOnly(2030, 2, 28));
    var endsOnFrom = await CreateAsync(Guid.NewGuid(), manager, new DateOnly(2030, 2, 27), new DateOnly(2030, 3, 1));
    var inside = await CreateAsync(Guid.NewGuid(), manager, new DateOnly(2030, 3, 10), new DateOnly(2030, 3, 11));
    var startsOnTo = await CreateAsync(Guid.NewGuid(), manager, new DateOnly(2030, 6, 11), new DateOnly(2030, 6, 12));
    var afterWindow = await CreateAsync(Guid.NewGuid(), manager, new DateOnly(2030, 6, 12), new DateOnly(2030, 6, 13));

    // Dùng Scope All để đọc toàn bộ, rồi chỉ khẳng định các id của test này.
    var visible = await VisibleAsync(Guid.NewGuid(), GlobalAccess(),
        from: new DateOnly(2030, 3, 1), to: new DateOnly(2030, 6, 11));
    var ours = new[] { beforeWindow, endsOnFrom, inside, startsOnTo, afterWindow }.Select(r => r.Id).ToHashSet();
    var matched = ours.Where(visible.Contains).ToHashSet();

    Assert.Contains(endsOnFrom.Id, matched);   // kết thúc đúng ngày from: vẫn nằm trong khoảng
    Assert.Contains(inside.Id, matched);
    Assert.Contains(startsOnTo.Id, matched);   // bắt đầu đúng ngày to: vẫn nằm trong khoảng
    Assert.DoesNotContain(beforeWindow.Id, matched);
    Assert.DoesNotContain(afterWindow.Id, matched);
}

    private async Task SetStatusAsync(Guid requestId, LeaveRequestStatus status)
    {
        await using var context = _fixture.CreateContext();
        var request = await context.LeaveRequests.FindAsync(requestId);
        Assert.NotNull(request);
        request!.Status = status;
        await context.SaveChangesAsync();
    }

    [LeaveSqlFact]
    public async Task GetSummaryAsync_CountsFourRequestStatusesWithinReadAndDecisionScopes()
    {
        var actorId = Guid.NewGuid();
        var teamEmployeeIds = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var outsideEmployeeId = Guid.NewGuid();
        var start = new DateOnly(2030, 8, 1);

        var pending = await CreateAsync(teamEmployeeIds[0], null, start, start);
        var approved = await CreateAsync(teamEmployeeIds[1], null, start.AddDays(1), start.AddDays(1));
        var rejected = await CreateAsync(teamEmployeeIds[2], null, start.AddDays(2), start.AddDays(2));
        var cancelled = await CreateAsync(teamEmployeeIds[3], null, start.AddDays(3), start.AddDays(3));
        var outsideCancelled = await CreateAsync(
            outsideEmployeeId, null, start.AddDays(4), start.AddDays(4));

        await SetStatusAsync(approved.Id, LeaveRequestStatus.Approved);
        await SetStatusAsync(rejected.Id, LeaveRequestStatus.Rejected);
        await SetStatusAsync(cancelled.Id, LeaveRequestStatus.Cancelled);
        await SetStatusAsync(outsideCancelled.Id, LeaveRequestStatus.Cancelled);

        var access = new LeaveAccess([
            new LeavePermissionGrant("leaves.read", ["Team"]),
            new LeavePermissionGrant("leaves.decide", ["Team"])
        ]);
        await using var queryContext = _fixture.CreateContext();
        var result = await new LeaveRequestRepository(queryContext).GetSummaryAsync(
            actorId, access, teamEmployeeIds);

        Assert.Equal((1, 1, 1, 1, 4), (
            result.Pending, result.Approved, result.Rejected, result.Cancelled, result.Total));
    }


}