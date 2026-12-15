using System.Globalization;
using System.Text;
using System.Text.Json;
using AgentService.Application;

namespace AgentService.Api.Services;

public sealed partial class AgentDownstreamClient
{
    internal const int MaxManagedEmployeesLimit = 20;

    public async Task<string> ListManagedEmployeesAsync(
        int limit,
        bool? isActive,
        string? search,
        string? role,
        int page,
        CancellationToken cancellationToken)
    {
        if (limit is < 1 or > MaxManagedEmployeesLimit)
            return Error("invalid_limit", $"Số nhân viên cần liệt kê phải nằm trong khoảng 1–{MaxManagedEmployeesLimit}.");
        if (page < 1)
            return Error("invalid_page", "Số trang phải lớn hơn hoặc bằng 1.");

        if (!TryGetAuthorization(out var authorization))
            return Error("unauthorized", "Không tìm thấy agent token hợp lệ.");

        var employeeReadScope = GetPermissionScope("employees.read");
        if (employeeReadScope is not ("Team" or "All"))
        {
            return Error(
                "employee_list_scope_required",
                "Liệt kê nhân viên yêu cầu quyền employees.read phạm vi Team hoặc All.");
        }

        var query = new List<string>
        {
            $"page={page}",
            $"pageSize={limit}",
            "sortBy=fullName",
            "sortDirection=asc"
        };
        var directReportsOnly = employeeReadScope == "Team";
        if (directReportsOnly)
            query.Add("directReportsOnly=true");
        if (!string.IsNullOrWhiteSpace(search))
            query.Add($"search={Uri.EscapeDataString(search.Trim())}");
        if (!string.IsNullOrWhiteSpace(role))
            query.Add($"role={Uri.EscapeDataString(role)}");
        if (isActive.HasValue)
            query.Add($"isActive={isActive.Value.ToString().ToLowerInvariant()}");

        using var request = AgentHttpRequest.Create(
            HttpMethod.Get,
            $"/api/v1/employees?{string.Join("&", query)}",
            authorization);

        int? totalCount = null;
        var (employees, error) = await SendJsonAsync<AgentEmployeeMatch[]>(
            AgentHttpClients.Hr,
            request,
            cancellationToken,
            response =>
            {
                if (response.Headers.TryGetValues("X-Total-Count", out var values) &&
                    int.TryParse(values.FirstOrDefault(), out var parsedCount))
                    totalCount = parsedCount;
            });
        if (error is not null)
            return ReadErrorMessage(error, "Không thể liệt kê nhân viên trong phạm vi quản lý.");

        var items = employees ?? [];
        var formatted = items.Select(item => new
        {
            item.Code,
            item.FullName,
            item.Email,
            item.Role,
            item.HireDate,
            item.IsActive,
            item.DepartmentName,
            item.ManagerName
        }).ToArray();
        var total = totalCount ?? formatted.Length;
        var mayHaveMore = (long)(page - 1) * limit + formatted.Length < total;

        return JsonSerializer.Serialize(new
        {
            status = "ok",
            scope = employeeReadScope,
            directReportsOnly,
            isActive,
            page,
            returnedCount = formatted.Length,
            totalCount = total,
            mayHaveMore,
            search = string.IsNullOrWhiteSpace(search) ? null : search.Trim(),
            role = string.IsNullOrWhiteSpace(role) ? null : role,
            employees = formatted
        }, AgentHttpRequest.JsonOptions);
    }

    private async Task<EmployeeResolution> ResolveEmployeeAsync(
        string employeeQuery,
        string authorization,
        CancellationToken cancellationToken)
    {
        AgentEmployeeMatch[] matches = [];
        foreach (var searchTerm in new[] { employeeQuery, RemoveSearchDiacritics(employeeQuery) }
            .Distinct(StringComparer.Ordinal))
        {
            using var request = AgentHttpRequest.Create(
                HttpMethod.Get,
                $"/api/v1/employees?page=1&pageSize=100&search={Uri.EscapeDataString(searchTerm)}&sortBy=fullName&sortDirection=asc",
                authorization);
            var (employeeMatches, employeeError) = await SendJsonAsync<AgentEmployeeMatch[]>(
                AgentHttpClients.Hr,
                request,
                cancellationToken);
            if (employeeError is not null)
                return new EmployeeResolution(null, ReadErrorMessage(employeeError, "Không thể tra cứu nhân viên trong phạm vi quyền hiện tại."), null);

            matches = employeeMatches ?? [];
            if (matches.Length > 0)
                break;
        }

        if (matches.Length == 0)
            return new EmployeeResolution(null, null, AgentToolEnvelope.Serialize(
                "not_found", "not_found",
                $"Không tìm thấy nhân viên phù hợp với '{employeeQuery}'.", false));

        var normalizedQuery = RemoveSearchDiacritics(employeeQuery);
        var exactMatches = matches.Where(item =>
            string.Equals(RemoveSearchDiacritics(item.FullName), normalizedQuery, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Code, employeeQuery, StringComparison.OrdinalIgnoreCase)).ToArray();
        var employee = exactMatches.Length == 1
            ? exactMatches[0]
            : exactMatches.Length == 0 && matches.Length == 1 ? matches[0] : null;

        if (employee is not null)
            return new EmployeeResolution(employee, null, null);

        return new EmployeeResolution(null, null, AgentToolEnvelope.Serialize(
            "ambiguous",
            "ambiguous_employee",
            "Có nhiều nhân viên phù hợp. Hãy hỏi người dùng chọn đúng nhân viên bằng mã nhân viên.",
            false,
            new Dictionary<string, object?>
            {
                ["candidates"] = matches.Take(10).Select(item => new { item.FullName, item.Code }).ToArray()
            }));
    }

    private async Task<Dictionary<Guid, string>> GetEmployeeNamesAsync(
        IEnumerable<Guid> employeeIds,
        string authorization,
        CancellationToken cancellationToken)
    {
        var ids = employeeIds.Where(id => id != Guid.Empty).Distinct().Take(100).ToArray();
        if (ids.Length == 0)
            return [];

        using var request = AgentHttpRequest.Create(
            HttpMethod.Post,
            "/api/v1/lookup/employees/batch",
            authorization,
            ids);
        var (employees, _) = await SendJsonAsync<AgentEmployeeLookup[]>(
            AgentHttpClients.Hr, request, cancellationToken);
        return (employees ?? [])
            .Where(employee => employee.Id != Guid.Empty && !string.IsNullOrWhiteSpace(employee.FullName))
            .GroupBy(employee => employee.Id)
            .ToDictionary(group => group.Key, group => group.First().FullName);
    }

    private static string RemoveSearchDiacritics(string value)
    {
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var characters = decomposed
            .Where(character => CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
            .ToArray();
        return new string(characters)
            .Replace('đ', 'd')
            .Replace('Đ', 'D')
            .Normalize(NormalizationForm.FormC);
    }

    private sealed record AgentEmployeeMatch(
        Guid Id,
        string Code,
        string FullName,
        string? Email = null,
        string? Role = null,
        DateOnly? HireDate = null,
        bool? IsActive = null,
        string? DepartmentName = null,
        string? ManagerName = null);

    private sealed record EmployeeResolution(
        AgentEmployeeMatch? Employee,
        string? Error,
        string? Result);

    private sealed record AgentEmployeeLookup(Guid Id, string FullName);
}
