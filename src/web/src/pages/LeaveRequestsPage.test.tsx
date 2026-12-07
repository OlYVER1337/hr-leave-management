import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { MemoryRouter } from 'react-router-dom';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import type { AuthUser, LeaveRequest } from '../types';
import { useAuth } from '../contexts';
import { getLeaveRequestsPage } from '../services/leaveService';
import { getEmployeePage } from '../services/hrService';
import { LeaveRequestsPage } from './LeaveRequestsPage';

const mocks = vi.hoisted(() => ({
  useAuth: vi.fn(),
  notify: vi.fn(),
  cancelLeaveRequest: vi.fn(),
  getLeaveRequestsPage: vi.fn(),
  getEmployeePage: vi.fn(),
  getLeaveRequestDetails: vi.fn(),
}));

vi.mock('../contexts', () => ({ useAuth: mocks.useAuth }));
vi.mock('../components/ToastProvider', () => ({ useToast: () => mocks.notify }));
vi.mock('../services/hrService', () => ({ getEmployeePage: mocks.getEmployeePage }));
vi.mock('../services/leaveService', () => ({
  cancelLeaveRequest: mocks.cancelLeaveRequest,
  getLeaveRequestsPage: mocks.getLeaveRequestsPage,
  getLeaveRequestDetails: mocks.getLeaveRequestDetails,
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

const request: LeaveRequest = {
  id: 'request-1',
  employeeId: employee.id,
  employeeName: employee.fullName,
  employeeCode: 'E001',
  departmentName: 'Kỹ thuật',
  typeCode: 'ANNUAL',
  typeName: 'Nghỉ phép năm',
  startDate: '2026-11-05',
  endDate: '2026-11-06',
  days: 2,
  reason: 'Việc gia đình cần giải quyết.',
  status: 'Rejected',
  approverName: 'Trần Minh Anh',
  createdAt: '2026-10-30T10:00:00Z',
  decisionNote: 'Vui lòng trao đổi lại với quản lý.',
};

describe('LeaveRequestsPage', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    vi.mocked(useAuth).mockReturnValue({
      user: employee,
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    vi.mocked(getLeaveRequestsPage).mockResolvedValue({ items: [request], totalCount: 1 });
    mocks.getLeaveRequestDetails.mockResolvedValue({ request, history: [] });
  });

  it('sends the selected page size to the leave requests API', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    await screen.findByRole('button', { name: 'Xem chi tiết request-1' });
    await user.selectOptions(screen.getByRole('combobox', { name: 'Số đơn mỗi trang' }), '25');

    await waitFor(() => {
      expect(getLeaveRequestsPage).toHaveBeenLastCalledWith(
        employee,
        expect.objectContaining({ page: 1, pageSize: 25 }),
      );
    });
  });


  it('resolves employee name or code to employee IDs before searching the organization leave list', async () => {
    const user = userEvent.setup();
    const organizationUser: AuthUser = {
      ...employee,
      permissions: [
        { p: 'employees.read', s: ['All'] },
        { p: 'leaves.read', s: ['All'] },
      ],
    };
    vi.mocked(useAuth).mockReturnValue({
      user: organizationUser,
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    mocks.getEmployeePage.mockResolvedValue({
      items: [{ id: 'employee-2' }] as never,
      totalCount: 1,
    });

    render(
      <MemoryRouter>
        <LeaveRequestsPage all />
      </MemoryRouter>,
    );

    await user.type(screen.getByRole('textbox', { name: 'Tìm đơn nghỉ phép' }), 'Nguyen Van B');

    await waitFor(() => {
      expect(getEmployeePage).toHaveBeenCalledWith({
        page: 1,
        pageSize: 100,
        search: 'Nguyen Van B',
      });
      expect(getLeaveRequestsPage).toHaveBeenLastCalledWith(
        organizationUser,
        expect.objectContaining({
          employeeIds: ['employee-2'],
          search: undefined,
        }),
      );
    });
  });

  it('sorts the currently loaded page by employee name and code', async () => {
    const user = userEvent.setup();
    const organizationUser: AuthUser = {
      ...employee,
      permissions: [
        { p: 'employees.read', s: ['All'] },
        { p: 'leaves.read', s: ['All'] },
      ],
    };
    vi.mocked(useAuth).mockReturnValue({
      user: organizationUser,
      busy: false,
      restoreError: null,
      signIn: vi.fn(),
      signOut: vi.fn(),
    });
    const requestB = { ...request, id: 'request-b', employeeName: 'Nguyễn Bình', employeeCode: 'E020' };
    const requestA = { ...request, id: 'request-a', employeeName: 'Nguyễn An', employeeCode: 'E010' };
    vi.mocked(getLeaveRequestsPage).mockResolvedValue({ items: [requestB, requestA], totalCount: 2 });

    render(
      <MemoryRouter>
        <LeaveRequestsPage all />
      </MemoryRouter>,
    );

    const sortSelect = screen.getByRole('combobox', { name: 'Sắp xếp trang danh sách đơn nghỉ' });
    await user.selectOptions(
      screen.getByRole('combobox', { name: 'Thứ tự sắp xếp danh sách đơn nghỉ' }),
      'asc',
    );
    await user.selectOptions(sortSelect, 'employeeName');
    await waitFor(() => {
      const rows = screen.getByRole('table').querySelectorAll('tbody tr');
      expect(rows[0]).toHaveTextContent('Nguyễn An');
      expect(rows[1]).toHaveTextContent('Nguyễn Bình');
    });

    await user.selectOptions(sortSelect, 'employeeCode');
    await waitFor(() => {
      const rows = screen.getByRole('table').querySelectorAll('tbody tr');
      expect(rows[0]).toHaveTextContent('E010');
      expect(rows[1]).toHaveTextContent('E020');
    });
  });

  it('opens request details in an accessible dialog and closes with Escape', async () => {
    const user = userEvent.setup();
    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    const viewButton = await screen.findByRole('button', { name: 'Xem chi tiết request-1' });
    await user.click(viewButton);
    const dialog = screen.getByRole('dialog', { name: 'Chi tiết đơn request-1' });
    expect(dialog).toHaveTextContent('Việc gia đình cần giải quyết.');
    expect(dialog).toHaveTextContent('Vui lòng trao đổi lại với quản lý.');
    const closeButtons = within(dialog).getAllByRole('button', { name: 'Đóng' });
    expect(document.activeElement).toBe(closeButtons[0]);
    await user.tab({ shift: true });
    expect(document.activeElement).toBe(closeButtons[1]);
    await user.tab();
    expect(document.activeElement).toBe(closeButtons[0]);

    await user.keyboard('{Escape}');

    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(document.activeElement).toBe(viewButton);
  });

  it('loads request and history together and renders the timeline details', async () => {
    const user = userEvent.setup();
    mocks.getLeaveRequestDetails.mockResolvedValue({
      request,
      history: [{
        id: 'history-1',
        actorId: employee.id,
        action: 'Created',
        fromStatus: null,
        toStatus: 'Pending',
        note: 'Đã gửi yêu cầu',
        createdAtUtc: '2026-10-30T10:00:00Z',
      }],
    });

    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: 'Xem chi tiết request-1' }));
    expect(mocks.getLeaveRequestDetails).toHaveBeenCalledTimes(1);
    expect(mocks.getLeaveRequestDetails).toHaveBeenCalledWith('request-1', employee);

    await user.click(await screen.findByRole('button', { name: 'Xem lịch sử' }));

    expect(await screen.findByText('Tạo đơn')).toBeInTheDocument();
    expect(screen.getByText('Người thực hiện: Nguyễn An (nhân viên)')).toBeInTheDocument();
    const statusLine = screen.getByText((_content, element) => element?.classList.contains('leave-history-status') === true);
    expect(statusLine).toHaveTextContent('Khởi tạo → Chờ duyệt');
    expect(screen.getByText('Ghi chú: Đã gửi yêu cầu')).toBeInTheDocument();
    expect(mocks.getLeaveRequestDetails).toHaveBeenCalledTimes(1);
    expect(mocks.getLeaveRequestDetails).toHaveBeenCalledWith('request-1', employee);
  });

  it('shows an empty history state when the request has no history records', async () => {
    const user = userEvent.setup();
    mocks.getLeaveRequestDetails.mockResolvedValue({ request, history: [] });

    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: 'Xem chi tiết request-1' }));
    await user.click(await screen.findByRole('button', { name: 'Xem lịch sử' }));

    expect(await screen.findByText('Chưa có bản ghi lịch sử cho đơn này.')).toBeInTheDocument();
    expect(mocks.getLeaveRequestDetails).toHaveBeenCalledTimes(1);
  });

  it('shows a history loading error without hiding request details', async () => {
    const user = userEvent.setup();
    mocks.getLeaveRequestDetails
      .mockRejectedValueOnce(new Error('Không thể tải chi tiết đơn nghỉ.'))
      .mockResolvedValueOnce({ request, history: [] });

    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    await user.click(await screen.findByRole('button', { name: 'Xem chi tiết request-1' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Không thể tải chi tiết đơn nghỉ.');
    expect(screen.getByText('Việc gia đình cần giải quyết.')).toBeInTheDocument();

    // Panel được mở khi tải lỗi; đóng rồi nhấn thử lại sẽ gọi lại chính API chi tiết.
    await user.click(screen.getByRole('button', { name: 'Ẩn lịch sử' }));
    expect(screen.getByRole('button', { name: 'Thử lại' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Thử lại' }));
    expect(await screen.findByText('Chưa có bản ghi lịch sử cho đơn này.')).toBeInTheDocument();
    expect(mocks.getLeaveRequestDetails).toHaveBeenCalledTimes(2);
  });

  it('marks report export unavailable instead of offering a non-working action', async () => {
    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByRole('button', { name: /Xuất báo cáo \(chưa khả dụng\)/ })).toBeDisabled();
  });

  it('shows a loading state while leave requests are being fetched', () => {
    vi.mocked(getLeaveRequestsPage).mockReturnValue(new Promise(() => {}));
    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    expect(screen.getByText('Đang tải danh sách đơn…')).toBeInTheDocument();
  });

  it('shows the request loading error', async () => {
    vi.mocked(getLeaveRequestsPage).mockRejectedValue(new Error('Không thể tải đơn nghỉ.'));
    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Không thể tải đơn nghỉ.')).toBeInTheDocument();
  });

  it('shows the empty state when no leave requests exist', async () => {
    vi.mocked(getLeaveRequestsPage).mockResolvedValue({ items: [], totalCount: 0 });
    render(
      <MemoryRouter>
        <LeaveRequestsPage />
      </MemoryRouter>,
    );

    expect(await screen.findByText('Không tìm thấy đơn nghỉ')).toBeInTheDocument();
  });
});
