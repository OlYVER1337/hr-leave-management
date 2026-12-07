import { cleanup, fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { Department, Employee } from '../types';
import { deactivateEmployee, getAvailableRoles, getDepartments, getEmployeeOverviewPage, getEmployeePage, getEmployeeRoles, grantEmployeeRole, revokeEmployeeRole, saveEmployee } from '../services/hrService';
import { EmployeesPage } from './EmployeesPage';

const mocks = vi.hoisted(() => ({
  useAuth: vi.fn(),
  notify: vi.fn(),
  deactivateEmployee: vi.fn(),
  getDepartments: vi.fn(),
  getEmployeePage: vi.fn(),
  getEmployeeOverviewPage: vi.fn(),
  saveEmployee: vi.fn(),
  getAvailableRoles: vi.fn(),
  getEmployeeRoles: vi.fn(),
  grantEmployeeRole: vi.fn(),
  revokeEmployeeRole: vi.fn(),
}));

vi.mock('../contexts', () => ({ useAuth: mocks.useAuth }));
vi.mock('../services/config', () => ({
  DEMO_MODE: false,
  HR_API_BASE_URL: '/hr-api',
  LEAVE_API_BASE_URL: '/leave-api',
  TOKEN_STORAGE_KEY: 'hr_leave_access_token',
  USER_STORAGE_KEY: 'hr_leave_user',
}));
vi.mock('../components/ToastProvider', () => ({ useToast: () => mocks.notify }));
vi.mock('../services/hrService', () => ({
  deactivateEmployee: mocks.deactivateEmployee,
  getDepartments: mocks.getDepartments,
  getEmployeePage: mocks.getEmployeePage,
  getEmployeeOverviewPage: mocks.getEmployeeOverviewPage,
  saveEmployee: mocks.saveEmployee,
  getAvailableRoles: mocks.getAvailableRoles,
  getEmployeeRoles: mocks.getEmployeeRoles,
  grantEmployeeRole: mocks.grantEmployeeRole,
  revokeEmployeeRole: mocks.revokeEmployeeRole,
}));

const department: Department = { id: 1, name: 'Kỹ thuật' };
const secondDepartment: Department = { id: 2, name: 'Văn phòng Hà Nội' };
const employees: Employee[] = Array.from({ length: 25 }, (_, index) => {
  const number = index + 1;
  const suffix = String(number).padStart(2, '0');
  return {
    id: `employee-${number}`,
    code: `E${suffix}`,
    fullName: `Nhân viên ${suffix}`,
    email: `employee${suffix}@example.com`,
    role: 'Employee',
    hireDate: '2024-01-01',
    isActive: true,
    departmentId: department.id,
    departmentName: department.name,
    managerId: null,
    managerName: null,
  };
});

describe('EmployeesPage filtering, sorting and pagination', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    mocks.useAuth.mockReturnValue({
      user: {
        id: 'hr-1',
        fullName: 'HR User',
        email: 'hr@example.com',
        role: 'HR',
        accessToken: 'test-token',
        permissions: [{"p":"employees.read","s":["All"]},{"p":"roles.manage","s":["All"]},{"p":"employees.create","s":["All"]},{"p":"employees.update","s":["All"]},{"p":"employees.deactivate","s":["All"]},{"p":"employees.password.reset","s":["All"]},{"p":"departments.create","s":["All"]},{"p":"departments.update","s":["All"]},{"p":"departments.delete","s":["All"]},{"p":"leave-policies.create","s":["All"]},{"p":"leave-policies.update","s":["All"]},{"p":"leave-types.create","s":["All"]},{"p":"leave-types.update","s":["All"]},{"p":"holidays.create","s":["All"]},{"p":"holidays.update","s":["All"]},{"p":"holidays.delete","s":["All"]},{"p":"leaves.read","s":["All"]},{"p":"leaves.create","s":["Self"]},{"p":"leaves.decide","s":["All"]},{"p":"leaves.cancel","s":["Self"]}],
      },
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    vi.mocked(getEmployeePage).mockImplementation(async (query) => {
      const search = query.search?.toLocaleLowerCase('vi-VN') ?? '';
      const filtered = employees.filter((employee) =>
        (!search || [employee.fullName, employee.code, employee.email, employee.departmentName].some((value) => value.toLocaleLowerCase('vi-VN').includes(search))) &&
        (!query.role || employee.role === query.role) &&
        (query.isActive === undefined || employee.isActive === query.isActive) &&
        (query.departmentId === undefined || employee.departmentId === query.departmentId));
      const collator = new Intl.Collator('vi', { sensitivity: 'base', numeric: true });
      const sorted = [...filtered].sort((left, right) => {
        const field = query.sortBy ?? 'fullName';
        const leftValue = String(left[field] ?? '');
        const rightValue = String(right[field] ?? '');
        return collator.compare(leftValue, rightValue) * (query.sortDirection === 'desc' ? -1 : 1) || left.id.localeCompare(right.id);
      });
      const offset = (query.page - 1) * query.pageSize;
      return { items: sorted.slice(offset, offset + query.pageSize), totalCount: sorted.length };
    });
    vi.mocked(getDepartments).mockResolvedValue([department]);
    vi.mocked(getEmployeeOverviewPage).mockImplementation(async (query) => ({
      ...await vi.mocked(getEmployeePage)(query),
      summary: { total: 25, active: 25, managers: 0 },
    }));
    vi.mocked(deactivateEmployee).mockResolvedValue(undefined);
    vi.mocked(saveEmployee).mockResolvedValue(employees[0]);
    vi.mocked(getAvailableRoles).mockResolvedValue([
      {
        code: 'Manager',
        name: 'Quản lý',
        description: 'Quản lý trực tiếp nhân viên.',
        isSystem: true,
      },
    ]);
    vi.mocked(getEmployeeRoles).mockResolvedValue([]);
    vi.mocked(grantEmployeeRole).mockResolvedValue({
      roleCode: 'Manager',
      roleName: 'Quản lý',
      grantedAtUtc: '2026-11-30T08:00:00Z',
      expiresAtUtc: null,
      grantedByEmployeeId: 'hr-1',
    });
    vi.mocked(revokeEmployeeRole).mockResolvedValue(undefined);
  });

  it('loads employee summary in one request instead of three count queries', async () => {
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');

    expect(getEmployeeOverviewPage).toHaveBeenCalledTimes(1);
    expect(getEmployeeOverviewPage).toHaveBeenCalledWith(
      expect.objectContaining({ page: 1, pageSize: 10 }),
    );
    const totalMetric = screen.getByText('Tổng số nhân viên').closest('.summary-metric');
    expect(totalMetric?.textContent).toContain('25');
  });

  it('paginates employee rows and returns to the first page when filtering', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    expect(screen.getByText('Trang 1 / 3')).toBeInTheDocument();
    expect(screen.queryByText('Nhân viên 11')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Trang sau' }));
    expect(screen.getByText('Nhân viên 11')).toBeInTheDocument();
    expect(screen.getByText('Trang 2 / 3')).toBeInTheDocument();
    expect(screen.queryByText('Nhân viên 01')).not.toBeInTheDocument();

    await user.type(screen.getByRole('textbox', { name: 'Tìm nhân viên' }), 'Nhân viên 20');
    expect(await screen.findByText('Trang 1 / 1')).toBeInTheDocument();
    expect(await screen.findByText('Nhân viên 20')).toBeInTheDocument();
    expect(screen.queryByText('Nhân viên 11')).not.toBeInTheDocument();
    expect(document.querySelector('.table-footer')?.textContent).toContain('Đang hiển thị 1–1 / 1 nhân viên');
  });

  it('supports changing the number of employees per page', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    await user.selectOptions(screen.getByRole('combobox', { name: 'Số nhân viên mỗi trang' }), '25');

    expect(screen.getByText('Trang 1 / 1')).toBeInTheDocument();
    expect(await screen.findByText('Nhân viên 25')).toBeInTheDocument();
    expect(within(screen.getByRole('table')).getAllByRole('row')).toHaveLength(26);
    expect(document.querySelector('.table-footer')?.textContent).toContain('Đang hiển thị 1–25 / 25 nhân viên');
    await waitFor(() => expect(getEmployeeOverviewPage).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: 1, pageSize: 25 }),
    ));

    fireEvent.change(screen.getByRole('combobox', { name: 'Lọc theo trạng thái' }), {
      target: { value: 'Inactive' },
    });
    expect(screen.getByRole('button', { name: 'Trang trước' })).toBeDisabled();
    expect(screen.getByRole('button', { name: 'Trang sau' })).toBeDisabled();
  });

  it('requests the matching API page when navigating through employee pages', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);
    await screen.findByText('Nhân viên 01');

    const matchingBlockCalls = () => vi.mocked(getEmployeeOverviewPage).mock.calls.filter(([query]) =>
      query.pageSize === 10 && query.sortBy === 'fullName' &&
      query.sortDirection === 'asc' && query.search === undefined).length;
    expect(matchingBlockCalls()).toBe(1);
    expect(getEmployeeOverviewPage).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: 1, pageSize: 10 }),
    );

    await user.click(screen.getByRole('button', { name: 'Trang 2' }));
    expect(await screen.findByText('Nhân viên 11')).toBeInTheDocument();
    await waitFor(() => expect(matchingBlockCalls()).toBe(2));
    expect(getEmployeeOverviewPage).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: 2, pageSize: 10 }),
    );

    await user.click(screen.getByRole('button', { name: 'Trang 3' }));
    expect(await screen.findByText('Nhân viên 21')).toBeInTheDocument();
    await waitFor(() => expect(matchingBlockCalls()).toBe(3));
    expect(getEmployeeOverviewPage).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: 3, pageSize: 10 }),
    );
  });

  it('sorts employees by name in ascending and descending order', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    const sortByName = screen.getByRole('button', { name: 'Sắp xếp theo họ tên' });
    const rows = () => within(screen.getByRole('table')).getAllByRole('row');

    await user.click(sortByName);
    await waitFor(() => {
      expect(within(rows()[1]).getByText('Nhân viên 25')).toBeInTheDocument();
      expect(rows()[0].querySelector('th')).toHaveAttribute('aria-sort', 'descending');
    });

    // Sorting triggers a reload that temporarily unmounts the table. Query the
    // newly rendered button instead of reusing the detached first reference.
    await user.click(screen.getByRole('button', { name: 'Sắp xếp theo họ tên' }));
    await waitFor(() => {
      expect(within(rows()[1]).getByText('Nhân viên 01')).toBeInTheDocument();
      expect(rows()[0].querySelector('th')).toHaveAttribute('aria-sort', 'ascending');
    });
  });

  it('filters employees by the selected department name', async () => {
    const user = userEvent.setup();
    const employeesAcrossDepartments = employees.map((employee, index) =>
      index % 2 === 0
        ? employee
        : { ...employee, departmentId: secondDepartment.id, departmentName: secondDepartment.name },
    );
    vi.mocked(getEmployeePage).mockImplementation(async (query) => {
      const search = query.search?.toLocaleLowerCase('vi-VN') ?? '';
      const filtered = employeesAcrossDepartments.filter((employee) =>
        (!search || [employee.fullName, employee.code, employee.email, employee.departmentName].some((value) => value.toLocaleLowerCase('vi-VN').includes(search))) &&
        (!query.role || employee.role === query.role) &&
        (query.isActive === undefined || employee.isActive === query.isActive) &&
        (query.departmentId === undefined || employee.departmentId === query.departmentId));
      const offset = (query.page - 1) * query.pageSize;
      return { items: filtered.slice(offset, offset + query.pageSize), totalCount: filtered.length };
    });
    vi.mocked(getDepartments).mockResolvedValue([department, secondDepartment]);

    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Lọc theo phòng ban' }),
      String(secondDepartment.id),
    );

    expect(screen.getByText('Nhân viên 02')).toBeInTheDocument();
    expect(screen.queryByText('Nhân viên 01')).not.toBeInTheDocument();
    expect(document.querySelector('.table-footer')?.textContent).toContain('1–10 / 12');
  });

  it('does not offer HR as a role in the normal employee creation form', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    await user.click(screen.getByRole('button', { name: 'Thêm nhân viên' }));

    const roleSelect = screen.getByRole('combobox', { name: 'Phân loại hồ sơ *' });
    expect(within(roleSelect).queryByRole('option', { name: 'Nhân sự' })).not.toBeInTheDocument();
    expect(within(roleSelect).getByRole('option', { name: 'Nhân viên' })).toBeInTheDocument();
    expect(within(roleSelect).getByRole('option', { name: 'Quản lý' })).toBeInTheDocument();
  });

  it('hides direct-manager assignment for Manager profiles', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    await user.click(screen.getByRole('button', { name: 'Thêm nhân viên' }));

    expect(screen.getByLabelText('Quản lý trực tiếp')).toBeInTheDocument();
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Phân loại hồ sơ *' }),
      'Manager',
    );

    expect(screen.queryByLabelText('Quản lý trực tiếp')).not.toBeInTheDocument();
    expect(screen.getByText(/Chỉ hồ sơ Nhân viên mới được phân công quản lý trực tiếp/)).toBeInTheDocument();
  });

  it('shows role management only for active Manager profiles when the caller has roles.manage', async () => {
    const manager = { ...employees[0], role: 'Manager' as const };
    vi.mocked(getEmployeeOverviewPage).mockResolvedValue({
      items: [manager],
      totalCount: 1,
      summary: { total: 1, active: 1, managers: 1 },
    });

    const firstRender = render(<EmployeesPage />);
    await screen.findByText(manager.fullName);
    expect(screen.getByRole('button', { name: `Quản lý vai trò của ${manager.fullName}` })).toBeInTheDocument();
    firstRender.unmount();

    mocks.useAuth.mockReturnValue({
      user: {
        id: 'hr-1',
        fullName: 'HR User',
        email: 'hr@example.com',
        role: 'HR',
        accessToken: 'test-token',
        permissions: [
          { p: 'employees.read', s: ['All'] },
          { p: 'roles.manage', s: ['All'] },
        ],
      },
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    const inactiveManager = { ...manager, isActive: false };
    vi.mocked(getEmployeeOverviewPage).mockResolvedValue({
      items: [inactiveManager],
      totalCount: 1,
      summary: { total: 1, active: 0, managers: 0 },
    });
    render(<EmployeesPage />);
    await screen.findByText(manager.fullName);
    expect(screen.queryByRole('button', { name: `Quản lý vai trò của ${manager.fullName}` })).not.toBeInTheDocument();
    cleanup();

    mocks.useAuth.mockReturnValue({
      user: {
        id: 'employee-1',
        fullName: 'Employee User',
        email: 'employee@example.com',
        role: 'Employee',
        accessToken: 'test-token',
        permissions: [{ p: 'employees.read', s: ['All'] }],
      },
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    render(<EmployeesPage />);
    await screen.findByText(manager.fullName);
    expect(screen.queryByRole('button', { name: `Quản lý vai trò của ${manager.fullName}` })).not.toBeInTheDocument();
  });

  it('loads the allowlisted Manager role and grants it to an eligible employee', async () => {
    const user = userEvent.setup();
    const manager = { ...employees[0], role: 'Manager' as const };
    vi.mocked(getEmployeeOverviewPage).mockResolvedValue({
      items: [manager],
      totalCount: 1,
      summary: { total: 1, active: 1, managers: 1 },
    });
    vi.mocked(getEmployeeRoles).mockResolvedValue([
      {
        roleCode: 'Employee',
        roleName: 'Nhân viên',
        grantedAtUtc: '2026-01-01T00:00:00Z',
        expiresAtUtc: null,
        grantedByEmployeeId: null,
      },
    ]);
    vi.mocked(grantEmployeeRole).mockImplementation(async () => {
      vi.mocked(getEmployeeRoles).mockResolvedValue([
        {
          roleCode: 'Employee',
          roleName: 'Nhân viên',
          grantedAtUtc: '2026-01-01T00:00:00Z',
          expiresAtUtc: null,
          grantedByEmployeeId: null,
        },
        {
          roleCode: 'Manager',
          roleName: 'Quản lý',
          grantedAtUtc: '2026-11-30T08:00:00Z',
          expiresAtUtc: null,
          grantedByEmployeeId: 'hr-1',
        },
      ]);
      return {
        roleCode: 'Manager',
        roleName: 'Quản lý',
        grantedAtUtc: '2026-11-30T08:00:00Z',
        expiresAtUtc: null,
        grantedByEmployeeId: 'hr-1',
      };
    });
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true);

    render(<EmployeesPage />);

    await screen.findByText(manager.fullName);
    await user.click(screen.getByRole('button', { name: `Quản lý vai trò của ${manager.fullName}` }));

    expect(await screen.findByRole('heading', { name: `Quản lý vai trò · ${manager.fullName}` })).toBeInTheDocument();
    expect(screen.getByText(/không có quyền HR, Auditor hoặc scope All/i)).toBeInTheDocument();
    const activeRolesSection = screen.getByRole('heading', { name: 'Vai trò đang hiệu lực' }).closest('section');
    expect(activeRolesSection).not.toBeNull();
    expect(await within(activeRolesSection!).findByText('Nhân viên')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Cấp vai trò Manager' })).toBeInTheDocument();
    expect(screen.queryByText('Auditor')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Cấp vai trò Manager' }));

    await waitFor(() => expect(grantEmployeeRole).toHaveBeenCalledWith(manager.id, 'Manager'));
    expect(await screen.findByText('Nhân viên đã có quyền Quản lý trực tiếp.')).toBeInTheDocument();
    expect(confirm).toHaveBeenCalledOnce();
    confirm.mockRestore();
  });

  it('allows Manager revocation only through the role dialog action', async () => {
    const user = userEvent.setup();
    const manager = { ...employees[0], role: 'Manager' as const };
    vi.mocked(getEmployeeOverviewPage).mockResolvedValue({
      items: [manager],
      totalCount: 1,
      summary: { total: 1, active: 1, managers: 1 },
    });
    vi.mocked(getEmployeeRoles).mockResolvedValue([
      {
        roleCode: 'Manager',
        roleName: 'Quản lý',
        grantedAtUtc: '2026-11-01T08:00:00Z',
        expiresAtUtc: null,
        grantedByEmployeeId: 'hr-1',
      },
    ]);
    const confirm = vi.spyOn(window, 'confirm').mockReturnValue(true);

    render(<EmployeesPage />);

    await screen.findByText(manager.fullName);
    await user.click(screen.getByRole('button', { name: `Quản lý vai trò của ${manager.fullName}` }));
    expect(await screen.findByRole('button', { name: 'Thu hồi Manager' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Thu hồi Manager' }));

    await waitFor(() => expect(revokeEmployeeRole).toHaveBeenCalledWith(manager.id, 'Manager'));
    expect(confirm).toHaveBeenCalledOnce();
    confirm.mockRestore();
  });

  it('shows the employee code as system-generated instead of editable input', async () => {
    const user = userEvent.setup();
    render(<EmployeesPage />);

    await screen.findByText('Nhân viên 01');
    await user.click(screen.getByRole('button', { name: 'Thêm nhân viên' }));

    const codeInput = screen.getByLabelText('Mã nhân viên');
    expect(codeInput).toHaveValue('Tự động sinh sau khi tạo');
    expect(codeInput).toHaveAttribute('readonly');
    expect(screen.getByText('Mã được hệ thống tạo tự động và không thể thay đổi.')).toBeInTheDocument();
  });
});
