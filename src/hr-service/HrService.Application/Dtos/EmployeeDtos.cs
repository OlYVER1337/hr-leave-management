namespace HrService.Application.Dtos;

public sealed record ChangeEmployeePasswordRequest(
    string CurrentPassword,
    string NewPassword);

public sealed record CreateEmployeeRequest(
    string FullName,
    string Email,
    string Password,
    string Role,
    DateOnly HireDate,
    int DepartmentId,
    Guid? ManagerId);

public sealed record EmployeeSummaryResponse(int Total, int Active, int Managers);

public sealed record EmployeeDepartmentCountResponse(string DepartmentName, int EmployeeCount);

public sealed record EmployeeDepartmentSummaryResponse(
    string Scope,
    IReadOnlyList<EmployeeDepartmentCountResponse> Departments);

public sealed record EmployeeOverviewResponse(
    IReadOnlyList<EmployeeResponse> Items,
    int TotalCount,
    EmployeeSummaryResponse Summary);

public sealed record EmployeeResponse(
    Guid Id,
    string Code,
    string FullName,
    string Email,
    string Role,
    DateOnly HireDate,
    bool IsActive,
    int DepartmentId,
    string DepartmentName,
    Guid? ManagerId,
    string? ManagerName);

public sealed record ResetEmployeePasswordRequest(string NewPassword);

public sealed record UpdateEmployeeRequest(
    string Code,
    string FullName,
    string Email,
    string Role,
    DateOnly HireDate,
    int DepartmentId,
    Guid? ManagerId);
