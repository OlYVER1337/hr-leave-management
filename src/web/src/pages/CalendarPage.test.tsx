import { render, screen } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthUser, LeaveRequest } from '../types';
import { useAuth } from '../contexts';
import { getCalendarLeaves, getHolidays } from '../services/leaveService';
import { CalendarPage } from './CalendarPage';
import { getBusinessDate } from '../utils/businessTime';

const mocks = vi.hoisted(() => ({
  useAuth: vi.fn(),
  getCalendarLeaves: vi.fn(),
  getHolidays: vi.fn(),
}));

vi.mock('../contexts', () => ({ useAuth: mocks.useAuth }));
vi.mock('../services/leaveService', () => ({
  getCalendarLeaves: mocks.getCalendarLeaves,
  getHolidays: mocks.getHolidays,
}));

const employee: AuthUser = {
  id: 'employee-1',
  fullName: 'Nguyễn An',
  email: 'employee@example.com',
  role: 'Employee',
  accessToken: 'test-token',
  permissions: [
    { p: 'employees.read', s: ['Self'] },
    { p: 'leaves.read', s: ['Self'] },
    { p: 'leaves.create', s: ['Self'] },
    { p: 'leaves.cancel', s: ['Self'] },
  ],
};

function todayIso() {
  return getBusinessDate();
}

const request: LeaveRequest = {
  id: 'request-1',
  employeeId: employee.id,
  employeeName: employee.fullName,
  employeeCode: 'E001',
  departmentName: 'Kỹ thuật',
  typeCode: 'ANNUAL',
  typeName: 'Nghỉ phép năm',
  startDate: todayIso(),
  endDate: todayIso(),
  days: 1,
  reason: 'Personal leave',
  status: 'Approved',
  approverName: 'Quản lý',
  createdAt: new Date().toISOString(),
};

describe('CalendarPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useAuth).mockReturnValue({
      user: employee,
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    vi.mocked(getCalendarLeaves).mockResolvedValue([request]);
    vi.mocked(getHolidays).mockResolvedValue([
      { id: 'holiday-1', name: 'Ngày lễ demo', date: todayIso() },
    ]);
  });

  it('filters calendar events by employee name or code and exposes sorting controls', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter>
        <CalendarPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Ngày lễ demo')).toBeInTheDocument();
    const search = screen.getByRole('textbox', { name: 'Tìm nhân viên trong lịch nghỉ' });
    await user.type(search, 'E001');
    expect(screen.getAllByText('Nguyễn An').length).toBeGreaterThan(0);

    await user.clear(search);
    await user.type(search, 'không tồn tại');
    expect(screen.queryByText('Nguyễn An')).not.toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Sắp xếp lịch nghỉ' })).toBeInTheDocument();
    expect(screen.getByRole('combobox', { name: 'Thứ tự sắp xếp lịch nghỉ' })).toBeInTheDocument();
  });

  it('shows approved leave and holidays on the selected day', async () => {
    render(
      <MemoryRouter>
        <CalendarPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Ngày lễ demo')).toBeInTheDocument();
    expect(await screen.findAllByText('Nguyễn An')).not.toHaveLength(0);
    expect(getCalendarLeaves).toHaveBeenCalledWith(
      employee,
      expect.stringMatching(/^\d{4}-\d{2}-01$/),
      expect.stringMatching(/^\d{4}-\d{2}-\d{2}$/),
    );
  });
});
