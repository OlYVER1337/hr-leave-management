import type { AuthUser, Holiday, LeaveBalance, LeavePolicy, LeaveRequest, LeaveRequestHistory, UserRole } from '../types';
import { DEMO_MODE } from './config';
import { getApiErrorMessage, hrApi, leaveApi } from './apiClient';
import { loadDemoState, updateDemoState } from './mockStore';
import { formatDateOnlyUtc, getBusinessDate, getBusinessYear, parseDateOnlyUtc } from '../utils/businessTime';
import { hasPermission } from '../utils/authorization';

export interface CreateLeaveInput {
  typeCode: LeaveRequest['typeCode'];
  startDate: string;
  endDate: string;
  reason: string;
}

export interface RequestLeaveType {
  code: string;
  name: string;
  description: string;
  deductsBalance: boolean;
}

interface LeaveTypeRecord {
  id: number;
  code: string;
  name: string;
  isPaid: boolean;
  deductsBalance: boolean;
  isActive?: boolean;
}
interface LeavePolicyRecord {
  id: number;
  leaveTypeId: number;
  year: number;
  daysPerYear: number;
  effectiveFrom?: string;
  createdAtUtc?: string;
  reason?: string;
}
interface LeaveCatalogRecord {
  leaveTypes: LeaveTypeRecord[];
  leavePolicies: LeavePolicyRecord[];
}
interface LeaveRequestSummaryRecord {
  pending: number;
  approved: number | null;
  total: number | null;
}
interface LeaveBalanceRecord {
  leaveTypeId: number;
  year: number;
  entitled: number;
  policyDays: number;
  used: number;
  pending: number;
  available: number;
}
interface HolidayRecord { id: number; name: string; holidayDate: string; }
interface EmployeeRecord {
  id: string;
  code: string;
  fullName: string;
  role: string;
  isActive: boolean;
  departmentId: number;
  departmentName: string;
  managerId: string | null;
  managerName: string | null;
}

// Display metadata is not authorization data. Cache it briefly per signed-in user to
// avoid repeating HR lookups while navigating adjacent pages.
const DISPLAY_LOOKUP_CACHE_TTL_MS = 15_000;
const MAX_EMPLOYEE_DISPLAY_CACHE_ENTRIES = 500;
const employeeDisplayCache = new Map<string, { value: EmployeeRecord; expiresAt: number }>();
const employeeDisplayInFlight = new Map<string, Promise<void>>();
const leaveTypeCache = new Map<boolean, { value: LeaveTypeRecord[]; expiresAt: number }>();
const leaveTypeInFlight = new Map<boolean, Promise<LeaveTypeRecord[]>>();

function employeeDisplayCacheKey(userId: string, employeeId: string): string {
  return `${userId}:${employeeId}`;
}

function cacheEmployeeDisplay(userId: string, employee: EmployeeRecord): void {
  const key = employeeDisplayCacheKey(userId, employee.id);
  if (!employeeDisplayCache.has(key) && employeeDisplayCache.size >= MAX_EMPLOYEE_DISPLAY_CACHE_ENTRIES) {
    const oldestKey = employeeDisplayCache.keys().next().value;
    if (oldestKey) employeeDisplayCache.delete(oldestKey);
  }

  employeeDisplayCache.set(key, {
    value: employee,
    expiresAt: Date.now() + DISPLAY_LOOKUP_CACHE_TTL_MS,
  });
}

async function getCachedLeaveTypes(user: AuthUser): Promise<LeaveTypeRecord[]> {
  const includeInactive = hasPermission(user.permissions, 'leave-types.update', ['All']);
  const cached = leaveTypeCache.get(includeInactive);
  if (cached && cached.expiresAt > Date.now()) return cached.value;

  const existingRequest = leaveTypeInFlight.get(includeInactive);
  if (existingRequest) return existingRequest;

  const request = hrApi
    .get<LeaveTypeRecord[]>('/api/v1/leave-types', {
      params: { includeInactive },
    })
    .then(({ data }) => {
      leaveTypeCache.set(includeInactive, {
        value: data,
        expiresAt: Date.now() + DISPLAY_LOOKUP_CACHE_TTL_MS,
      });
      return data;
    })
    .finally(() => {
      leaveTypeInFlight.delete(includeInactive);
    });

  leaveTypeInFlight.set(includeInactive, request);
  return request;
}
export interface LeavePageQuery {
  page: number;
  pageSize: number;
  search?: string;
  status?: LeaveRequest['status'];
  typeCode?: string;
  mineOnly?: boolean;
  employeeIds?: string[];
}

interface LeaveRequestRecord {
  id: string;
  employeeId: string;
  approverId: string | null;
  departmentId: number;
  leaveTypeId: number;
  startDate: string;
  endDate: string;
  totalDays: number;
  reason: string;
  status: LeaveRequest['status'] | number;
  createdAtUtc: string;
}

interface LeaveRequestDetailRecord extends LeaveRequestRecord {
  history: LeaveRequestHistory[];
}

function mapLeaveStatus(status: LeaveRequestRecord['status']): LeaveRequest['status'] {
  if (typeof status === 'string') {
    switch (status) {
      case 'Pending':
      case 'Approved':
      case 'Rejected':
      case 'Cancelled':
        return status;
      default:
        throw new Error(`Unknown leave request status: ${status}`);
    }
  }
  switch (status) {
    case 0: return 'Pending';
    case 1: return 'Approved';
    case 2: return 'Rejected';
    case 3: return 'Cancelled';
    default: throw new Error(`Unknown leave request status: ${status}`);
  }
}

