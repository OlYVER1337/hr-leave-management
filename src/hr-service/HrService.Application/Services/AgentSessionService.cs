using HrService.Application.Abstractions;
using HrService.Application.Common;
using HrService.Application.Dtos;
using HrService.Domain.Entities;

namespace HrService.Application.Services;

public sealed class AgentSessionService(
    IAgentRepository repository,
    IJwtTokenGenerator tokenGenerator,
    AuthorizationService authorizationService,
    AgentOptions options,
    TimeProvider timeProvider)
{
    public async Task<AgentSessionResponse> CreateAsync(
        Guid employeeId,
        string? correlationId,
        CancellationToken cancellationToken = default)
    {
        var employee = await repository.GetActiveEmployeeAsync(employeeId, cancellationToken)
            ?? throw new UnauthorizedException("The current employee is not active.");
        var authorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        if (!HasAgentPermission(authorization))
        {
            throw new ForbiddenException("The assistant requires at least one supported leave permission.");
        }

        var now = timeProvider.GetUtcNow();
        var sid = Guid.NewGuid();
        var expiresAtUtc = now.AddMinutes(options.TokenMinutes);
        var session = new AgentSession
        {
            Sid = sid,
            EmployeeId = employeeId,
            CreatedAtUtc = now.UtcDateTime,
            ExpiresAtUtc = expiresAtUtc.UtcDateTime
        };
        var auditLog = new AuthzAuditLog
        {
            ActorEmployeeId = employeeId,
            TargetEmployeeId = employeeId,
            Action = "AgentSessionCreated",
            TargetType = "AgentSession",
            TargetId = sid.ToString(),
            AfterJson = System.Text.Json.JsonSerializer.Serialize(new
            {
                session.ExpiresAtUtc
            }),
            CorrelationId = correlationId,
            CreatedAtUtc = now.UtcDateTime
        };

        var token = tokenGenerator.GenerateAgentToken(
            employee,
            authorization,
            sid,
            expiresAtUtc);
        await repository.AddSessionAsync(session, auditLog, cancellationToken);
        return new AgentSessionResponse(token, sid, expiresAtUtc.UtcDateTime);
    }

    public async Task<bool> IsCurrentAsync(
        Guid employeeId,
        Guid sid,
        EffectiveAuthorization tokenAuthorization,
        CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var session = await repository.GetValidSessionAsync(
            sid,
            employeeId,
            now,
            cancellationToken);
        if (session is null)
        {
            // Deactivate employee sẽ làm session không còn hợp lệ; đánh dấu thu hồi
            // vật lý để token cũ không còn để lại trạng thái active trong DB.
            if (await repository.GetActiveEmployeeAsync(employeeId, cancellationToken) is null)
            {
                await repository.RevokeSessionsAsync(employeeId, now, cancellationToken);
            }

            return false;
        }

        var currentAuthorization = await authorizationService.GetEffectiveAuthorizationAsync(
            employeeId,
            cancellationToken);
        if (HasSameGrants(tokenAuthorization, currentAuthorization))
        {
            return true;
        }

        // Quyền hiệu lực thay đổi thì thu hồi tất cả phiên Agent của tài khoản.
        await repository.RevokeSessionsAsync(employeeId, now, cancellationToken);
        return false;
    }

    public Task RevokeAllAsync(Guid employeeId, CancellationToken cancellationToken = default) =>
        repository.RevokeSessionsAsync(
            employeeId,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);

    private static bool HasAgentPermission(EffectiveAuthorization authorization) =>
        authorization.HasScope("leaves.read", "Self") ||
        authorization.HasScope("leaves.read", "Team") ||
        authorization.HasScope("leaves.read", "All") ||
        authorization.HasScope("leaves.create", "Self") ||
        authorization.HasScope("leaves.cancel", "Self") ||
        authorization.HasScope("leaves.decide", "Team") ||
        authorization.HasScope("leaves.decide", "All");

    private static bool HasSameGrants(
        EffectiveAuthorization tokenAuthorization,
        EffectiveAuthorization currentAuthorization)
    {
        if (tokenAuthorization.Permissions.Count != currentAuthorization.Permissions.Count)
            return false;

        return tokenAuthorization.Permissions.All(tokenPermission =>
            currentAuthorization.Permissions.Any(currentPermission =>
                string.Equals(tokenPermission.Code, currentPermission.Code, StringComparison.OrdinalIgnoreCase) &&
                tokenPermission.Scopes.Count == currentPermission.Scopes.Count &&
                tokenPermission.Scopes.All(tokenScope =>
                    currentPermission.Scopes.Contains(tokenScope, StringComparer.OrdinalIgnoreCase))));
    }
}
