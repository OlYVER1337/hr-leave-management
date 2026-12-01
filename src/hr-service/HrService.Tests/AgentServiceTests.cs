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
    [InlineData("All")]
    public async Task CreateSession_IssuesShortLivedTokenAndAuditsWhenReadScopeIncludesOwnData(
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
    public async Task CreateSession_RejectsReadScopeThatDoesNotIncludeOwnData()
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
            CreateAuthorizationService(("leaves.read", "Team")),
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

    [Fact]
    public async Task ConfirmSinglePending_ConfirmsForTheCurrentEmployeeAndSession()
    {
        var employeeId = Guid.NewGuid();
        var sid = Guid.NewGuid();
        var actionId = Guid.NewGuid();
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
        repository.Setup(item => item.ConfirmSinglePendingActionAsync(
                employeeId,
                sid,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ConfirmAgentActionResult.Confirmed, (Guid?)actionId));
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        var confirmedId = await service.ConfirmSinglePendingAsync(employeeId, sid);

        Assert.Equal(actionId, confirmedId);
        repository.Verify(item => item.ConfirmSinglePendingActionAsync(
            employeeId,
            sid,
            It.IsAny<DateTime>(),
            It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task ConfirmSinglePending_RejectsAmbiguousPendingProposals()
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
        repository.Setup(item => item.ConfirmSinglePendingActionAsync(
                employeeId,
                sid,
                It.IsAny<DateTime>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((ConfirmAgentActionResult.AmbiguousPending, (Guid?)null));
        var service = new PendingAgentActionService(
            repository.Object,
            CreateAuthorizationService(("leaves.create", "Self")),
            new AgentOptions(),
            new FixedTimeProvider(DateTimeOffset.UtcNow));

        var exception = await Assert.ThrowsAsync<ConflictException>(() =>
            service.ConfirmSinglePendingAsync(employeeId, sid));

        Assert.Contains("Multiple pending", exception.Message);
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
