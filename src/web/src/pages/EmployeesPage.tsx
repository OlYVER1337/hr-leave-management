import { useCallback, useEffect, useMemo, useState, type FormEvent } from 'react';
import { ArrowDown, ArrowDownUp, ArrowUp, Building2, ChevronDown, Download, Edit3, Plus, Search, ShieldCheck, UserCheck, UserMinus, Users } from 'lucide-react';
import { Avatar, EmptyState, formatDate, PageHeader } from '../components/ui';
import { Modal } from '../components/Modal';
import { useToast } from '../components/ToastProvider';
import { useAuth } from '../contexts';
import { hasPermission } from '../utils/authorization';
import { deactivateEmployee, getDepartments, getEmployeePage, getEmployeeOverviewPage, getAvailableRoles, getEmployeeRoles, grantEmployeeRole, revokeEmployeeRole, saveEmployee, type EmployeeInput, type EmployeePageQuery, type RoleOption, type UserRoleAssignment } from '../services/hrService';
import { getApiErrorMessage } from '../services/apiClient';
import { DEMO_MODE } from '../services/config';
import type { Department, Employee, UserRole } from '../types';
import { Pagination } from '../components/Pagination';
import { usePagedBlock } from '../hooks/usePagedBlock';
import { getBusinessDate } from '../utils/businessTime';

const today = getBusinessDate;
const blankForm = (): EmployeeInput => ({ fullName: '', email: '', password: '', role: 'Employee', hireDate: today(), departmentId: 0, managerId: null });
const pageSizeOptions = [10, 25, 50];
type EmployeeSortField = 'fullName' | 'code' | 'departmentName' | 'role' | 'managerName' | 'hireDate' | 'isActive';
type SortDirection = 'asc' | 'desc';

