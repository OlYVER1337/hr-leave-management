using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using LeaveService.Application.Abstractions;
using LeaveService.Application.Common;
using LeaveService.Application.Dtos;

namespace LeaveService.Infrastructure.Clients;

public sealed class HrServiceClient(HttpClient httpClient, HrCallMetrics? metrics = null) : ILeaveHrClient
{
    public Task<HrEmployeeSnapshot> GetEmployeeAsync(
        Guid employeeId,
        string authorization,
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<HrEmployeeSnapshot>(
            $"/api/v1/lookup/employees/{employeeId}",
            authorization,
            "employee",
            cancellationToken);

    public async Task<IReadOnlyList<Guid>> GetTeamEmployeeIdsAsync(
        Guid managerId,
        string authorization,
        CancellationToken cancellationToken = default) =>
        await GetRequiredAsync<Guid[]>(
            $"/api/v1/leave-scope/managers/{managerId}/employee-ids",
            authorization,
            "leave team",
            cancellationToken);

    public Task<HrLeaveType> GetLeaveTypeAsync(
        int leaveTypeId,
        string authorization,
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<HrLeaveType>(
            $"/api/v1/leave-types/{leaveTypeId}?authoritative=true",
            authorization,
            "leave type",
            cancellationToken);

    public Task<HrLeaveCatalog> GetLeaveCatalogAsync(
        int year,
        string authorization,
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<HrLeaveCatalog>(
            $"/api/v1/leave-catalog?year={year}&authoritative=true",
            authorization,
            "leave catalog",
            cancellationToken);

    // HR trả đúng một chính sách mỗi loại nghỉ có hiệu lực tại asOfDate.
    public async Task<IReadOnlyList<HrLeavePolicy>> GetLeavePoliciesAsync(
        int year,
        DateOnly asOfDate,
        string authorization,
        CancellationToken cancellationToken = default) =>
        await GetRequiredAsync<HrLeavePolicy[]>(
            $"/api/v1/leave-policies?year={year}&asOfDate={asOfDate:yyyy-MM-dd}&authoritative=true",
            authorization,
            "leave policies",
            cancellationToken);

    public async Task<IReadOnlyList<HrHoliday>> GetHolidaysAsync(
        DateOnly from,
        DateOnly to,
        string authorization,
        CancellationToken cancellationToken = default) =>
        await GetRequiredAsync<HrHoliday[]>(
            $"/api/v1/holidays?from={from:yyyy-MM-dd}&to={to:yyyy-MM-dd}&authoritative=true",
            authorization,
            "holidays",
            cancellationToken);

    public Task<HrConfirmedAgentAction> GetConfirmedAgentActionAsync(
        Guid actionId,
        string authorization,
        CancellationToken cancellationToken = default) =>
        GetRequiredAsync<HrConfirmedAgentAction>(
            $"/api/v1/agent-actions/{actionId}/idempotency",
            authorization,
            "confirmed agent action",
            cancellationToken);

    private async Task<T> GetRequiredAsync<T>(
        string path,
        string authorization,
        string resource,
        CancellationToken cancellationToken)
    {
        var startedAt = Stopwatch.GetTimestamp();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Authorization = AuthenticationHeaderValue.Parse(authorization);
            using var response = await httpClient.SendAsync(request, cancellationToken);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                throw new LeaveNotFoundException($"The requested {resource} was not found.");
            }

            if (response.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new LeaveUnauthorizedException("The HR service rejected the access token.");
            }

            if (response.StatusCode == HttpStatusCode.Forbidden)
            {
                throw new LeaveForbiddenException("The HR service denied access to the requested data.");
            }

            if (response.StatusCode == HttpStatusCode.Conflict)
            {
                throw new LeaveConflictException($"The requested {resource} is not in a usable state.");
            }

            if (!response.IsSuccessStatusCode)
            {
                throw new DependencyUnavailableException(
                    "HR service",
                    new HttpRequestException($"HR service returned HTTP {(int)response.StatusCode}."));
            }

            return await response.Content.ReadFromJsonAsync<T>(cancellationToken: cancellationToken)
                ?? throw new InvalidOperationException($"HR service returned an empty {resource} response.");
        }
        catch (HttpRequestException exception)
        {
            throw new DependencyUnavailableException("HR service", exception);
        }
        catch (TaskCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DependencyUnavailableException("HR service", exception);
        }
        finally
        {
            if (metrics?.Enabled == true)
            {
                metrics.Record(Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds);
            }
        }
    }
}
