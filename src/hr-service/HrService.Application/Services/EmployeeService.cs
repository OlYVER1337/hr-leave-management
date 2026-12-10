using HrService.Application.Abstractions;
using HrService.Application.Common;
using HrService.Application.Dtos;
using HrService.Domain.Entities;
using System.Net.Mail;

namespace HrService.Application.Services;

public sealed class EmployeeService(
    IEmployeeRepository employeeRepository,
    IDepartmentRepository departmentRepository,
    IPasswordHasher passwordHasher,
    IRefreshTokenRepository refreshTokenRepository,
    IAgentRepository agentRepository,
    IUserRoleRepository userRoleRepository,
    TimeProvider timeProvider,
    IUnitOfWork unitOfWork)
{
    private const int MinimumPasswordLength = 12;
    private const int MaximumPasswordLength = 30;

    public async Task<IReadOnlyList<EmployeeResponse>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        var employees = await employeeRepository.ListAsync(cancellationToken);

        return employees.Select(ToResponse).ToArray();
    }

    public async Task<IReadOnlyList<EmployeeResponse>> GetVisibleAsync(
        Guid actorId,
        EffectiveAuthorization authorization,
        CancellationToken cancellationToken = default)
    {
        var scopes = GetEmployeeReadScopes(actorId, authorization);
        var employees = await employeeRepository.ListVisibleAsync(
            actorId,
            scopes.IncludeSelf,
            scopes.IncludeTeam,
            scopes.IncludeAll,
            cancellationToken);
        return employees.Select(ToResponse).ToArray();
    }

    public async Task<EmployeeSummaryResponse> GetVisibleSummaryAsync(
        Guid actorId,
        EffectiveAuthorization authorization,
        CancellationToken cancellationToken = default)
    {
        var scopes = GetEmployeeReadScopes(actorId, authorization);
        var counts = await employeeRepository.GetVisibleSummaryAsync(
            actorId,
            scopes.IncludeSelf,
            scopes.IncludeTeam,
            scopes.IncludeAll,
            cancellationToken);

        return new EmployeeSummaryResponse(
            counts.Total,
            counts.Active,
            counts.Managers);
    }

    public async Task<EmployeeDepartmentSummaryResponse> GetVisibleDepartmentSummaryAsync(
        Guid actorId,
        EffectiveAuthorization authorization,
        string? role,
        bool? isActive,
        CancellationToken cancellationToken = default)
    {
        var scopes = GetEmployeeReadScopes(actorId, authorization);
        Role? roleFilter = null;
        if (!string.IsNullOrWhiteSpace(role))
        {
            if (!Enum.TryParse<Role>(role, ignoreCase: true, out var parsedRole) || !Enum.IsDefined(parsedRole))
                throw Problems.Invalid("role", "Role must be HR, Manager, or Employee.");
            roleFilter = parsedRole;
        }

        var rows = await employeeRepository.GetVisibleDepartmentSummaryAsync(
            actorId,
            scopes.IncludeSelf,
            scopes.IncludeTeam,
            scopes.IncludeAll,
            roleFilter,
            isActive,
            cancellationToken);

        var scope = scopes.IncludeAll ? "All" : scopes.IncludeTeam ? "Team" : "Self";
        return new EmployeeDepartmentSummaryResponse(
            scope,
            rows.Select(item => new EmployeeDepartmentCountResponse(
                item.DepartmentName,
                item.EmployeeCount)).ToArray());
    }

    public async Task<PagedEmployeeResponse> GetVisiblePagedAsync(
        Guid actorId,
        EffectiveAuthorization authorization,
        int page,
        int pageSize,
        string? search,
        string? role,
        bool? isActive,
        int? departmentId,
        string? sortBy,
        string? sortDirection,
        bool directReportsOnly,
        CancellationToken cancellationToken = default)
    {
        var scopes = GetEmployeeReadScopes(actorId, authorization);
        if (directReportsOnly && !authorization.HasScope("employees.read", "Team"))
            throw new ForbiddenException();

        var normalizedPage = Math.Max(1, page);
        var normalizedSize = Math.Clamp(pageSize, 1, 100);
        Role? roleFilter = null;
        if (!string.IsNullOrWhiteSpace(role))
        {
            if (!Enum.TryParse<Role>(role, ignoreCase: true, out var parsedRole) || !Enum.IsDefined(parsedRole))
                throw Problems.Invalid("role", "Role must be HR, Manager, or Employee.");
            roleFilter = parsedRole;
        }

        var descending = string.Equals(sortDirection, "desc", StringComparison.OrdinalIgnoreCase);
        var (items, totalCount) = await employeeRepository.ListVisiblePageAsync(
            actorId,
            scopes.IncludeSelf,
            scopes.IncludeTeam,
            scopes.IncludeAll,
            directReportsOnly,
            search,
            roleFilter,
            isActive,
            departmentId,
            sortBy ?? "fullName",
            descending,
            normalizedPage,
            normalizedSize,
            cancellationToken);

        return new PagedEmployeeResponse(items.Select(item => ToResponse(item)).ToArray(), totalCount);
    }

    public async Task<EmployeeOverviewResponse> GetVisibleOverviewPagedAsync(
        Guid actorId,
        EffectiveAuthorization authorization,
        int page,
        int pageSize,
        string? search,
        string? role,
        bool? isActive,
        int? departmentId,
        string? sortBy,
        string? sortDirection,
        CancellationToken cancellationToken = default)
    {
        var paged = await GetVisiblePagedAsync(
            actorId, authorization, page, pageSize, search, role, isActive,
            departmentId, sortBy, sortDirection, false, cancellationToken);
        var summary = await GetVisibleSummaryAsync(actorId, authorization, cancellationToken);

        return new EmployeeOverviewResponse(paged.Items, paged.TotalCount, summary);
    }

    public async Task<IReadOnlyList<EmployeeLookupResponse>> GetLookupsAsync(
        IReadOnlyCollection<Guid> employeeIds,
        Guid requesterId,
        EffectiveAuthorization authorization,
        CancellationToken cancellationToken = default)
    {
        var scopes = GetEmployeeReadScopes(requesterId, authorization);
        if (employeeIds.Count > 100)
            throw Problems.Invalid("ids", "At most 100 employee IDs can be requested at once.");

        var employees = await employeeRepository.ListVisibleByIdsAsync(
            requesterId,
            scopes.IncludeSelf,
            scopes.IncludeTeam,
            scopes.IncludeAll,
            employeeIds,
            cancellationToken);

        return employees.Select(employee => new EmployeeLookupResponse(
            employee.Id,
            employee.Code,
            employee.FullName,
            employee.Role.ToString(),
            employee.IsActive,
            employee.DepartmentId,
            employee.ManagerId,
            employee.DepartmentName,
            employee.ManagerName)).ToArray();
    }

    public async Task<EmployeeResponse> GetVisibleByIdAsync(
        Guid id,
        Guid actorId,
        EffectiveAuthorization authorization,
        CancellationToken cancellationToken = default)
    {
        var scopes = GetEmployeeReadScopes(actorId, authorization);
        var employee = await employeeRepository.GetByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Employee with id '{id}' was not found.");

        var isVisible =
            scopes.IncludeAll ||
            (scopes.IncludeSelf && employee.Id == actorId) ||
            (scopes.IncludeTeam && employee.IsActive && employee.ManagerId == actorId);

        if (!isVisible)
            throw new NotFoundException($"Employee with id '{id}' was not found.");

        return ToResponse(employee);
    }

    public async Task<EmployeeResponse> GetByIdAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var employee = await employeeRepository.GetByIdAsync(id, cancellationToken);
        return employee is null
            ? throw new NotFoundException($"Employee with id '{id}' was not found.")
            : ToResponse(employee);
    }

    public async Task<EmployeeLookupResponse> GetLookupAsync(
        Guid id,
        Guid requesterId,
        EffectiveAuthorization authorization,
        CancellationToken cancellationToken = default)
    {
        var scopes = authorization.GetScopes("employees.read");
        var canReadAll = scopes.Contains("All", StringComparer.OrdinalIgnoreCase);
        var canReadSelf = scopes.Contains("Self", StringComparer.OrdinalIgnoreCase);
        var canReadTeam = scopes.Contains("Team", StringComparer.OrdinalIgnoreCase);
        var isSelf = requesterId == id;

        if (!canReadAll && !(canReadSelf && isSelf) && !canReadTeam)
        {
            throw new ForbiddenException();
        }

        var employee = await GetByIdAsync(id, cancellationToken);

        // Kiểm tra quyền trên chính snapshot vừa đọc để tránh race khi nhân viên đổi Manager/deactivate.
        var isVisible =
            canReadAll ||
            (canReadSelf && employee.Id == requesterId) ||
            (canReadTeam && employee.IsActive && employee.ManagerId == requesterId);

        if (!isVisible)
        {
            throw new ForbiddenException();
        }

        return ToLookupResponse(employee);
    }

    public async Task<IReadOnlyList<EmployeeLookupResponse>> GetTeamLookupAsync(
        Guid managerId,
        CancellationToken cancellationToken = default)
    {
        var employees = await GetTeamAsync(managerId, cancellationToken);
        return employees.Select(ToLookupResponse).ToArray();
    }

    public Task<IReadOnlyList<Guid>> GetTeamEmployeeIdsAsync(
        Guid managerId,
        CancellationToken cancellationToken = default) =>
        employeeRepository.GetDirectReportIdsAsync(managerId, cancellationToken);

    public async Task<IReadOnlyList<EmployeeResponse>> GetTeamAsync(
        Guid managerId,
        CancellationToken cancellationToken = default)
    {
        var employees = await employeeRepository.GetDirectReportsAsync(managerId, cancellationToken);
        return employees.Select(ToResponse).ToArray();
    }

    public async Task ChangePasswordAsync(
        Guid id,
        ChangeEmployeePasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        var newPassword = request.NewPassword;
        if (string.IsNullOrEmpty(newPassword) ||
            newPassword.Length < MinimumPasswordLength ||
            newPassword.Length > MaximumPasswordLength)
        {
            throw Problems.Invalid(
                "newPassword",
                $"Password must contain between {MinimumPasswordLength} and {MaximumPasswordLength} characters.");
        }

        var employee = await employeeRepository.GetForUpdateByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Employee with id '{id}' was not found.");

        if (!employee.IsActive ||
            string.IsNullOrEmpty(request.CurrentPassword) ||
            !passwordHasher.Verify(employee, request.CurrentPassword))
        {
            throw new UnauthorizedException("Current password is incorrect.");
        }

        employee.PasswordHash = passwordHasher.Hash(employee, newPassword);
        await agentRepository.RevokeSessionsAsync(
            employee.Id,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);
        await refreshTokenRepository.RevokeAllAsync(
            employee.Id,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    public async Task<EmployeeResponse> CreateAsync(
        CreateEmployeeRequest request,
        CancellationToken cancellationToken = default)
    {
        var fullName = request.FullName?.Trim();
        var email = request.Email?.Trim().ToLowerInvariant();
        var roleName = request.Role?.Trim();
        var password = request.Password;
        var errors = new ValidationErrors();

        if (string.IsNullOrWhiteSpace(fullName) || fullName.Length > 150)
        {
            errors.Add("fullName", "Full name is required and cannot exceed 150 characters.");
        }

        if (string.IsNullOrWhiteSpace(email) || email.Length > 200 || !IsValidEmail(email))
        {
            errors.Add("email", "A valid email of at most 200 characters is required.");
        }

        if (string.IsNullOrEmpty(password) ||
            password.Length < MinimumPasswordLength ||
            password.Length > MaximumPasswordLength)
        {
            errors.Add(
                "password",
                $"Password must contain between {MinimumPasswordLength} and {MaximumPasswordLength} characters.");
        }

        if (!Enum.TryParse<Role>(roleName, ignoreCase: true, out var role) ||
            !Enum.IsDefined(role) ||
            role == Role.HR)
        {
            errors.Add("role", "Chỉ được tạo nhân viên với vai trò Employee hoặc Manager. Không cấp quyền HR qua chức năng tạo nhân viên.");
        }

        if (request.HireDate == default)
        {
            errors.Add("hireDate", "Hire date is required.");
        }

        errors.ThrowIfAny();

        if (role != Role.Employee && request.ManagerId.HasValue)
            throw Problems.Invalid("managerId", "Chỉ hồ sơ Nhân viên mới được gán quản lý trực tiếp.");

        if (await employeeRepository.ExistsByEmailAsync(email!, cancellationToken: cancellationToken))
        {
            throw new ConflictException($"Email '{email}' is already in use.");
        }

        var department = await departmentRepository.GetByIdAsync(
            request.DepartmentId,
            cancellationToken);
        if (department is null)
        {
            throw new NotFoundException($"Department with id '{request.DepartmentId}' was not found.");
        }

        Employee? manager = null;
        if (request.ManagerId.HasValue)
        {
            manager = await employeeRepository.GetActiveManagerByIdAsync(
                request.ManagerId.Value,
                timeProvider.GetUtcNow().UtcDateTime,
                cancellationToken);
            if (manager is null)
            {
                throw new RequestValidationException(new Dictionary<string, string[]>
                {
                    ["managerId"] = ["Manager must be active and have leaves.decide with Team or All scope."]
                });
            }
        }

        var employeeId = Guid.NewGuid();
        var code = CreateEmployeeCode(employeeId);
        while (await employeeRepository.ExistsByCodeAsync(
                   code,
                   cancellationToken: cancellationToken))
        {
            employeeId = Guid.NewGuid();
            code = CreateEmployeeCode(employeeId);
        }

        var employee = new Employee
        {
            Id = employeeId,
            Code = code,
            FullName = fullName!,
            Email = email!,
            Role = role,
            HireDate = request.HireDate,
            IsActive = true,
            DepartmentId = department.Id,
            Department = department,
            ManagerId = manager?.Id,
            Manager = manager
        };
        employee.PasswordHash = passwordHasher.Hash(employee, password!);

        // Mọi hồ sơ mới chỉ nhận baseline Employee; phân loại Manager không tự cấp quyền duyệt.
        // Một SaveChanges lưu cả Employee và UserRole trong cùng transaction do EF quản lý.
        // Không mở transaction thủ công bên ngoài execution strategy đang bật EnableRetryOnFailure.
        var employeeRole = await userRoleRepository.GetRoleByCodeAsync(
            "Employee",
            cancellationToken);
        if (employeeRole is null || !employeeRole.IsActive)
        {
            throw new InvalidOperationException(
                "Authorization baseline role 'Employee' is missing or inactive. Ensure AuthorizationSeeder has run.");
        }

        employeeRepository.Add(employee);
        userRoleRepository.Add(new UserRole
        {
            EmployeeId = employee.Id,
            RoleId = employeeRole.Id,
            GrantedAtUtc = timeProvider.GetUtcNow().UtcDateTime
        });

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ToResponse(employee);
    }

    public async Task<EmployeeResponse> UpdateAsync(
        Guid id,
        UpdateEmployeeRequest request,
        CancellationToken cancellationToken = default)
    {
        var employee = await employeeRepository.GetForUpdateByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Employee with id '{id}' was not found.");

        var code = request.Code?.Trim();
        var fullName = request.FullName?.Trim();
        var email = request.Email?.Trim().ToLowerInvariant();
        var roleName = request.Role?.Trim();
        var errors = new ValidationErrors();

        if (string.IsNullOrWhiteSpace(code) || code.Length > 20)
        {
            errors.Add("code", "Employee code is required and cannot exceed 20 characters.");
        }

        if (string.IsNullOrWhiteSpace(fullName) || fullName.Length > 150)
        {
            errors.Add("fullName", "Full name is required and cannot exceed 150 characters.");
        }

        if (string.IsNullOrWhiteSpace(email) || email.Length > 200 || !IsValidEmail(email))
        {
            errors.Add("email", "A valid email of at most 200 characters is required.");
        }

        if (!Enum.TryParse<Role>(roleName, ignoreCase: true, out var role) || !Enum.IsDefined(role))
        {
            errors.Add("role", "Vai trò nhân viên không hợp lệ.");
        }
        else if (employee.Role == Role.HR && role != Role.HR)
        {
            errors.Add("role", "Không thể thay đổi phân loại HR bằng chức năng sửa hồ sơ nhân viên.");
        }
        else if (employee.Role != Role.HR && role == Role.HR)
        {
            errors.Add("role", "Không cấp quyền HR qua chức năng sửa hồ sơ nhân viên.");
        }

        if (request.HireDate == default)
        {
            errors.Add("hireDate", "Hire date is required.");
        }

        errors.ThrowIfAny();

        if (role != Role.Employee && request.ManagerId.HasValue)
            throw Problems.Invalid("managerId", "Chỉ hồ sơ Nhân viên mới được gán quản lý trực tiếp.");

        if (await employeeRepository.ExistsByCodeAsync(code!, id, cancellationToken))
        {
            throw new ConflictException($"Employee code '{code}' is already in use.");
        }

        if (await employeeRepository.ExistsByEmailAsync(email!, id, cancellationToken))
        {
            throw new ConflictException($"Email '{email}' is already in use.");
        }

        if (employee.Role == Role.Manager &&
            role != Role.Manager &&
            await employeeRepository.GetActiveManagerByIdAsync(
                id,
                timeProvider.GetUtcNow().UtcDateTime,
                cancellationToken) is not null)
        {
            throw new ConflictException(
                "Hãy thu hồi vai trò Manager trong phần Quản lý vai trò trước khi đổi phân loại hồ sơ.");
        }

        if (employee.Role == Role.Manager &&
            role != Role.Manager &&
            await employeeRepository.HasDirectReportsAsync(id, cancellationToken))
        {
            throw new ConflictException("An employee with direct reports cannot be changed from the Manager role.");
        }

        var department = await departmentRepository.GetByIdAsync(
            request.DepartmentId,
            cancellationToken)
            ?? throw new NotFoundException($"Department with id '{request.DepartmentId}' was not found.");

        Employee? manager = null;
        if (request.ManagerId.HasValue)
        {
            if (request.ManagerId.Value == id)
            {
                throw Problems.Invalid("managerId", "An employee cannot be their own manager.");
            }

            manager = await employeeRepository.GetActiveManagerByIdAsync(
                request.ManagerId.Value,
                timeProvider.GetUtcNow().UtcDateTime,
                cancellationToken);
            if (manager is null)
            {
                throw Problems.Invalid("managerId", "Manager must be active and have leaves.decide with Team or All scope.");
            }
        }

        employee.Code = code!;
        employee.FullName = fullName!;
        employee.Email = email!;
        employee.Role = role;
        employee.HireDate = request.HireDate;
        employee.DepartmentId = department.Id;
        employee.Department = department;
        employee.ManagerId = manager?.Id;
        employee.Manager = manager;

        await unitOfWork.SaveChangesAsync(cancellationToken);

        return ToResponse(employee);
    }

    public async Task<EmployeeResponse> DeactivateAsync(
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var employee = await employeeRepository.GetForUpdateByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Employee with id '{id}' was not found.");

        if (employee.IsActive)
        {
            employee.IsActive = false;
            var revokedAtUtc = timeProvider.GetUtcNow().UtcDateTime;
            await agentRepository.RevokeSessionsAsync(
                employee.Id,
                revokedAtUtc,
                cancellationToken);
            await refreshTokenRepository.RevokeAllAsync(
                employee.Id,
                revokedAtUtc,
                cancellationToken);
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }

        return ToResponse(employee);
    }

    public async Task ResetPasswordAsync(
        Guid id,
        ResetEmployeePasswordRequest request,
        CancellationToken cancellationToken = default)
    {
        var password = request.NewPassword;
        if (string.IsNullOrEmpty(password) ||
            password.Length < MinimumPasswordLength ||
            password.Length > MaximumPasswordLength)
        {
            throw Problems.Invalid(
                "newPassword",
                $"Password must contain between {MinimumPasswordLength} and {MaximumPasswordLength} characters.");
        }

        var employee = await employeeRepository.GetForUpdateByIdAsync(id, cancellationToken)
            ?? throw new NotFoundException($"Employee with id '{id}' was not found.");

        employee.PasswordHash = passwordHasher.Hash(employee, password);
        await agentRepository.RevokeSessionsAsync(
            employee.Id,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);
        await refreshTokenRepository.RevokeAllAsync(
            employee.Id,
            timeProvider.GetUtcNow().UtcDateTime,
            cancellationToken);
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private static EmployeeReadScopes GetEmployeeReadScopes(
        Guid actorId,
        EffectiveAuthorization authorization)
    {
        if (actorId == Guid.Empty || !authorization.HasPermission("employees.read"))
            throw new ForbiddenException();

        var scopes = authorization.GetScopes("employees.read");
        var includeSelf = scopes.Contains("Self", StringComparer.OrdinalIgnoreCase);
        var includeTeam = scopes.Contains("Team", StringComparer.OrdinalIgnoreCase);
        var includeAll = scopes.Contains("All", StringComparer.OrdinalIgnoreCase);

        if (!includeSelf && !includeTeam && !includeAll)
            throw new ForbiddenException();

        return new EmployeeReadScopes(includeSelf, includeTeam, includeAll);
    }

    private readonly record struct EmployeeReadScopes(
        bool IncludeSelf,
        bool IncludeTeam,
        bool IncludeAll);

    private static bool IsValidEmail(string email)
    {
        try
        {
            return new MailAddress(email).Address == email;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static EmployeeResponse ToResponse(Employee employee) =>
        new(
            employee.Id,
            employee.Code,
            employee.FullName,
            employee.Email,
            employee.Role.ToString(),
            employee.HireDate,
            employee.IsActive,
            employee.DepartmentId,
            employee.Department?.Name ?? string.Empty,
            employee.ManagerId,
            employee.Manager?.FullName);

    private static EmployeeResponse ToResponse(EmployeeReadModel employee) =>
        new(
            employee.Id,
            employee.Code,
            employee.FullName,
            employee.Email,
            employee.Role.ToString(),
            employee.HireDate,
            employee.IsActive,
            employee.DepartmentId,
            employee.DepartmentName,
            employee.ManagerId,
            employee.ManagerName);

    private static EmployeeLookupResponse ToLookupResponse(EmployeeResponse employee) =>
        new(
            employee.Id,
            employee.Code,
            employee.FullName,
            employee.Role,
            employee.IsActive,
            employee.DepartmentId,
            employee.ManagerId,
            employee.DepartmentName,
            employee.ManagerName);

    private static string CreateEmployeeCode(Guid employeeId) =>
        $"EMP-{employeeId:N}"[..20].ToUpperInvariant();
}

public sealed record PagedEmployeeResponse(IReadOnlyList<EmployeeResponse> Items, int TotalCount);
