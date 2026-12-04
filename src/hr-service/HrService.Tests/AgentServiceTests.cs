using System.Text.Json;
using HrService.Application.Abstractions;
using HrService.Application.Common;
using HrService.Application.Dtos;
using HrService.Application.Services;
using HrService.Domain.Entities;
using Moq;
using Xunit;

namespace HrService.Tests;

public sealed class AgentServiceTests
{
    [Theory]
    [InlineData("Self")]
    [InlineData("Team")]
    [InlineData("All")]
    public async Task CreateSession_IssuesShortLivedTokenAndAuditsWhenReadScopeIsGranted(
        string readScope)
    {
        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            FullName = "Test Employee",
            Email = "employee@example.test",
            IsActive = true
        };
        AgentSession? storedSession = null;
        AuthzAuditLog? storedAudit = null;
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetActiveEmployeeAsync(employee.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        repository.Setup(item => item.AddSessionAsync(
                It.IsAny<AgentSession>(),
                It.IsAny<AuthzAuditLog>(),
                It.IsAny<CancellationToken>()))
            .Callback<AgentSession, AuthzAuditLog, CancellationToken>((session, audit, _) =>
            {
                storedSession = session;
                storedAudit = audit;
            })
            .Returns(Task.CompletedTask);
        var tokenGenerator = new Mock<IJwtTokenGenerator>();
        tokenGenerator.Setup(item => item.GenerateAgentToken(
                employee,
                It.IsAny<EffectiveAuthorization>(),
                It.IsAny<Guid>(),
                It.IsAny<DateTimeOffset>()))
            .Returns("agent-token");
        var service = new AgentSessionService(
            repository.Object,
            tokenGenerator.Object,
            CreateAuthorizationService(("leaves.read", readScope)),
            new AgentOptions { TokenMinutes = 15 },
            new FixedTimeProvider(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero)));

        var response = await service.CreateAsync(employee.Id, "test-correlation");