const leaveColor = (code: string): string => code.toUpperCase() === 'ANNUAL' ? 'blue' : code.toUpperCase() === 'SICK' ? 'violet' : 'amber';
const leaveDescription = (code: string): string => {
  if (code.toUpperCase() === 'ANNUAL') return 'Nghỉ hưởng lương để nghỉ ngơi hoặc giải quyết việc cá nhân.';
  if (code.toUpperCase() === 'SICK') return 'Nghỉ để điều trị bệnh hoặc khám sức khỏe.';
  if (code.toUpperCase() === 'UNPAID') return 'Nghỉ không lương, không trừ vào số dư phép có lương.';
  return 'Nghỉ phép theo chính sách của tổ chức.';
};

const builtInLeaveTypes = [
  { code: 'ANNUAL', name: 'Nghỉ phép năm', isPaid: true, deductsBalance: true, defaultDays: 12 },
  { code: 'SICK', name: 'Nghỉ ốm', isPaid: true, deductsBalance: true, defaultDays: 10 },
  { code: 'UNPAID', name: 'Nghỉ không lương', isPaid: false, deductsBalance: false, defaultDays: null },
] as const;
type BuiltInLeaveTypeCode = typeof builtInLeaveTypes[number]['code'];

function getLocalizedLeaveTypeName(code: string, fallback: string): string {
  switch (code.toUpperCase()) {
    case 'ANNUAL': return 'Nghỉ phép năm';
    case 'SICK': return 'Nghỉ ốm';
    case 'UNPAID': return 'Nghỉ không lương';
    default: return fallback;
  }
}

function localizeLeaveRequest(request: LeaveRequest): LeaveRequest {
  return { ...request, typeName: getLocalizedLeaveTypeName(request.typeCode, request.typeName) };
}