export function EmployeesPage() {
  const { user } = useAuth();
  const notify = useToast();
  const canCreateEmployees = hasPermission(user?.permissions, 'employees.create', ['All']);
  const canUpdateEmployees = hasPermission(user?.permissions, 'employees.update', ['All']);
  const canDeactivateEmployees = hasPermission(user?.permissions, 'employees.deactivate', ['All']);
  const canManageRoles = !DEMO_MODE && hasPermission(user?.permissions, 'roles.manage', ['All']);
  const [departments, setDepartments] = useState<Department[]>([]);
  const [managerOptions, setManagerOptions] = useState<Employee[]>([]);
  const [managerSearch, setManagerSearch] = useState('');
  const [debouncedManagerSearch, setDebouncedManagerSearch] = useState('');
  const [managerLookupCount, setManagerLookupCount] = useState(0);
  const [managerLookupLoading, setManagerLookupLoading] = useState(false);
  const [managerLookupError, setManagerLookupError] = useState('');
  const [selectedManagerName, setSelectedManagerName] = useState('');
  const [summary, setSummary] = useState({ total: 0, active: 0, managers: 0 });
  const [refreshToken, setRefreshToken] = useState(0);
  const [auxiliaryLoading, setAuxiliaryLoading] = useState(true);
  const [error, setError] = useState('');
  const [search, setSearch] = useState('');
  const [role, setRole] = useState<'All' | UserRole>('All');
  const [activeFilter, setActiveFilter] = useState<'All' | 'Active' | 'Inactive'>('All');
  const [departmentFilter, setDepartmentFilter] = useState('All');
  const [sortField, setSortField] = useState<EmployeeSortField>('fullName');
  const [sortDirection, setSortDirection] = useState<SortDirection>('asc');
  const [page, setPage] = useState(1);
  const [pageSize, setPageSize] = useState(pageSizeOptions[0]);
  const [debouncedSearch, setDebouncedSearch] = useState('');
  useEffect(() => {
    const handle = window.setTimeout(() => setDebouncedSearch(search), 300);
    return () => window.clearTimeout(handle);
  }, [search]);
  useEffect(() => {
    const handle = window.setTimeout(
      () => setDebouncedManagerSearch(managerSearch),
      300,
    );
    return () => window.clearTimeout(handle);
  }, [managerSearch]);
  const [modalOpen, setModalOpen] = useState(false);
  const [editing, setEditing] = useState<Employee | null>(null);
  const [form, setForm] = useState<EmployeeInput>(blankForm());
  const [saving, setSaving] = useState(false);
  const [roleTarget, setRoleTarget] = useState<Employee | null>(null);
  const [roleAssignments, setRoleAssignments] = useState<UserRoleAssignment[]>([]);
  const [availableRoles, setAvailableRoles] = useState<RoleOption[]>([]);
  const [roleLoading, setRoleLoading] = useState(false);
  const [roleSaving, setRoleSaving] = useState(false);
  const [roleError, setRoleError] = useState('');


  const reloadAuxiliary = useCallback(async () => {
    setAuxiliaryLoading(true);
    setError('');
    try {
      setDepartments(await getDepartments());
    } catch (reason) {
      setError(getApiErrorMessage(reason));
    } finally {
      setAuxiliaryLoading(false);
    }
  }, []);
  useEffect(() => { void reloadAuxiliary(); }, [reloadAuxiliary]);

  // Load the manager dropdown only when its form is open. Search is executed
  // by the HR API so the selector is not limited to the first 100 managers.
  useEffect(() => {
    if (!modalOpen || form.role !== 'Employee') return;

    let active = true;
    setManagerLookupLoading(true);
    setManagerLookupError('');

    void getEmployeePage({
      page: 1,
      pageSize: 100,
      role: 'Manager',
      isActive: true,
      search: debouncedManagerSearch.trim() || undefined,
    })
      .then((result) => {
        if (!active) return;
        setManagerOptions(result.items);
        setManagerLookupCount(result.totalCount);
      })
      .catch((reason: unknown) => {
        if (active) setManagerLookupError(getApiErrorMessage(reason));
      })
      .finally(() => {
        if (active) setManagerLookupLoading(false);
      });

    return () => {
      active = false;
    };
  }, [modalOpen, form.role, debouncedManagerSearch, refreshToken]);

  // Page/size are owned by usePagedBlock; this object only identifies the
  // filters and sort order that define a distinct result set.
  const query = useMemo<Omit<EmployeePageQuery, 'page' | 'pageSize'>>(
    () => ({
      search: debouncedSearch || undefined,
      role: role === 'All' ? undefined : role,
      isActive: activeFilter === 'All' ? undefined : activeFilter === 'Active',
      departmentId: departmentFilter === 'All' ? undefined : Number(departmentFilter),
      sortBy: sortField,
      sortDirection,
    }),
    [debouncedSearch, role, activeFilter, departmentFilter, sortField, sortDirection],
  );
  const queryKey = JSON.stringify(query);
  const loadBlock = useCallback(
    async (requestPage: number, requestPageSize: number) => {
      const result = await getEmployeeOverviewPage({
        ...query,
        page: requestPage,
        pageSize: requestPageSize,
      });
      setSummary(result.summary);
      return { items: result.items, totalCount: result.totalCount };
    },
    [query],
  );
  const {
    items: blockEmployees,
    totalCount,
    hasTotalCount,
    loading: pageLoading,
    error: pageError,
  } = usePagedBlock<Employee>({
    page,
    pageSize,
    queryKey,
    refreshToken,
    load: loadBlock,
  });
  const pageCount = Math.max(1, Math.ceil(totalCount / pageSize));
  const currentPage = hasTotalCount ? Math.min(page, pageCount) : page;
  const pageEmployees = blockEmployees;
  const firstVisibleEmployee = totalCount === 0 ? 0 : (currentPage - 1) * pageSize + 1;
  const lastVisibleEmployee = Math.min(currentPage * pageSize, totalCount);
  useEffect(() => {
    if (hasTotalCount && page !== currentPage) setPage(currentPage);
  }, [hasTotalCount, page, currentPage]);

  function handleSort(field: EmployeeSortField) {
    setPage(1);
    if (sortField === field) {
      setSortDirection((current) => current === 'asc' ? 'desc' : 'asc');
      return;
    }
    setSortField(field);
    setSortDirection('asc');
  }

  function renderSortIcon(field: EmployeeSortField) {
    if (sortField !== field) return <ArrowDownUp size={13} aria-hidden="true" />;
    return sortDirection === 'asc'
      ? <ArrowUp size={13} aria-hidden="true" />
      : <ArrowDown size={13} aria-hidden="true" />;
  }

  function openCreate() {
    setEditing(null);
    setForm(blankForm());
    setManagerSearch('');
    setDebouncedManagerSearch('');
    setManagerOptions([]);
    setManagerLookupCount(0);
    setManagerLookupError('');
    setSelectedManagerName('');
    setModalOpen(true);
  }

  function openEdit(employee: Employee) {
    setEditing(employee);
    setForm({
      code: employee.code,
      fullName: employee.fullName,
      email: employee.email,
      role: employee.role,
      hireDate: employee.hireDate.slice(0, 10),
      departmentId: employee.departmentId,
      managerId: employee.role === 'Employee' ? employee.managerId : null,
    });
    setManagerSearch('');
    setDebouncedManagerSearch('');
    setManagerOptions([]);
    setManagerLookupCount(0);
    setManagerLookupError('');
    setSelectedManagerName(employee.managerName ?? '');
    setModalOpen(true);
  }
  function update<K extends keyof EmployeeInput>(key: K, value: EmployeeInput[K]) { setForm((current) => ({ ...current, [key]: value })); }

  async function onSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault(); setSaving(true);
    try {
      await saveEmployee({ ...form, departmentId: Number(form.departmentId), managerId: form.managerId || null }, editing?.id);
      notify(editing ? 'Đã cập nhật nhân viên.' : 'Đã tạo nhân viên.');
      setModalOpen(false);
      setPage(1);
      setRefreshToken((value) => value + 1);
      await reloadAuxiliary();
    } catch (reason) { notify(getApiErrorMessage(reason), 'error'); }
    finally { setSaving(false); }
  }

  async function onDeactivate(employee: Employee) {
    if (!window.confirm(`Vô hiệu hóa tài khoản ${employee.fullName}? Nhân viên sẽ không thể đăng nhập nữa.`)) return;
    try {
      await deactivateEmployee(employee.id);
      notify('Đã vô hiệu hóa nhân viên.');
      setRefreshToken((value) => value + 1);
      await reloadAuxiliary();
    } catch (reason) { notify(getApiErrorMessage(reason), 'error'); }
  }

  async function loadRoleDetails(employeeId: string) {
    setRoleLoading(true);
    setRoleError('');
    try {
      const [assignments, roles] = await Promise.all([
        getEmployeeRoles(employeeId),
        getAvailableRoles(),
      ]);
      setRoleAssignments(assignments);
      setAvailableRoles(roles);
    } catch (reason) {
      setRoleError(getApiErrorMessage(reason));
    } finally {
      setRoleLoading(false);
    }
  }

  function openRoleManager(employee: Employee) {
    setRoleTarget(employee);
    setRoleAssignments([]);
    setAvailableRoles([]);
    setRoleError('');
    void loadRoleDetails(employee.id);
  }

  async function onGrantManagerRole() {
    if (!roleTarget || roleTarget.role !== 'Manager' || !roleTarget.isActive) return;
    if (!availableRoles.some((item) => item.code === 'Manager')) return;
    if (roleAssignments.some((item) => item.roleCode === 'Manager')) return;
    if (!window.confirm(
      `Cấp quyền Quản lý trực tiếp cho ${roleTarget.fullName}? Quyền chỉ gồm đọc hồ sơ/đơn của Team và quyết định đơn trong Team; không có quyền HR hoặc xem toàn công ty. Quyền mới có hiệu lực sau khi nhân viên đăng nhập hoặc refresh token.`,
    )) return;

    setRoleSaving(true);
    setRoleError('');
    try {
      await grantEmployeeRole(roleTarget.id, 'Manager');
      notify('Đã cấp quyền Quản lý trực tiếp.');
      await loadRoleDetails(roleTarget.id);
      setRefreshToken((value) => value + 1);
    } catch (reason) {
      const message = getApiErrorMessage(reason);
      setRoleError(message);
      notify(message, 'error');
    } finally {
      setRoleSaving(false);
    }
  }

  async function onRevokeManagerRole() {
    if (!roleTarget) return;
    if (!window.confirm(
      `Thu hồi quyền Quản lý của ${roleTarget.fullName}? Chỉ tiếp tục sau khi đã bàn giao toàn bộ nhân viên báo cáo trực tiếp. Access token đang phát hành có thể còn hiệu lực đến khi hết hạn.`,
    )) return;

    setRoleSaving(true);
    setRoleError('');
    try {
      await revokeEmployeeRole(roleTarget.id, 'Manager');
      notify('Đã thu hồi quyền Quản lý. Hồ sơ được chuyển về vai trò Nhân viên.');
      setRoleTarget(null);
      setRefreshToken((value) => value + 1);
    } catch (reason) {
      const message = getApiErrorMessage(reason);
      setRoleError(message);
      notify(message, 'error');
    } finally {
      setRoleSaving(false);
    }
  }

  const managerRoleActive = roleAssignments.some(
    (assignment) => assignment.roleCode.toLowerCase() === 'manager',
  );
  const safeManagerRoleAvailable = availableRoles.some(
    (option) => option.code.toLowerCase() === 'manager',
  );

  const managers = managerOptions.filter((employee) => employee.id !== editing?.id);
  return <div className="page-stack">
    <PageHeader eyebrow="QUẢN TRỊ" title="Nhân viên" description="Quản lý hồ sơ nhân viên, phân công đội nhóm và quyền truy cập." actions={<><button className="button button-secondary" disabled title="Chưa khả dụng: API xuất danh sách chưa được triển khai"><Download size={16} /> Xuất danh sách (chưa khả dụng)</button>{canCreateEmployees && <button className="button button-primary" onClick={openCreate}><Plus size={17} /> Thêm nhân viên</button>}</>} />
    <div className="page-summary-row"><div className="summary-metric"><span>Tổng số nhân viên</span><strong>{summary.total}</strong></div><div className="summary-metric"><span>Đang hoạt động</span><strong>{summary.active}</strong></div><div className="summary-metric"><span>Quản lý</span><strong>{summary.managers}</strong></div><div className="summary-metric"><span>Phòng ban</span><strong>{departments.length}</strong></div></div>
    {error && <div className="inline-alert alert-warning">{error}</div>}
    <section className="panel page-table-panel">
      <div className="table-toolbar">
        <div className="search-field">
          <Search size={17} />
          <input
            placeholder="Tìm tên, email, mã nhân viên…"
            aria-label="Tìm nhân viên"
            value={search}
            onChange={(event) => { setSearch(event.target.value); setPage(1); }}
          />
        </div>
        <div className="toolbar-filters">
          <label className="select-wrap">
            <Users size={15} />
            <select aria-label="Lọc theo vai trò" value={role} onChange={(event) => { setRole(event.target.value as 'All' | UserRole); setPage(1); }}>
              <option value="All">Tất cả vai trò</option>
              <option value="HR">Nhân sự</option>
              <option value="Manager">Quản lý</option>
              <option value="Employee">Nhân viên</option>
            </select>
            <ChevronDown size={14} />
          </label>
          <label className="select-wrap">
            <Building2 size={15} />
            <select aria-label="Lọc theo phòng ban" value={departmentFilter} onChange={(event) => { setDepartmentFilter(event.target.value); setPage(1); }}>
              <option value="All">Tất cả phòng ban</option>
              {departments.map((department) => (
                <option value={department.id} key={department.id}>{department.name}</option>
              ))}
            </select>
            <ChevronDown size={14} />
          </label>
          <label className="select-wrap">
            <select aria-label="Lọc theo trạng thái" value={activeFilter} onChange={(event) => { setActiveFilter(event.target.value as 'All' | 'Active' | 'Inactive'); setPage(1); }}>
              <option value="All">Tất cả trạng thái</option>
              <option value="Active">Đang hoạt động</option>
              <option value="Inactive">Đã vô hiệu hóa</option>
            </select>
            <ChevronDown size={14} />
          </label>
        </div>
      </div>
      {(pageLoading || auxiliaryLoading) ? <div className="table-loading"><span /> Đang tải nhân viên…</div> : pageError || error ? <div className="inline-alert alert-warning">{pageError || error}</div> : totalCount === 0 ? <EmptyState title="Không tìm thấy nhân viên" description="Thử từ khóa khác hoặc thêm nhân viên mới." /> : <div className="table-scroll"><table className="data-table"><thead>
            <tr>
              <th aria-sort={sortField === 'fullName' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo họ tên" onClick={() => handleSort('fullName')}>Nhân viên {renderSortIcon('fullName')}</button>
              </th>
              <th aria-sort={sortField === 'code' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo mã nhân viên" onClick={() => handleSort('code')}>Mã nhân viên {renderSortIcon('code')}</button>
              </th>
              <th aria-sort={sortField === 'departmentName' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo phòng ban" onClick={() => handleSort('departmentName')}>Phòng ban {renderSortIcon('departmentName')}</button>
              </th>
              <th aria-sort={sortField === 'role' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo vai trò" onClick={() => handleSort('role')}>Vai trò {renderSortIcon('role')}</button>
              </th>
              <th aria-sort={sortField === 'managerName' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo quản lý" onClick={() => handleSort('managerName')}>Quản lý {renderSortIcon('managerName')}</button>
              </th>
              <th aria-sort={sortField === 'hireDate' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo ngày vào làm" onClick={() => handleSort('hireDate')}>Ngày vào làm {renderSortIcon('hireDate')}</button>
              </th>
              <th aria-sort={sortField === 'isActive' ? (sortDirection === 'asc' ? 'ascending' : 'descending') : 'none'}>
                <button type="button" className="table-sort-button" aria-label="Sắp xếp theo trạng thái" onClick={() => handleSort('isActive')}>Trạng thái {renderSortIcon('isActive')}</button>
              </th>
              {(canUpdateEmployees || canDeactivateEmployees || canManageRoles) && <th />}
            </tr>
          </thead><tbody>{pageEmployees.map((employee) => <tr key={employee.id}><td><div className="person-cell"><Avatar name={employee.fullName} size="sm" /><div><strong>{employee.fullName}</strong><small>{employee.email}</small></div></div></td><td><span className="code-pill">{employee.code}</span></td><td>{employee.departmentName || '—'}</td><td><span className={`role-pill role-${employee.role.toLowerCase()}`}>{employee.role === 'HR' ? 'Nhân sự' : employee.role === 'Manager' ? 'Quản lý' : 'Nhân viên'}</span></td><td>{employee.managerName || <span className="muted-copy">Chưa phân công</span>}</td><td>{formatDate(employee.hireDate)}</td><td><span className={`employee-status ${employee.isActive ? 'employee-active' : 'employee-inactive'}`}><i />{employee.isActive ? 'Đang hoạt động' : 'Đã vô hiệu hóa'}</span></td>{(canUpdateEmployees || canDeactivateEmployees || canManageRoles) && <td><div className="row-actions">{canUpdateEmployees && <button className="icon-button" title="Sửa nhân viên" aria-label={`Sửa ${employee.fullName}`} onClick={() => openEdit(employee)}><Edit3 size={16} /></button>}{canManageRoles && employee.isActive && employee.role === 'Manager' && <button className="icon-button" title="Quản lý vai trò" aria-label={`Quản lý vai trò của ${employee.fullName}`} onClick={() => openRoleManager(employee)}><ShieldCheck size={16} /></button>}{canDeactivateEmployees && employee.isActive && <button className="icon-button danger-icon" title="Vô hiệu hóa nhân viên" aria-label={`Vô hiệu hóa ${employee.fullName}`} onClick={() => void onDeactivate(employee)}><UserMinus size={16} /></button>}</div></td>}</tr>)}</tbody></table></div>}
      <div className="table-footer">
        <span aria-live="polite">Đang hiển thị <strong>{firstVisibleEmployee}–{lastVisibleEmployee}</strong> / <strong>{totalCount}</strong> nhân viên</span>
        <div className="employee-pagination">
          <label htmlFor="employee-page-size">Số dòng</label>
          <select id="employee-page-size" aria-label="Số nhân viên mỗi trang" value={pageSize} onChange={(event) => { setPageSize(Number(event.target.value)); setPage(1); }}>
            {pageSizeOptions.map((size) => <option value={size} key={size}>{size}</option>)}
          </select>
          <Pagination page={currentPage} pageCount={pageCount} onPageChange={setPage} />
        </div>
        <span className="table-footer-note"><UserCheck size={14} /> Hồ sơ nhân viên</span>
      </div>
    </section>

    {modalOpen && <Modal title={editing ? 'Sửa thông tin nhân viên' : 'Thêm nhân viên'} description={editing ? 'Cập nhật hồ sơ và tuyến báo cáo của nhân viên.' : 'Tạo tài khoản nhân viên mới trong tổ chức.'} onClose={() => setModalOpen(false)} size="lg"><form onSubmit={onSubmit} className="modal-form">
      <div className="form-grid-two"><div className="field-group form-grid-full"><label htmlFor="emp-code">Mã nhân viên</label><input id="emp-code" readOnly value={editing?.code ?? 'Tự động sinh sau khi tạo'} /><small className="field-help">Mã được hệ thống tạo tự động và không thể thay đổi.</small></div><div className="field-group"><label htmlFor="emp-name">Họ và tên *</label><input id="emp-name" required maxLength={150} value={form.fullName} onChange={(event) => update('fullName', event.target.value)} placeholder="Họ và tên" /></div><div className="field-group"><label htmlFor="emp-email">Email công việc *</label><input id="emp-email" type="email" required maxLength={200} value={form.email} onChange={(event) => update('email', event.target.value)} placeholder="ten@congty.com" /></div><div className="field-group"><label htmlFor="emp-role">Phân loại hồ sơ *</label>{editing?.role === 'HR' ? <><input id="emp-role" readOnly value="Nhân sự (được bảo vệ)" /><small className="field-help">Vai trò HR không thể cấp hoặc thay đổi qua thao tác hồ sơ thông thường.</small></> : <><label className="select-wrap select-wrap-full"><select id="emp-role" required value={form.role} onChange={(event) => { const nextRole = event.target.value as UserRole; update('role', nextRole); if (nextRole !== 'Employee') { update('managerId', null); setManagerSearch(''); setDebouncedManagerSearch(''); setSelectedManagerName(''); } }}><option value="Employee">Nhân viên</option><option value="Manager">Quản lý</option></select><ChevronDown size={14} /></label><small className="field-help">Đây là phân loại hồ sơ. Quyền duyệt Team chỉ được cấp riêng trong mục Quản lý vai trò sau khi lưu.</small></>}</div><div className="field-group"><label htmlFor="emp-department">Phòng ban *</label><label className="select-wrap select-wrap-full"><select id="emp-department" required value={form.departmentId || ''} onChange={(event) => update('departmentId', Number(event.target.value))}><option value="" disabled>Chọn phòng ban</option>{departments.map((department) => <option value={department.id} key={department.id}>{department.name}</option>)}</select><ChevronDown size={14} /></label></div><div className="field-group"><label htmlFor="emp-hire-date">Ngày vào làm *</label><input id="emp-hire-date" type="date" required value={form.hireDate} onChange={(event) => update('hireDate', event.target.value)} /></div>{form.role === 'Employee' ? <div className="field-group form-grid-full"><label htmlFor="emp-manager-search">Tìm quản lý trực tiếp</label><input id="emp-manager-search" type="search" value={managerSearch} onChange={(event) => setManagerSearch(event.target.value)} placeholder="Nhập tên, email hoặc mã quản lý…" /><label htmlFor="emp-manager">Quản lý trực tiếp</label><label className="select-wrap select-wrap-full"><select id="emp-manager" value={form.managerId ?? ''} onChange={(event) => { const selectedId = event.target.value; const selected = managers.find((manager) => manager.id === selectedId); setSelectedManagerName(selected?.fullName ?? ''); update('managerId', selectedId || null); }}><option value="">Không có quản lý trực tiếp</option>{form.managerId && !managers.some((manager) => manager.id === form.managerId) && <option value={form.managerId}>{selectedManagerName || 'Quản lý hiện tại'}</option>}{managers.map((manager) => <option key={manager.id} value={manager.id}>{manager.fullName} · {manager.departmentName}</option>)}</select><ChevronDown size={14} /></label><small className="field-help">{managerLookupLoading ? 'Đang tìm quản lý…' : managerLookupError || `Tìm thấy ${managerLookupCount} quản lý đang hoạt động; hiển thị tối đa 100. Nhập từ khóa để thu hẹp kết quả.`}</small></div> : <div className="field-group form-grid-full"><p className="field-help">Chỉ hồ sơ Nhân viên mới được phân công quản lý trực tiếp.{editing?.managerName ? ` Quan hệ hiện tại với ${editing.managerName} sẽ được gỡ khi lưu.` : ''}</p></div>}{!editing && <div className="field-group form-grid-full"><label htmlFor="emp-password">Mật khẩu tạm thời *</label><input id="emp-password" type="password" minLength={12} maxLength={30} required value={form.password ?? ''} onChange={(event) => update('password', event.target.value)} placeholder="Tối thiểu 12 ký tự" /><small className="field-help">Mật khẩu phải có từ 12 đến 30 ký tự.</small></div>}</div>
      <div className="modal-actions"><button type="button" className="button button-secondary" onClick={() => setModalOpen(false)}>Hủy</button><button type="submit" disabled={saving} className="button button-primary">{saving ? 'Đang lưu…' : editing ? 'Lưu thay đổi' : 'Tạo nhân viên'}</button></div>
    </form></Modal>}

    {roleTarget && <Modal
      title={`Quản lý vai trò · ${roleTarget.fullName}`}
      description="Cấp quyền theo nhiệm vụ thực tế; không cấp quyền HR hoặc quyền truy cập toàn công ty từ màn hình này."
      onClose={() => { if (!roleSaving) setRoleTarget(null); }}
      size="lg"
    >
      <div className="role-management-content">
        <div className="inline-alert alert-warning">
          Vai trò có thể cấp ở đây chỉ là <strong>Quản lý trực tiếp</strong>: xem nhân viên và đơn nghỉ trong Team, tạo đơn cho bản thân và duyệt/từ chối đơn của Team. Không có quyền HR, Auditor hoặc scope All.
          Thay đổi quyền được tính lại khi nhân viên đăng nhập hoặc refresh token; access token đã phát hành có thể còn hiệu lực đến khi hết hạn.
        </div>
        {roleError && <div className="inline-alert alert-warning" role="alert">{roleError}</div>}

        <section className="role-management-section">
          <h3>Vai trò đang hiệu lực</h3>
          {roleLoading ? <div className="table-loading"><span /> Đang tải quyền…</div> :
            roleAssignments.length === 0 ? <p className="field-help">Chưa có assignment RBAC đang hiệu lực.</p> :
              <div className="role-assignment-list">
                {roleAssignments.map((assignment) => <article className="role-assignment-item" key={assignment.roleCode}>
                  <div className="role-assignment-main">
                    <span className={`role-pill role-${assignment.roleCode.toLowerCase()}`}>{assignment.roleName}</span>
                    <small>Cấp lúc {new Date(assignment.grantedAtUtc).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' })}</small>
                    <small>{assignment.expiresAtUtc ? `Hết hạn ${new Date(assignment.expiresAtUtc).toLocaleString('vi-VN', { timeZone: 'Asia/Ho_Chi_Minh' })}` : 'Không thời hạn'}</small>
                  </div>
                  {assignment.roleCode.toLowerCase() === 'manager' && <button
                    type="button"
                    className="button button-secondary"
                    disabled={roleSaving}
                    onClick={() => void onRevokeManagerRole()}
                  >Thu hồi Manager</button>}
                </article>)}
              </div>}
        </section>

        <section className="role-management-section">
          <h3>Vai trò có thể cấp</h3>
          {roleTarget.role !== 'Manager' ? <p className="field-help">Chỉ hồ sơ đã được phân loại Quản lý mới đủ điều kiện nhận quyền Manager.</p> :
            managerRoleActive ? <p className="field-help">Nhân viên đã có quyền Quản lý trực tiếp.</p> :
              safeManagerRoleAvailable ? <div className="role-grant-item">
                <div>
                  <strong>Quản lý trực tiếp</strong>
                  <small>Chỉ đọc dữ liệu Self/Team và quyết định đơn nghỉ trong Team.</small>
                </div>
                <button
                  type="button"
                  className="button button-primary"
                  disabled={roleLoading || roleSaving}
                  onClick={() => void onGrantManagerRole()}
                >{roleSaving ? 'Đang xử lý…' : 'Cấp vai trò Manager'}</button>
              </div> : <p className="field-help">Không có vai trò nào đủ điều kiện cấp. Kiểm tra cấu hình catalog Manager trước khi tiếp tục.</p>}
        </section>
        <div className="modal-actions">
          <button type="button" className="button button-secondary" disabled={roleSaving} onClick={() => setRoleTarget(null)}>Đóng</button>
        </div>
      </div>
    </Modal>}
  </div>;
}