        Assert.Equal("agent-token", response.AgentToken);
        Assert.Equal(15, (response.ExpiresAtUtc - storedSession!.CreatedAtUtc).TotalMinutes);
        Assert.Equal(response.Sid, storedSession.Sid);
        Assert.Equal("AgentSessionCreated", storedAudit!.Action);
        Assert.DoesNotContain("agent-token", storedAudit.AfterJson);
        Assert.DoesNotContain("password", storedAudit.AfterJson, StringComparison.OrdinalIgnoreCase);
        repository.Verify(item => item.AddSessionAsync(
            It.IsAny<AgentSession>(),
            It.IsAny<AuthzAuditLog>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateSession_RejectsUserWithoutSupportedLeavePermission()
    {
        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            FullName = "Test Employee",
            Email = "employee@example.test",
            IsActive = true
        };
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetActiveEmployeeAsync(employee.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        var service = new AgentSessionService(
            repository.Object,
            new Mock<IJwtTokenGenerator>().Object,
            CreateAuthorizationService(("departments.read", "All")),
            new AgentOptions { TokenMinutes = 15 },
            new FixedTimeProvider(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero)));

        await Assert.ThrowsAsync<ForbiddenException>(
            () => service.CreateAsync(employee.Id, "test-correlation"));

        repository.Verify(item => item.AddSessionAsync(
            It.IsAny<AgentSession>(),
            It.IsAny<AuthzAuditLog>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateSession_AllowsManagerWithDecisionScope()
    {
        var employee = new Employee
        {
            Id = Guid.NewGuid(),
            FullName = "Test Manager",
            Email = "manager@example.test",
            IsActive = true
        };
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetActiveEmployeeAsync(employee.Id, It.IsAny<CancellationToken>()))
            .ReturnsAsync(employee);
        repository.Setup(item => item.AddSessionAsync(
                It.IsAny<AgentSession>(),
                It.IsAny<AuthzAuditLog>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var tokenGenerator = new Mock<IJwtTokenGenerator>();
        tokenGenerator.Setup(item => item.GenerateAgentToken(
                employee,
                It.IsAny<EffectiveAuthorization>(),
                It.IsAny<Guid>(),
                It.IsAny<DateTimeOffset>()))
            .Returns("agent-manager-token");
        var service = new AgentSessionService(
            repository.Object,
            tokenGenerator.Object,
            CreateAuthorizationService(("leaves.decide", "Team")),
            new AgentOptions { TokenMinutes = 15 },
            new FixedTimeProvider(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero)));

        var response = await service.CreateAsync(employee.Id, "manager-test");

        Assert.Equal("agent-manager-token", response.AgentToken);
        repository.Verify(item => item.AddSessionAsync(
            It.IsAny<AgentSession>(),
            It.IsAny<AuthzAuditLog>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IsCurrentAsync_ReturnsFalseWhenSessionHasBeenRevoked()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var now = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgentSession?)null);
        repository.Setup(item => item.GetActiveEmployeeAsync(
                employeeId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new Employee { Id = employeeId, IsActive = true });

        var authorizationService = CreateAuthorizationService(("leaves.read", "Self"));
        var service = new AgentSessionService(
            repository.Object,
            new Mock<IJwtTokenGenerator>().Object,
            authorizationService,
            new AgentOptions(),
            new FixedTimeProvider(now));

        var result = await service.IsCurrentAsync(
            employeeId,
            sid,
            await authorizationService.GetEffectiveAuthorizationAsync(employeeId));

        Assert.False(result);
        repository.Verify(item => item.GetValidSessionAsync(
            sid,
            employeeId,
            now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.RevokeSessionsAsync(
            It.IsAny<Guid>(),
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task IsCurrentAsync_RevokesAllSessionsWhenEffectivePermissionsChange()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var now = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = now.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.RevokeSessionsAsync(
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var tokenAuthorization = await CreateAuthorizationService(("leaves.read", "Self"))
            .GetEffectiveAuthorizationAsync(employeeId);
        var service = new AgentSessionService(
            repository.Object,
            new Mock<IJwtTokenGenerator>().Object,
            CreateAuthorizationService(("leaves.read", "All")),
            new AgentOptions(),
            new FixedTimeProvider(now));

        var result = await service.IsCurrentAsync(employeeId, sid, tokenAuthorization);

        Assert.False(result);
        repository.Verify(item => item.RevokeSessionsAsync(
            employeeId,
            now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IsCurrentAsync_RejectsActiveSessionWhenManagerApprovalGrantWasRemoved()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var now = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();

        // DB session is deliberately still active: this simulates a role update path
        // that changed permissions but did not call RevokeSessionsAsync.
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = now.UtcDateTime.AddMinutes(13)
            });
        repository.Setup(item => item.RevokeSessionsAsync(
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var tokenAuthorization = await CreateAuthorizationService(
            ("leaves.read", "Self"),
            ("leaves.read", "Team"),
            ("leaves.decide", "Team"))
            .GetEffectiveAuthorizationAsync(employeeId);
        var service = new AgentSessionService(
            repository.Object,
            new Mock<IJwtTokenGenerator>().Object,
            CreateAuthorizationService(
                ("leaves.read", "Self"),
                ("leaves.create", "Self"),
                ("leaves.cancel", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(now));

        var result = await service.IsCurrentAsync(employeeId, sid, tokenAuthorization);

        Assert.False(result);
        repository.Verify(item => item.GetValidSessionAsync(
            sid,
            employeeId,
            now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
        repository.Verify(item => item.RevokeSessionsAsync(
            employeeId,
            now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task IsCurrentAsync_RevokesSessionsWhenEmployeeIsInactive()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var now = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((AgentSession?)null);
        repository.Setup(item => item.GetActiveEmployeeAsync(
                employeeId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Employee?)null);
        repository.Setup(item => item.RevokeSessionsAsync(
                employeeId,
                now.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);
        var service = new AgentSessionService(
            repository.Object,
            new Mock<IJwtTokenGenerator>().Object,
            CreateAuthorizationService(("leaves.read", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(now));

        var result = await service.IsCurrentAsync(
            employeeId,
            sid,
            await CreateAuthorizationService(("leaves.read", "Self"))
                .GetEffectiveAuthorizationAsync(employeeId));

        Assert.False(result);
        repository.Verify(item => item.RevokeSessionsAsync(
            employeeId,
            now.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task CreateLeaveProposal_PersistsOnlyPendingActionWithTypedPayload()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        PendingAgentAction? storedAction = null;
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                CreatedAtUtc = DateTime.UtcNow.AddMinutes(-1),
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(10)
            });
        repository.Setup(item => item.AddPendingActionAsync(
                It.IsAny<PendingAgentAction>(),
                It.IsAny<CancellationToken>()))
            .Callback<PendingAgentAction, CancellationToken>((action, _) => storedAction = action)
            .Returns(Task.CompletedTask);
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions { PendingActionMinutes = 5 },
            new FixedTimeProvider(new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero)));

        var response = await service.CreateLeaveAsync(
            employeeId,
            sid,
            new CreatePendingLeaveActionRequest
            {
                LeaveTypeId = 1,
                LeaveTypeName = "Annual leave",
                StartDate = new DateOnly(2027, 2, 1),
                EndDate = new DateOnly(2027, 2, 2),
                WorkingDays = 2,
                Reason = "Family matter"
            });

        Assert.NotNull(storedAction);
        Assert.Equal(AgentActionStatus.Pending, storedAction.Status);
        Assert.Equal("LEAVE_CREATE", storedAction.ActionType);
        Assert.Contains("\"LeaveTypeId\":1", storedAction.Payload);
        Assert.DoesNotContain("\"token\"", storedAction.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"password\"", storedAction.Payload, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Annual leave", response.Summary);
        Assert.Contains("2027-02-01", response.Summary);
        Assert.Contains("2 ngày làm việc", response.Summary);
        Assert.Contains("Family matter", response.Summary);
        Assert.Equal("Pending", response.Status);
    }

    [Fact]
    public async Task CreateLeaveProposal_RejectsUserWithoutSelfCreatePermission()
    {
        var repository = new Mock<IAgentRepository>();
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.read", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateLeaveAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new CreatePendingLeaveActionRequest
            {
                LeaveTypeId = 1,
                LeaveTypeName = "Annual leave",
                StartDate = new DateOnly(2027, 2, 1),
                EndDate = new DateOnly(2027, 2, 1),
                WorkingDays = 1,
                Reason = "Family matter"
            }));

        repository.Verify(item => item.AddPendingActionAsync(
            It.IsAny<PendingAgentAction>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateCancelLeaveProposal_PersistsOnlyPendingActionWithTypedPayload()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        PendingAgentAction? storedAction = null;
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid, employeeId, fixedNow.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.AddPendingActionAsync(
                It.IsAny<PendingAgentAction>(), It.IsAny<CancellationToken>()))
            .Callback<PendingAgentAction, CancellationToken>((action, _) => storedAction = action)
            .Returns(Task.CompletedTask);

        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.cancel", "Self")),
            new AgentOptions { PendingActionMinutes = 5 },
            new FixedTimeProvider(fixedNow));

        var response = await service.CreateCancelLeaveAsync(
            employeeId,
            sid,
            new CreatePendingLeaveCancellationActionRequest
            {
                LeaveRequestId = leaveRequestId,
                Summary = "Hủy đơn nghỉ ốm ngày 07/12",
                Note = "Đổi kế hoạch"
            });

        Assert.NotNull(storedAction);
        Assert.Equal(AgentActionStatus.Pending, storedAction.Status);
        Assert.Equal("LEAVE_CANCEL", storedAction.ActionType);
        using var payload = JsonDocument.Parse(storedAction.Payload);
        Assert.Equal(leaveRequestId, payload.RootElement.GetProperty("LeaveRequestId").GetGuid());
        Assert.Equal("Đổi kế hoạch", payload.RootElement.GetProperty("Note").GetString());
        Assert.Equal("Hủy đơn nghỉ ốm ngày 07/12", response.Summary);
        Assert.Equal("Pending", response.Status);
    }

    [Fact]
    public async Task CreateLeaveDecisionProposal_PersistsPendingActionAndActorIdentity()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var leaveRequestId = Guid.NewGuid();
        PendingAgentAction? storedAction = null;
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid, employeeId, fixedNow.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.AddPendingActionAsync(
                It.IsAny<PendingAgentAction>(), It.IsAny<CancellationToken>()))
            .Callback<PendingAgentAction, CancellationToken>((action, _) => storedAction = action)
            .Returns(Task.CompletedTask);

        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.decide", "Team")),
            new AgentOptions { PendingActionMinutes = 5 },
            new FixedTimeProvider(fixedNow));

        var response = await service.CreateLeaveDecisionAsync(
            employeeId,
            sid,
            new CreatePendingLeaveDecisionActionRequest
            {
                LeaveRequestId = leaveRequestId,
                Decision = "approve",
                Summary = "Duyệt đơn nghỉ ốm ngày 07/12",
                Note = "Đã bố trí người thay ca."
            });

        Assert.NotNull(storedAction);
        Assert.Equal(AgentActionStatus.Pending, storedAction.Status);
        Assert.Equal("LEAVE_DECISION", storedAction.ActionType);
        using var payload = JsonDocument.Parse(storedAction.Payload);
        Assert.Equal(leaveRequestId, payload.RootElement.GetProperty("LeaveRequestId").GetGuid());
        Assert.Equal("approve", payload.RootElement.GetProperty("Decision").GetString());
        Assert.Equal(employeeId, payload.RootElement.GetProperty("ActorId").GetGuid());
        Assert.Equal("Đã bố trí người thay ca.", payload.RootElement.GetProperty("Note").GetString());
        Assert.Contains("Duyệt đơn nghỉ ốm", response.Summary);
        Assert.Equal("Pending", response.Status);
    }

    [Fact]
    public async Task CreateLeaveDecisionProposal_RejectsUserWithoutTeamOrAllDecisionPermission()
    {
        var repository = new Mock<IAgentRepository>();
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.read", "Team")),
            new AgentOptions(),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateLeaveDecisionAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new CreatePendingLeaveDecisionActionRequest
            {
                LeaveRequestId = Guid.NewGuid(),
                Decision = "reject",
                Summary = "Từ chối đơn"
            }));

        repository.Verify(item => item.AddPendingActionAsync(
            It.IsAny<PendingAgentAction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task CreateCancelLeaveProposal_RejectsUserWithoutSelfCancelPermission()
    {
        var repository = new Mock<IAgentRepository>();
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.read", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        await Assert.ThrowsAsync<ForbiddenException>(() => service.CreateCancelLeaveAsync(
            Guid.NewGuid(),
            Guid.NewGuid(),
            new CreatePendingLeaveCancellationActionRequest
            {
                LeaveRequestId = Guid.NewGuid(),
                Summary = "Hủy đơn nghỉ"
            }));

        repository.Verify(item => item.AddPendingActionAsync(
            It.IsAny<PendingAgentAction>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task SetResultAsync_RequiresPermissionForTheActionType()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid, employeeId, fixedNow.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.GetActionAsync(
                actionId, employeeId, sid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingAgentAction
            {
                Id = actionId,
                EmployeeId = employeeId,
                SessionSid = sid,
                ActionType = "LEAVE_DECISION",
                Payload = """{"LeaveRequestId":"cf6ea3f4-40ed-4ea5-b99d-09259abbd593","Decision":"approve"}""",
                Status = AgentActionStatus.Executing
            });
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.read", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(fixedNow));

        await Assert.ThrowsAsync<ForbiddenException>(() => service.SetResultAsync(
            actionId,
            employeeId,
            sid,
            new AgentActionResultRequest(
                Succeeded: false,
                ResultCode: 504,
                OutcomeUnknown: true)));

        repository.Verify(item => item.SetActionResultAsync(
            actionId,
            employeeId,
            sid,
            It.IsAny<bool>(),
            It.IsAny<bool>(),
            It.IsAny<int>(),
            It.IsAny<Guid?>(),
            It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task ClaimExecution_UsesLeaveDecisionTeamPermissionForDecisionAction()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var pendingAction = new PendingAgentAction
        {
            Id = actionId,
            EmployeeId = employeeId,
            SessionSid = sid,
            ActionType = "LEAVE_DECISION",
            Payload = """{"LeaveRequestId":"cf6ea3f4-40ed-4ea5-b99d-09259abbd593","Decision":"approve"}""",
            Status = AgentActionStatus.Confirmed
        };
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid, employeeId, fixedNow.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.GetActionAsync(
                actionId, employeeId, sid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pendingAction);
        repository.Setup(item => item.ClaimActionExecutionAsync(
                actionId,
                employeeId,
                sid,
                fixedNow.UtcDateTime,
                fixedNow.UtcDateTime.AddMinutes(-2),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingAgentAction
            {
                Id = actionId,
                EmployeeId = employeeId,
                SessionSid = sid,
                ActionType = "LEAVE_DECISION",
                Payload = pendingAction.Payload,
                Status = AgentActionStatus.Executing,
                ExecutionStartedAtUtc = fixedNow.UtcDateTime
            });
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.decide", "Team")),
            new AgentOptions(),
            new FixedTimeProvider(fixedNow));

        var result = await service.ClaimExecutionAsync(actionId, employeeId, sid);

        Assert.Equal("LEAVE_DECISION", result.ActionType);
        Assert.Equal("claimed", result.Status);
        repository.Verify(item => item.ClaimActionExecutionAsync(
            actionId, employeeId, sid, fixedNow.UtcDateTime,
            fixedNow.UtcDateTime.AddMinutes(-2), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ClaimExecution_UsesLeaveCancelSelfPermissionForCancellationAction()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var pendingAction = new PendingAgentAction
        {
            Id = actionId,
            EmployeeId = employeeId,
            SessionSid = sid,
            ActionType = "LEAVE_CANCEL",
            Payload = """{"LeaveRequestId":"cf6ea3f4-40ed-4ea5-b99d-09259abbd593"}""",
            Status = AgentActionStatus.Confirmed
        };
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid, employeeId, fixedNow.UtcDateTime, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.GetActionAsync(
                actionId, employeeId, sid, It.IsAny<CancellationToken>()))
            .ReturnsAsync(pendingAction);
        repository.Setup(item => item.ClaimActionExecutionAsync(
                actionId,
                employeeId,
                sid,
                fixedNow.UtcDateTime,
                fixedNow.UtcDateTime.AddMinutes(-2),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingAgentAction
            {
                Id = actionId,
                EmployeeId = employeeId,
                SessionSid = sid,
                ActionType = "LEAVE_CANCEL",
                Payload = pendingAction.Payload,
                Status = AgentActionStatus.Executing,
                ExecutionStartedAtUtc = fixedNow.UtcDateTime
            });
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.cancel", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(fixedNow));

        var result = await service.ClaimExecutionAsync(actionId, employeeId, sid);

        Assert.Equal("LEAVE_CANCEL", result.ActionType);
        Assert.Equal("claimed", result.Status);
        repository.Verify(item => item.ClaimActionExecutionAsync(
            actionId, employeeId, sid, fixedNow.UtcDateTime,
            fixedNow.UtcDateTime.AddMinutes(-2), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmAsync_AllowsRetryWhenActionWasAlreadyConfirmed()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                fixedNow.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.ConfirmPendingActionAsync(
                actionId,
                employeeId,
                sid,
                fixedNow.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(ConfirmAgentActionResult.Confirmed);
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(fixedNow));

        await service.ConfirmAsync(actionId, employeeId, sid);

        repository.Verify(item => item.ConfirmPendingActionAsync(
            actionId,
            employeeId,
            sid,
            fixedNow.UtcDateTime,
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ClaimExecution_AtomicallyClaimsConfirmedAction()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                fixedNow.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.GetActionAsync(
                actionId,
                employeeId,
                sid,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingAgentAction
            {
                Id = actionId,
                EmployeeId = employeeId,
                SessionSid = sid,
                ActionType = "LEAVE_CREATE",
                Payload = """{"LeaveTypeId":1}""",
                Status = AgentActionStatus.Confirmed
            });
        repository.Setup(item => item.ClaimActionExecutionAsync(
                actionId,
                employeeId,
                sid,
                fixedNow.UtcDateTime,
                fixedNow.UtcDateTime.AddMinutes(-2),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingAgentAction
            {
                Id = actionId,
                EmployeeId = employeeId,
                SessionSid = sid,
                ActionType = "LEAVE_CREATE",
                Payload = """{"LeaveTypeId":1}""",
                Status = AgentActionStatus.Executing,
                ExecutionStartedAtUtc = fixedNow.UtcDateTime
            });
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(fixedNow));

        var result = await service.ClaimExecutionAsync(actionId, employeeId, sid);

        Assert.Equal(actionId, result.Id);
        Assert.Equal("claimed", result.Status);
        Assert.Equal("{\"LeaveTypeId\":1}", result.Payload);
        repository.Verify(item => item.ClaimActionExecutionAsync(
            actionId,
            employeeId,
            sid,
            fixedNow.UtcDateTime,
            fixedNow.UtcDateTime.AddMinutes(-2),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ClaimExecution_ReturnsInProgressWithoutClaimingTwice()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
        var fixedNow = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                fixedNow.UtcDateTime,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = fixedNow.UtcDateTime.AddMinutes(10)
            });
        repository.Setup(item => item.ClaimActionExecutionAsync(
                actionId,
                employeeId,
                sid,
                fixedNow.UtcDateTime,
                fixedNow.UtcDateTime.AddMinutes(-2),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((PendingAgentAction?)null);
        repository.Setup(item => item.GetActionAsync(
                actionId,
                employeeId,
                sid,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new PendingAgentAction
            {
                Id = actionId,
                EmployeeId = employeeId,
                SessionSid = sid,
                ActionType = "LEAVE_CREATE",
                Status = AgentActionStatus.Executing
            });
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(fixedNow));

        var result = await service.ClaimExecutionAsync(actionId, employeeId, sid);

        Assert.Equal("in_progress", result.Status);
        Assert.Empty(result.Payload);
        repository.Verify(item => item.ClaimActionExecutionAsync(
            actionId,
            employeeId,
            sid,
            fixedNow.UtcDateTime,
            fixedNow.UtcDateTime.AddMinutes(-2),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Theory]
    [InlineData(ConfirmAgentActionResult.Expired, 410)]
    [InlineData(ConfirmAgentActionResult.NotFound, 404)]
    [InlineData(ConfirmAgentActionResult.AlreadyUsed, 409)]
    public async Task Confirm_MapsAtomicRepositoryOutcomesToExplicitErrors(
        ConfirmAgentActionResult result,
        int expectedStatusCode)
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var repository = new Mock<IAgentRepository>();
        repository.Setup(item => item.GetValidSessionAsync(
                sid,
                employeeId,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new AgentSession
            {
                Sid = sid,
                EmployeeId = employeeId,
                ExpiresAtUtc = DateTime.UtcNow.AddMinutes(5)
            });
        repository.Setup(item => item.ConfirmPendingActionAsync(
                It.IsAny<Guid>(),
                employeeId,
                sid,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(result);
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        var exception = await Assert.ThrowsAnyAsync<AppException>(() => service.ConfirmAsync(
            Guid.NewGuid(),
            employeeId,
            sid));

        Assert.Equal(expectedStatusCode, exception.StatusCode);
    }

    private static AuthorizationService CreateAuthorizationService(
        params (string Permission, string Scope)[] grants)
    {
        var repository = new Mock<IAuthorizationRepository>();
        repository.Setup(item => item.GetEffectivePermissionScopesAsync(
                It.IsAny<Guid>(),
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(grants
                .Select(grant => new PermissionScopeGrant(grant.Permission, grant.Scope))
                .ToArray());
        return new AuthorizationService(repository.Object, TimeProvider.System);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