export async function getRequestLeaveTypes(): Promise<RequestLeaveType[]> {
  if (DEMO_MODE) {
    return loadDemoState().policies
      .filter((policy) => policy.isActive && builtInLeaveTypes.some((type) => type.code === policy.typeCode.toUpperCase()))
      .map((policy) => ({
        code: policy.typeCode,
        name: getLocalizedLeaveTypeName(policy.typeCode, policy.typeName),
        description: policy.description,
        deductsBalance: policy.deductsBalance,
      }));
  }
  try {
    const { data } = await hrApi.get<LeaveTypeRecord[]>('/api/v1/leave-types');
    return data.map((type) => ({
      code: type.code.toUpperCase(),
      name: getLocalizedLeaveTypeName(type.code, type.name),
      description: leaveDescription(type.code),
      deductsBalance: type.deductsBalance,
    }));
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

function countWeekdays(startDate: string, endDate: string, holidays: Holiday[]): number {
  const start = parseDateOnlyUtc(startDate);
  const end = parseDateOnlyUtc(endDate);
  if (Number.isNaN(start.getTime()) || Number.isNaN(end.getTime()) || end < start) return 0;

  const skip = new Set(holidays.map((holiday) => holiday.date));
  let count = 0;
  for (const day = new Date(start); day <= end; day.setUTCDate(day.getUTCDate() + 1)) {
    const weekday = day.getUTCDay();
    const iso = formatDateOnlyUtc(day);
    if (weekday !== 0 && weekday !== 6 && !skip.has(iso)) count++;
  }
  return count;
}

async function getEmployeeDirectory(
  user: AuthUser,
  records: LeaveRequestRecord[],
): Promise<Map<string, EmployeeRecord>> {
  const directory = new Map<string, EmployeeRecord>();

  const canReadOtherEmployees = hasPermission(user.permissions, 'employees.read', ['Team', 'All']);
  if (!canReadOtherEmployees) {
    const key = employeeDisplayCacheKey(user.id, user.id);
    const cached = employeeDisplayCache.get(key);
    let currentEmployee = cached && cached.expiresAt > Date.now() ? cached.value : undefined;

    if (!currentEmployee) {
      const { data } = await hrApi.get<EmployeeRecord>('/api/v1/me');
      currentEmployee = data;
      cacheEmployeeDisplay(user.id, currentEmployee);
    }

    directory.set(currentEmployee.id, currentEmployee);
    if (currentEmployee.managerId && currentEmployee.managerName) {
      directory.set(currentEmployee.managerId, {
        ...currentEmployee,
        id: currentEmployee.managerId,
        fullName: currentEmployee.managerName,
      });
    }
    return directory;
  }

  const ids = [...new Set(records.flatMap((record) =>
    [record.employeeId, record.approverId]
      .filter((id): id is string => Boolean(id) && id !== user.id),
  ))];
  const missingIds: string[] = [];
  const pendingRequests = new Set<Promise<void>>();
  const now = Date.now();

  for (const id of ids) {
    const key = employeeDisplayCacheKey(user.id, id);
    const cached = employeeDisplayCache.get(key);
    if (cached && cached.expiresAt > now) {
      directory.set(id, cached.value);
      continue;
    }

    const inFlight = employeeDisplayInFlight.get(key);
    if (inFlight) pendingRequests.add(inFlight);
    else missingIds.push(id);
  }

  const batches: string[][] = [];
  for (let index = 0; index < missingIds.length; index += 100) {
    batches.push(missingIds.slice(index, index + 100));
  }

  for (const batch of batches) {
    const request = hrApi
      .post<EmployeeRecord[]>('/api/v1/lookup/employees/batch', batch)
      .then(({ data }) => {
        for (const employee of data) {
          cacheEmployeeDisplay(user.id, employee);
        }
      });

    const keys = batch.map((id) => employeeDisplayCacheKey(user.id, id));
    for (const key of keys) employeeDisplayInFlight.set(key, request);
    pendingRequests.add(request);

    void request.finally(() => {
      for (const key of keys) {
        if (employeeDisplayInFlight.get(key) === request) {
          employeeDisplayInFlight.delete(key);
        }
      }
    }).catch(() => {
      // The original request is awaited below and owns error propagation.
    });
  }

  await Promise.all(pendingRequests);

  // Read from the cache after any in-flight batch has completed.
  for (const id of ids) {
    const cached = employeeDisplayCache.get(employeeDisplayCacheKey(user.id, id));
    if (cached && cached.expiresAt > Date.now()) directory.set(id, cached.value);
  }

  // The caller may identify itself even when employees.read has Team but not Self.
  directory.set(user.id, {
    id: user.id,
    code: '',
    fullName: user.fullName,
    // Employee.Role vẫn là enum legacy; permission roles có thể mở rộng độc lập.
    role: (['HR', 'Manager', 'Employee'] as const).includes(user.role as UserRole) ? user.role as UserRole : 'Employee',
    isActive: true,
    departmentId: 0,
    departmentName: '',
    managerId: null,
    managerName: null,
  });

  return directory;
}

async function mapApiRequests(records: LeaveRequestRecord[], user: AuthUser): Promise<LeaveRequest[]> {
  const [leaveTypes, employees] = await Promise.all([
    getCachedLeaveTypes(user),
    getEmployeeDirectory(user, records),
  ]);

  return records.map((record) => {
    const employee = employees.get(record.employeeId);
    const approver = record.approverId ? employees.get(record.approverId) : undefined;
    const leaveType = leaveTypes.find((item) => item.id === record.leaveTypeId);
    const typeCode = leaveType?.code ?? `TYPE-${record.leaveTypeId}`;
    return {
      id: record.id,
      employeeId: record.employeeId,
      employeeName: employee?.fullName ?? record.employeeId,
      employeeCode: employee?.code || record.employeeId,
      departmentName: employee?.departmentName || String(record.departmentId),
      typeCode,
      typeName: getLocalizedLeaveTypeName(typeCode, leaveType?.name ?? typeCode),
      startDate: record.startDate,
      endDate: record.endDate,
      days: record.totalDays,
      reason: record.reason,
      status: mapLeaveStatus(record.status),
      approverName: approver?.fullName ?? (record.approverId ? 'Người duyệt không xác định' : '—'),
      approverId: record.approverId,
      createdAt: record.createdAtUtc,
    };
  });
}

function filterDemoRequests(user: AuthUser, query: LeavePageQuery, pendingOnly = false, permissionOverride?: 'leaves.read' | 'leaves.decide'): LeaveRequest[] {
  const state = loadDemoState();
  // Demo mode mô phỏng đúng phạm vi của permission; không suy luận quyền từ role cũ.
  const permission = permissionOverride ?? (pendingOnly ? 'leaves.decide' : 'leaves.read');
  const canReadAll = hasPermission(user.permissions, permission, ['All']);
  const canReadTeam = hasPermission(user.permissions, permission, ['Team']);
  const canReadSelf = hasPermission(user.permissions, permission, ['Self']);
  const allowedEmployeeIds = new Set(
    canReadAll
      ? state.employees.map((employee) => employee.id)
      : canReadTeam
        ? [user.id, ...state.employees.filter((employee) => employee.managerId === user.id).map((employee) => employee.id)]
        : canReadSelf ? [user.id] : [],
  );
  const search = query.search?.trim().toLocaleLowerCase('vi-VN') ?? '';
  return state.requests
    .filter((item) => query.mineOnly ? item.employeeId === user.id : allowedEmployeeIds.has(item.employeeId))
    .filter((item) => !pendingOnly || item.status === 'Pending')
    .filter((item) => !query.status || item.status === query.status)
    .filter((item) => !query.typeCode || item.typeCode === query.typeCode)
    .filter((item) => !query.employeeIds || query.employeeIds.includes(item.employeeId))
    .filter((item) => !search || [item.id, item.reason, item.employeeName, item.employeeCode, item.typeName]
      .some((value) => value.toLocaleLowerCase('vi-VN').includes(search)))
    .map(localizeLeaveRequest);
}

async function resolveLeaveTypeId(typeCode: string | undefined, user: AuthUser): Promise<number | undefined> {
  if (!typeCode) return undefined;
  const types = await getCachedLeaveTypes(user);
  return types.find((item) => item.code.toUpperCase() === typeCode.toUpperCase())?.id ?? -1;
}

export async function getLeaveRequestsPage(
  user: AuthUser,
  query: LeavePageQuery,
): Promise<{ items: LeaveRequest[]; totalCount: number }> {
  const page = Math.max(1, query.page);
  const pageSize = Math.min(100, Math.max(1, query.pageSize));
  if (DEMO_MODE) {
    const filtered = filterDemoRequests(user, query);
    const offset = (page - 1) * pageSize;
    return { items: filtered.slice(offset, offset + pageSize), totalCount: filtered.length };
  }
  try {
    const leaveTypeId = await resolveLeaveTypeId(query.typeCode, user);
    if (leaveTypeId === -1) return { items: [], totalCount: 0 };
    const endpoint = query.mineOnly ? '/api/v1/leave-requests/mine' : '/api/v1/leave-requests';
    const { data, headers } = await leaveApi.get<LeaveRequestRecord[]>(endpoint, {
      params: {
        page,
        pageSize,
        search: query.search || undefined,
        status: query.status,
        leaveTypeId,
        employeeIds: query.employeeIds?.join(',') || undefined,
      },
    });
    return {
      items: await mapApiRequests(data, user),
      totalCount: Number(headers?.['x-total-count'] ?? data.length),
    };
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function getApprovalsInboxPage(
  user: AuthUser,
  query: Pick<LeavePageQuery, 'page' | 'pageSize' | 'search' | 'employeeIds'>,
): Promise<{ items: LeaveRequest[]; totalCount: number }> {
  if (!hasPermission(user.permissions, 'leaves.decide', ['Team', 'All'])) return { items: [], totalCount: 0 };
  const page = Math.max(1, query.page);
  const pageSize = Math.min(100, Math.max(1, query.pageSize));
  if (DEMO_MODE) {
    const filtered = filterDemoRequests(user, query, true);
    const offset = (page - 1) * pageSize;
    return { items: filtered.slice(offset, offset + pageSize), totalCount: filtered.length };
  }
  try {
    const { data, headers } = await leaveApi.get<LeaveRequestRecord[]>('/api/v1/leave-requests/pending-approval', {
      params: { page, pageSize, search: query.search || undefined, employeeIds: query.employeeIds?.join(',') || undefined },
    });
    return {
      items: await mapApiRequests(data, user),
      totalCount: Number(headers['x-total-count'] ?? data.length),
    };
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

// Bounded compatibility reads for small summary widgets; table screens use the paged functions above.
export async function getLeaveRequests(user: AuthUser): Promise<LeaveRequest[]> {
  return (await getLeaveRequestsPage(user, { page: 1, pageSize: 100 })).items;
}

export async function getApprovalsInbox(user: AuthUser): Promise<LeaveRequest[]> {
  return (await getApprovalsInboxPage(user, { page: 1, pageSize: 100 })).items;
}

export async function getLeaveRequestDetails(
  requestId: string,
  user: AuthUser,
): Promise<{ request: LeaveRequest; history: LeaveRequestHistory[] }> {
  if (DEMO_MODE) {
    // Demo mode chỉ trả request có trong dữ liệu được phép xem, không tự tạo lịch sử giả.
    const request = filterDemoRequests(user, { page: 1, pageSize: 100 })
      .find((item) => item.id === requestId);
    if (!request) throw new Error('Không tìm thấy đơn nghỉ phép.');
    return { request, history: [] };
  }

  try {
    const { data } = await leaveApi.get<LeaveRequestDetailRecord>(
      `/api/v1/leave-requests/${encodeURIComponent(requestId)}`,
    );
    const [request] = await mapApiRequests([data], user);
    return { request, history: data.history ?? [] };
  } catch (error) {
    throw new Error(getApiErrorMessage(error));
  }
}

export async function getLeaveRequestSummary(user: AuthUser): Promise<LeaveRequestSummaryRecord> {
  if (DEMO_MODE) {
    const visible = filterDemoRequests(user, { page: 1, pageSize: 100 }, false, 'leaves.decide');
    return {
      pending: visible.filter((item) => item.status === 'Pending').length,
      approved: visible.filter((item) => item.status === 'Approved').length,
      total: visible.length,
    };
  }

  try {
    const { data } = await leaveApi.get<LeaveRequestSummaryRecord>('/api/v1/leave-requests/summary');
    return data;
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function getCalendarLeaves(user: AuthUser, from: string, to: string): Promise<LeaveRequest[]> {
  if (DEMO_MODE) return filterDemoRequests(user, { page: 1, pageSize: Number.MAX_SAFE_INTEGER }).filter((item) => ['Pending', 'Approved'].includes(item.status) && item.startDate <= to && item.endDate >= from);
  try {
    const { data } = await leaveApi.get<LeaveRequestRecord[]>('/api/v1/leave-requests/calendar', { params: { from, to } });
    return await mapApiRequests(data, user);
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function getBalances(user: AuthUser): Promise<LeaveBalance[]> {
  if (DEMO_MODE) {
    const requests = loadDemoState().requests.filter((item) => item.employeeId === user.id);
    const used = (code: LeaveRequest['typeCode']) => requests.filter((item) => item.typeCode === code && item.status === 'Approved').reduce((sum, item) => sum + item.days, 0);
    const pending = (code: LeaveRequest['typeCode']) => requests.filter((item) => item.typeCode === code && item.status === 'Pending').reduce((sum, item) => sum + item.days, 0);
    const annualUsed = used('ANNUAL'); const annualPending = pending('ANNUAL');
    const sickUsed = used('SICK'); const sickPending = pending('SICK');
    return [
      { code: 'ANNUAL', name: 'Nghỉ phép năm', entitled: 12, used: annualUsed, pending: annualPending, available: 12 - annualUsed - annualPending, color: 'blue' },
      { code: 'SICK', name: 'Nghỉ ốm', entitled: 10, used: sickUsed, pending: sickPending, available: 10 - sickUsed - sickPending, color: 'violet' },
      { code: 'UNPAID', name: 'Nghỉ không lương', entitled: null, used: used('UNPAID'), pending: pending('UNPAID'), available: null, color: 'amber' },
    ];
  }
  try {
    const year = getBusinessYear();
    const [{ data: response }, { data: types }] = await Promise.all([
      leaveApi.post<LeaveBalanceRecord[]>('/api/v1/leave-balances/mine/synchronize', null, { params: { year } }),
      hrApi.get<LeaveTypeRecord[]>('/api/v1/leave-types'),
    ]);
    return types.map((type) => {
      const balance = response.find((item) => item.leaveTypeId === type.id);
      const code = type.code.toUpperCase();
      const entitled = type.deductsBalance ? (balance?.entitled ?? 0) : null;
      const used = balance?.used ?? 0;
      const pending = balance?.pending ?? 0;
      return {
        code,
        name: getLocalizedLeaveTypeName(type.code, type.name),
        entitled,
        policyDays: type.deductsBalance ? (balance?.policyDays ?? entitled ?? 0) : undefined,
        used,
        pending,
        available: type.deductsBalance ? (balance?.available ?? Math.max(0, (entitled ?? 0) - used - pending)) : null,
        color: leaveColor(code),
      };
    });
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function createLeaveRequest(user: AuthUser, input: CreateLeaveInput): Promise<void> {
  const today = new Date();
  const todayDate = getBusinessDate(today);
  if (input.startDate < todayDate) throw new Error('Ngày bắt đầu nghỉ phải từ hôm nay trở đi.');
  if (input.endDate < input.startDate) throw new Error('Ngày kết thúc phải bằng hoặc sau ngày bắt đầu.');
  if (!input.reason.trim()) throw new Error('Vui lòng nhập lý do nghỉ phép.');
  if (DEMO_MODE) {
    updateDemoState((state) => {
      const days = countWeekdays(input.startDate, input.endDate, state.holidays);
      if (days < 1) throw new Error('Khoảng thời gian không có ngày làm việc hợp lệ.');
      const employee = state.employees.find((item) => item.id === user.id);
      if (!employee?.isActive) throw new Error('Tài khoản nhân viên không hoạt động.');
      const overlap = state.requests.some((item) => item.employeeId === user.id && ['Pending', 'Approved'].includes(item.status) && input.startDate <= item.endDate && input.endDate >= item.startDate);
      if (overlap) throw new Error('Khoảng thời gian bị trùng với đơn nghỉ đang chờ hoặc đã duyệt.');
      const policy = state.policies.find((item) => item.typeCode === input.typeCode && item.isActive);
      if (!policy) throw new Error('Loại nghỉ phép không khả dụng.');
      if (policy.deductsBalance && policy.daysPerYear !== null) {
        const taken = state.requests.filter((item) => item.employeeId === user.id && item.typeCode === input.typeCode && ['Pending', 'Approved'].includes(item.status)).reduce((sum, item) => sum + item.days, 0);
        if (taken + days > policy.daysPerYear) throw new Error(`Không đủ số dư ${policy.typeName.toLowerCase()}.`);
      }
      const approver = employee.managerName || 'HR Team';
      const request: LeaveRequest = { id: `LR-${getBusinessYear()}-${String(state.requests.length + 15).padStart(3, '0')}`, employeeId: user.id, employeeName: employee.fullName, employeeCode: employee.code, departmentName: employee.departmentName, typeCode: input.typeCode, typeName: getLocalizedLeaveTypeName(policy.typeCode, policy.typeName), startDate: input.startDate, endDate: input.endDate, days, reason: input.reason.trim(), status: 'Pending', approverName: approver, createdAt: new Date().toISOString() };
      return { ...state, requests: [request, ...state.requests] };
    });
    return;
  }
  try {
    const { data: leaveTypes } = await hrApi.get<LeaveTypeRecord[]>('/api/v1/leave-types');
    const leaveType = leaveTypes.find((item) => item.code.toUpperCase() === input.typeCode && item.isActive !== false);
    if (!leaveType) throw new Error(`Leave type ${input.typeCode} is not available in HR Service.`);
    await leaveApi.post<LeaveRequestRecord>('/api/v1/leave-requests', { leaveTypeId: leaveType.id, startDate: input.startDate, endDate: input.endDate, reason: input.reason.trim() });
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function cancelLeaveRequest(id: string): Promise<void> {
  if (DEMO_MODE) {
    updateDemoState((state) => {
      const current = state.requests.find((item) => item.id === id);
      if (!current) throw new Error('Không tìm thấy đơn nghỉ phép.');
      if (current.status !== 'Pending') throw new Error('Chỉ có thể hủy đơn đang chờ duyệt.');
      return { ...state, requests: state.requests.map((item) => item.id === id ? { ...item, status: 'Cancelled' } : item) };
    });
    return;
  }
  try { await leaveApi.post(`/api/v1/leave-requests/${encodeURIComponent(id)}/cancel`, { note: null }); }
  catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function decideLeaveRequest(id: string, decision: 'approve' | 'reject', note = ''): Promise<void> {
  if (DEMO_MODE) {
    updateDemoState((state) => {
      const current = state.requests.find((item) => item.id === id);
      if (!current) throw new Error('Không tìm thấy đơn nghỉ phép.');
      if (current.status !== 'Pending') throw new Error('Đơn này không còn ở trạng thái chờ duyệt.');
      return { ...state, requests: state.requests.map((item) => item.id === id ? { ...item, status: decision === 'approve' ? 'Approved' : 'Rejected', decisionNote: note || undefined } : item) };
    });
    return;
  }
  try {
    await leaveApi.patch(`/api/v1/leave-requests/${encodeURIComponent(id)}/decision`, {
      decision,
      note,
    });
  } catch (error) { throw new Error(getApiErrorMessage(error)); }
}

export async function getPolicies(
  year = getBusinessYear(),
  asOfDate = year === getBusinessYear() ? getBusinessDate() : `${year}-12-31`,
  includeLegacyFallback = false,
): Promise<LeavePolicy[]> {
  if (DEMO_MODE) {
    const savedPolicies = new Map(
      loadDemoState().policies.map((policy) => [policy.typeCode.toUpperCase(), policy]),
    );
    if ([...savedPolicies.keys()].some((code) => !builtInLeaveTypes.some((type) => type.code === code))) {
      updateDemoState((state) => ({
        ...state,
        policies: state.policies.filter((policy) =>
          builtInLeaveTypes.some((type) => type.code === policy.typeCode.toUpperCase())),
      }));
    }
    return builtInLeaveTypes.map((type) => {
      const policy = savedPolicies.get(type.code);
      return {
        id: policy?.id ?? `type-${type.code}`,
        year,
        typeCode: type.code,
        typeName: type.name,
        daysPerYear: type.deductsBalance ? policy?.daysPerYear ?? type.defaultDays : null,
        paid: type.isPaid,
        deductsBalance: type.deductsBalance,
        description: leaveDescription(type.code),
        isActive: policy?.isActive ?? false,
        leaveTypeId: policy?.leaveTypeId,
        policyId: policy?.policyId,
      };
    });
  }
  try {
    const { data: catalog } = await hrApi.get<LeaveCatalogRecord>('/api/v1/leave-catalog', {
      params: { year, includeInactive: true },
    });
    const { leaveTypes: types, leavePolicies: policies } = catalog;
    return builtInLeaveTypes.map((definition) => {
      const type = types.find((candidate) => candidate.code.toUpperCase() === definition.code);
      const candidates = type
        ? policies
          .filter((candidate) => candidate.leaveTypeId === type.id && candidate.year === year)
          .sort((left, right) =>
            (right.effectiveFrom ?? '').localeCompare(left.effectiveFrom ?? '') ||
            (right.createdAtUtc ?? '').localeCompare(left.createdAtUtc ?? '') ||
            right.id - left.id)
        : [];
      const firstDayOfPolicyYear = `${year}-01-01`;
      const policy = candidates.find((candidate) =>
        Boolean(candidate.effectiveFrom) &&
        candidate.effectiveFrom! >= firstDayOfPolicyYear &&
        candidate.effectiveFrom! <= asOfDate)
        // Keep a legacy row available for appending a valid version, but do not
        // expose its prior-year EffectiveFrom as the current policy date.
        ?? (includeLegacyFallback
          ? candidates.find((candidate) =>
            !candidate.effectiveFrom || candidate.effectiveFrom < firstDayOfPolicyYear)
          : undefined);
      return {
        id: type ? `type-${type.id}` : `type-${definition.code}`,
        leaveTypeId: type?.id,
        policyId: policy?.id,
        effectiveFrom: policy?.effectiveFrom &&
          policy.effectiveFrom >= `${year}-01-01` &&
          policy.effectiveFrom <= `${year}-12-31`
          ? policy.effectiveFrom
          : undefined,
        reason: policy?.reason,
        year,
        typeCode: definition.code,
        typeName: definition.name,
        daysPerYear: definition.deductsBalance
          ? policy?.daysPerYear ?? (type?.isActive ? null : definition.defaultDays)
          : null,
        paid: definition.isPaid,
        deductsBalance: definition.deductsBalance,
        description: leaveDescription(definition.code),
        isActive: type?.isActive ?? false,
      };
    });
  } catch (error) { throw new Error(`Không tải được loại nghỉ/chính sách. ${getApiErrorMessage(error)}`); }
}

export async function getPolicyVersions(year?: number): Promise<LeavePolicy[]> {
  if (DEMO_MODE) {
    const state = loadDemoState();
    const demoYear = year ?? getBusinessYear();
    return builtInLeaveTypes.flatMap((definition) => {
      const policy = state.policies.find((item) =>
        item.typeCode.toUpperCase() === definition.code);
      if (!policy || !definition.deductsBalance || !policy.isActive) return [];
      return [{
        ...policy,
        year: demoYear,
        versionNumber: 1,
        policyId: policy.policyId,
        daysPerYear: policy.daysPerYear,
      }];
    });
  }

  try {
    const params = year === undefined
      ? { includeInactive: true }
      : { year, includeInactive: true };
    const { data: catalog } = await hrApi.get<LeaveCatalogRecord>('/api/v1/leave-catalog', { params });

    return builtInLeaveTypes.flatMap((definition) => {
      if (!definition.deductsBalance) return [];
      const type = catalog.leaveTypes.find(
        (candidate) => candidate.code.toUpperCase() === definition.code,
      );
      if (!type) return [];

      const versions = catalog.leavePolicies
        .filter((candidate) => {
          if (candidate.leaveTypeId !== type.id || (year !== undefined && candidate.year !== year)) {
            return false;
          }
          const firstDayOfPolicyYear = `${candidate.year}-01-01`;
          const lastDayOfPolicyYear = `${candidate.year}-12-31`;
          return Boolean(candidate.effectiveFrom) &&
            candidate.effectiveFrom! >= firstDayOfPolicyYear &&
            candidate.effectiveFrom! <= lastDayOfPolicyYear;
        })
        .sort((left, right) =>
          left.year - right.year ||
          (left.effectiveFrom ?? '').localeCompare(right.effectiveFrom ?? '') ||
          (left.createdAtUtc ?? '').localeCompare(right.createdAtUtc ?? '') ||
          left.id - right.id);

      const yearVersionCounters = new Map<number, number>();
      return versions.map((version): LeavePolicy => {
        const versionNumber = (yearVersionCounters.get(version.year) ?? 0) + 1;
        yearVersionCounters.set(version.year, versionNumber);
        return {
          id: `type-${type.id}-policy-${version.id}`,
          leaveTypeId: type.id,
          policyId: version.id,
          year: version.year,
          versionNumber,
          typeCode: definition.code,
          typeName: definition.name,
          daysPerYear: version.daysPerYear,
          paid: definition.isPaid,
          deductsBalance: definition.deductsBalance,
          description: leaveDescription(definition.code),
          isActive: type.isActive ?? false,
          effectiveFrom: version.effectiveFrom,
          reason: version.reason,
        };
      });
    });
  } catch (error) {
    throw new Error(`Không tải được lịch sử phiên bản chính sách. ${getApiErrorMessage(error)}`);
  }
}

export async function restoreBuiltInLeaveType(policy: LeavePolicy): Promise<void> {
  const definition = builtInLeaveTypes.find((type) => type.code === policy.typeCode);
  if (!definition) throw new Error(`Unsupported built-in leave type: ${policy.typeCode}.`);
  const year = policy.year ?? getBusinessYear();
  if (DEMO_MODE) {
    updateDemoState((state) => {
      const existing = state.policies.find((item) => item.typeCode === policy.typeCode);
      const restored: LeavePolicy = {
        ...policy,
        id: existing?.id ?? policy.id,
        typeName: definition.name,
        paid: definition.isPaid,
        deductsBalance: definition.deductsBalance,
        daysPerYear: definition.deductsBalance
          ? existing?.daysPerYear ?? definition.defaultDays
          : null,
        description: leaveDescription(definition.code),
        isActive: true,
        year,
      };
      return {
        ...state,
        policies: existing
          ? state.policies.map((item) => item.typeCode === policy.typeCode ? restored : item)
          : [...state.policies, restored],
      };
    });
    return;
  }

  try {
    const { data: catalog } = await hrApi.get<LeaveCatalogRecord>('/api/v1/leave-catalog', {
      params: { year, includeInactive: true },
    });
    const { leaveTypes: types, leavePolicies: policies } = catalog;
    const existingType = types.find((item) => item.code.toUpperCase() === definition.code);
    let leaveTypeId: number;
    const typePayload = {
      name: definition.name,
      isPaid: definition.isPaid,
      deductsBalance: definition.deductsBalance,
      isActive: true,
    };
    if (existingType) {
      leaveTypeId = existingType.id;
      await hrApi.put(`/api/v1/leave-types/${leaveTypeId}`, typePayload);
    } else {
      const { data: createdType } = await hrApi.post<LeaveTypeRecord>('/api/v1/leave-types', {
        code: definition.code,
        ...typePayload,
      });
      leaveTypeId = createdType.id;
    }

    if (definition.deductsBalance && !policies.some((item) =>
      item.leaveTypeId === leaveTypeId && item.year === year)) {
      await hrApi.post('/api/v1/leave-policies', {
        leaveTypeId,
        year,
        daysPerYear: definition.defaultDays,
      });
    }
  } catch (error) { throw new Error(`Không thể thêm lại chính sách nghỉ. ${getApiErrorMessage(error)}`); }
}

export interface LeavePolicyUsage {
  policyVersionId: number;
  referencedAllocations: number;
}

export async function getPolicyVersionUsage(policyVersionId: number): Promise<number> {
  if (DEMO_MODE) return 0;
  try {
    const { data } = await leaveApi.get<LeavePolicyUsage>(
      `/api/v1/leave-policy-usage/${policyVersionId}`,
    );
    return data.referencedAllocations;
  } catch (error) {
    throw new Error(`Không kiểm tra được lịch sử sử dụng chính sách. ${getApiErrorMessage(error)}`);
  }
}

export async function editPolicyVersion(policy: LeavePolicy): Promise<void> {
  if (!policy.policyId || !policy.leaveTypeId || !policy.year || policy.daysPerYear === null) {
    throw new Error('Thiếu thông tin phiên bản chính sách cần sửa.');
  }
  const year = policy.year;
  if (year < getBusinessYear()) {
    throw new Error('Không thể sửa chính sách của năm đã qua.');
  }
  if (!policy.effectiveFrom) {
    throw new Error('Phiên bản chính sách chưa có ngày hiệu lực hợp lệ.');
  }
  if (policy.effectiveFrom <= getBusinessDate()) {
    throw new Error('Không thể sửa phiên bản chính sách đã hoặc đang có hiệu lực. Hãy tạo phiên bản mới có ngày hiệu lực trong tương lai.');
  }

  const referencedAllocations = await getPolicyVersionUsage(policy.policyId);
  if (referencedAllocations > 0) {
    throw new Error(
      `Không thể sửa phiên bản này vì đã được ${referencedAllocations} phân bổ nghỉ phép tham chiếu. Hãy tạo phiên bản mới.`,
    );
  }

  if (DEMO_MODE) {
    updateDemoState((state) => ({
      ...state,
      policies: state.policies.map((existing) =>
        existing.policyId === policy.policyId
          ? { ...existing, daysPerYear: policy.daysPerYear, reason: policy.reason }
          : existing),
    }));
    return;
  }

  try {
    await hrApi.put(`/api/v1/leave-policies/${policy.policyId}/edit`, {
      leaveTypeId: policy.leaveTypeId,
      year,
      daysPerYear: policy.daysPerYear,
      effectiveFrom: policy.effectiveFrom,
      reason: policy.reason?.trim() || 'Cập nhật chính sách nghỉ phép',
    });
  } catch (error) {
    throw new Error(`Không sửa được phiên bản chính sách. ${getApiErrorMessage(error)}`);
  }
}

export async function deletePolicyVersion(policy: LeavePolicy): Promise<void> {
  if (!policy.policyId || !policy.year) {
    throw new Error('Thiếu thông tin phiên bản chính sách cần xóa.');
  }
  if (policy.year < getBusinessYear()) {
    throw new Error('Không thể xóa chính sách của năm đã qua.');
  }
  if (!policy.effectiveFrom || policy.effectiveFrom <= getBusinessDate()) {
    throw new Error('Không thể xóa phiên bản chính sách đã hoặc đang có hiệu lực. Hãy tạo phiên bản mới có ngày hiệu lực trong tương lai.');
  }

  const referencedAllocations = await getPolicyVersionUsage(policy.policyId);
  if (referencedAllocations > 0) {
    throw new Error(
      `Không thể xóa phiên bản này vì đã được ${referencedAllocations} phân bổ nghỉ phép tham chiếu.`,
    );
  }

  if (DEMO_MODE) {
    updateDemoState((state) => ({
      ...state,
      policies: state.policies.filter((existing) => existing.policyId !== policy.policyId),
    }));
    return;
  }

  try {
    await hrApi.delete(`/api/v1/leave-policies/${policy.policyId}`);
  } catch (error) {
    throw new Error(`Không xóa được phiên bản chính sách. ${getApiErrorMessage(error)}`);
  }
}

export async function savePolicies(policies: LeavePolicy[]): Promise<void> {
  if (DEMO_MODE) {
    const definitions = new Map(builtInLeaveTypes.map((type) => [type.code, type]));
    updateDemoState((state) => ({
      ...state,
      policies: state.policies.map((existing) => {
        const updated = policies.find((policy) => policy.typeCode === existing.typeCode);
        const definition = definitions.get(existing.typeCode as BuiltInLeaveTypeCode);
        if (!updated || !definition) return existing;
        return {
          ...existing,
          ...updated,
          typeName: definition.name,
          paid: definition.isPaid,
          deductsBalance: definition.deductsBalance,
          description: leaveDescription(definition.code),
        };
      }),
    }));
    return;
  }
  try {
    const defaultYear = getBusinessYear();

    // Policy version changes must not update the separate LeaveType resource.
    // Keeping this request isolated avoids requiring leave-types.update for a
    // user who is authorized only to manage leave-policy versions.
    for (const policy of policies) {
      if (!policy.leaveTypeId) {
        throw new Error(`Missing leaveTypeId for ${policy.typeName}.`);
      }

      const definition = builtInLeaveTypes.find((type) => type.code === policy.typeCode);
      if (!definition) {
        throw new Error(`Unsupported leave type: ${policy.typeCode}.`);
      }
      if (!definition.deductsBalance || policy.daysPerYear === null) continue;

      const year = policy.year ?? defaultYear;
      if (!Number.isInteger(year) || year < getBusinessYear()) {
        throw new Error('Chỉ có thể thay đổi chính sách của năm hiện tại hoặc tương lai.');
      }
      if (!policy.effectiveFrom) {
        throw new Error('Vui lòng chọn ngày hiệu lực cho phiên bản chính sách.');
      }

      const firstDayOfPolicyYear = `${year}-01-01`;
      const earliestAllowedDate = getBusinessDate() > firstDayOfPolicyYear
        ? getBusinessDate()
        : firstDayOfPolicyYear;
      if (policy.effectiveFrom < earliestAllowedDate ||
          policy.effectiveFrom > `${year}-12-31`) {
        throw new Error(
          `Ngày hiệu lực phải nằm trong năm ${year} và không trước ${earliestAllowedDate}.`,
        );
      }

      const body = {
        leaveTypeId: policy.leaveTypeId,
        year,
        daysPerYear: policy.daysPerYear,
        effectiveFrom: policy.effectiveFrom,
        reason: policy.reason?.trim() || 'Cập nhật chính sách nghỉ phép',
      };

      if (policy.policyId) {
        await hrApi.put(`/api/v1/leave-policies/${policy.policyId}`, body);
      } else {
        await hrApi.post('/api/v1/leave-policies', body);
      }
    }
  } catch (error) { throw new Error(`Không lưu được chính sách. ${getApiErrorMessage(error)}`); }
}

export async function getHolidays(from?: string, to?: string): Promise<Holiday[]> {
  const currentYear = getBusinessYear();
  const start = from ?? `${currentYear}-01-01`;
  const end = to ?? `${currentYear + 1}-12-31`;
  if (DEMO_MODE) {
    const holidays = loadDemoState().holidays;
    return holidays.filter((holiday) => holiday.date >= start && holiday.date <= end);
  }
  try {
    const params: Record<string, string> = { from: start, to: end };
    const { data } = await hrApi.get<HolidayRecord[]>('/api/v1/holidays', { params });
    return data.map((item) => ({ id: String(item.id), name: item.name, date: item.holidayDate }));
  } catch (error) { throw new Error(`Không tải được ngày lễ. ${getApiErrorMessage(error)}`); }
}

export async function saveHolidays(holidays: Holiday[]): Promise<Holiday[]> {
  if (DEMO_MODE) { updateDemoState((state) => ({ ...state, holidays })); return holidays; }
  try {
    // The policy screen edits the visible holiday list as a whole, so diff against the server list.
    const existing = await getHolidays();
    const incomingIds = new Set(holidays.filter((item) => /^\d+$/.test(item.id)).map((item) => item.id));
    const existingIds = new Set(existing.map((item) => item.id));
    await Promise.all([
      ...holidays.map(async (holiday) => {
        const body = { name: holiday.name.trim(), holidayDate: holiday.date };
        if (/^\d+$/.test(holiday.id) && existingIds.has(holiday.id)) {
          await hrApi.put(`/api/v1/holidays/${holiday.id}`, body);
        } else {
          await hrApi.post('/api/v1/holidays', body);
        }
      }),
      ...existing.filter((holiday) => !incomingIds.has(holiday.id)).map((holiday) => hrApi.delete(`/api/v1/holidays/${holiday.id}`)),
    ]);
    return await getHolidays();
  } catch (error) { throw new Error(`Không lưu được ngày lễ. ${getApiErrorMessage(error)}`); }
}
