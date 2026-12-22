import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { AgentChatWidget } from './AgentChatWidget';

const mocks = vi.hoisted(() => ({
  createAgentSession: vi.fn(),
  sendAgentChat: vi.fn(),
  confirmAgentAction: vi.fn(),
  cancelAgentAction: vi.fn(),
  executeAgentAction: vi.fn(),
}));

vi.mock('../services/config', () => ({
  DEMO_MODE: false,
  AGENT_CHAT_TRANSCRIPT_STORAGE_KEY: 'hr_agent_chat_transcript_v1',
}));

vi.mock('../services/agentService', () => ({
  createAgentSession: mocks.createAgentSession,
  sendAgentChat: mocks.sendAgentChat,
  confirmAgentAction: mocks.confirmAgentAction,
  cancelAgentAction: mocks.cancelAgentAction,
  executeAgentAction: mocks.executeAgentAction,
}));

describe('AgentChatWidget', () => {
  beforeEach(() => {
    vi.clearAllMocks();
    sessionStorage.clear();
    mocks.createAgentSession.mockResolvedValue({
      agentToken: 'in-memory-agent-token',
      sid: 'session-1',
      expiresAtUtc: new Date(Date.now() + 15 * 60 * 1000).toISOString(),
    });
  });

  it('preserves the current chat transcript after remounting within the browser session', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat
      .mockResolvedValueOnce({ status: 'completed', text: 'Đã ghi nhớ mã nhân viên ABC.' })
      .mockResolvedValueOnce({ status: 'completed', text: 'Đã tra cứu nhân viên ABC.' });

    const firstRender = render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Ghi nhớ mã nhân viên ABC');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    await waitFor(() => {
      expect(screen.getByText('Đã ghi nhớ mã nhân viên ABC.')).toBeInTheDocument();
    });

    firstRender.unmount();
    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));

    expect(screen.getByText('Ghi nhớ mã nhân viên ABC')).toBeInTheDocument();
    expect(screen.getByText('Đã ghi nhớ mã nhân viên ABC.')).toBeInTheDocument();

    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Cho tôi xem nhân viên này');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    await waitFor(() => {
      expect(mocks.sendAgentChat).toHaveBeenCalledTimes(2);
    });
    expect(mocks.sendAgentChat.mock.calls[1][1]).toEqual(
      expect.arrayContaining([
        { role: 'user', content: 'Ghi nhớ mã nhân viên ABC' },
        { role: 'assistant', content: 'Đã ghi nhớ mã nhân viên ABC.' },
        { role: 'user', content: 'Cho tôi xem nhân viên này' },
      ]),
    );
  });

  it('renders managed employees as visual cards instead of a long markdown line', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: '**Danh sách nhân viên toàn hệ thống**\n**Số nhân viên trả về: 3/3**\n- Mã nhân viên: HR001 | Họ tên: Nguyen Nhat Minh | Email: minh1234564567@gmail.com | Vai trò: HR | Ngày vào làm: 2026-12-01 | Trạng thái: Đang hoạt động | Phòng ban: HR | Quản lý trực tiếp: Không có\n- Mã nhân viên: Manager001 | Họ tên: Nguyen Van A | Email: examble@gmail.com | Vai trò: Manager | Ngày vào làm: 2026-12-01 | Trạng thái: Đang hoạt động | Phòng ban: Demo | Quản lý trực tiếp: Không có\n- Mã nhân viên: Employee001 | Họ tên: Nguyen Van B | Email: examble01@gmail.com | Vai trò: Employee | Ngày vào làm: 2026-12-01 | Trạng thái: Đang hoạt động | Phòng ban: Demo | Quản lý trực tiếp: Nguyen Van A',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Liệt kê toàn bộ nhân viên');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    expect(await screen.findByRole('group', { name: 'Danh sách nhân viên toàn hệ thống' })).toBeInTheDocument();
    expect(screen.getByText('HR001')).toBeInTheDocument();
    expect(screen.getByText('Nguyen Van B')).toBeInTheDocument();
    expect(screen.getByText('examble01@gmail.com')).toBeInTheDocument();
    expect(screen.getAllByText('Nguyen Van A').length).toBeGreaterThanOrEqual(1);
    expect(screen.getByText('Hiển thị 3/3 nhân viên')).toBeInTheDocument();
  });

  it('parses employee lines written by the model as "CODE - Họ tên: ... - Email: ..." without losing the name', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: '**Danh sách nhân viên:**\n**Hiển thị 2/2 nhân viên**\n- HR001 - Họ tên: Nguyen Nhat Minh - Email: minh1234564567@gmail.com - Vai trò: HR - Ngày vào làm: 2026-12-01 - Trạng thái: Đang hoạt động - Phòng ban: HR - Quản lý trực tiếp: Không có\nEmployee001 - Họ tên: Nguyen Van B - Email: examble01@gmail.com - Vai trò: Employee - Trạng thái: Ngừng hoạt động - Phòng ban: Demo',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Danh sách nhân viên');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    expect(await screen.findByText('Nguyen Nhat Minh')).toBeInTheDocument();
    expect(screen.getByText('Nguyen Van B')).toBeInTheDocument();
    expect(screen.getByText('minh1234564567@gmail.com')).toBeInTheDocument();
    expect(screen.getByText('Hiển thị 2/2 nhân viên')).toBeInTheDocument();
    expect(screen.queryByText('Chưa có tên')).not.toBeInTheDocument();
  });

  it('allows retrying a failed chat message', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat
      .mockRejectedValueOnce(new Error('Không thể kết nối trợ lý.'))
      .mockResolvedValueOnce({ status: 'completed', text: 'Đã phản hồi sau khi thử lại.' });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Thử lại tin nhắn này');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Không thể kết nối trợ lý.');
    await user.click(screen.getByRole('button', { name: 'Thử lại' }));

    expect(await screen.findByText('Đã phản hồi sau khi thử lại.')).toBeInTheDocument();
    expect(mocks.sendAgentChat).toHaveBeenCalledTimes(2);
    expect(screen.getAllByText('Thử lại tin nhắn này')).toHaveLength(1);

    const retryMessages = mocks.sendAgentChat.mock.calls[1][1];
    expect(retryMessages.filter((message: { role: string; content: string }) =>
      message.role === 'user' &&
      message.content === 'Thử lại tin nhắn này')).toHaveLength(1);
  });

  it('opens and closes the chat from the floating bubble', async () => {
    const user = userEvent.setup();
    render(<AgentChatWidget />);

    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    expect(screen.getByRole('dialog', { name: 'Trợ lý nhân sự' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Thu nhỏ khung chat' }));
    expect(screen.queryByRole('dialog', { name: 'Trợ lý nhân sự' })).not.toBeInTheDocument();
  });

  it('renders leave balances as a structured table', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: 'Năm 2026, số dư phép của bạn: Nghỉ phép năm: còn 12 ngày (được cấp 12, đã dùng 0, đang chờ 0); Nghỉ ốm: còn 8 ngày (được cấp 10, đã dùng 0, đang chờ 2).',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Kiểm tra số dư phép năm nay của tôi');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Số dư phép năm 2026' });
    const table = within(card).getByRole('table', { name: 'Số dư phép năm 2026' });
    expect(within(table).getAllByRole('columnheader').map((header) => header.textContent)).toEqual([
      'Loại nghỉ', 'Được cấp', 'Đã dùng', 'Đang chờ', 'Còn lại',
    ]);
    expect(table.querySelectorAll('tbody tr')).toHaveLength(2);

    const annualLeaveRow = within(table).getByRole('row', { name: /Nghỉ phép năm/ });
    expect(annualLeaveRow).toHaveTextContent('12 ngày');
    expect(annualLeaveRow).toHaveTextContent('0 ngày');

    const sickLeaveRow = within(table).getByRole('row', { name: /Nghỉ ốm/ });
    expect(sickLeaveRow).toHaveTextContent('10 ngày');
    expect(sickLeaveRow).toHaveTextContent('2 ngày');
    expect(sickLeaveRow).toHaveTextContent('8 ngày');
  });

  it('renders employee statistics inside a structured result card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Thống kê nhân sự toàn hệ thống**',
        '- Tổng số nhân viên: 4',
        '- Đang hoạt động: 4',
        '- Ngừng hoạt động: 0',
        '- Quản lý đang hoạt động: 1',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Thống kê nhân sự');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Thống kê nhân sự toàn hệ thống' });
    expect(card).toHaveClass('agent-chat-result-card');
    expect(card).toHaveTextContent('Tổng số nhân viên');
    expect(card).toHaveTextContent('Đang hoạt động');
    expect(card).toHaveTextContent('Quản lý đang hoạt động');
    expect(card.querySelectorAll('dd')).toHaveLength(4);
  });

  it('renders multiline leave statistics as KPI cards and a separate employee breakdown', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Thống kê đơn nghỉ từ 09/12/2026 đến 20/12/2026**',
        'Tổng số đơn',
        '**11 (toàn hệ thống)**',
        'Đơn đang chờ duyệt',
        '**1 (toàn hệ thống)**',
        'Đơn đã duyệt',
        '**4 (toàn hệ thống)**',
        'Đơn bị từ chối',
        '**2 (toàn hệ thống)**',
        'Đơn đã hủy',
        '**3 (toàn hệ thống)**',
        'Nhân viên có ít nhất một đơn nghỉ (không trùng)',
        '**3 (toàn hệ thống)**',
        'Nhân viên có đơn đang chờ duyệt (không trùng)',
        '**1 (toàn hệ thống)**',
        'Nhân viên có đơn đã duyệt (không trùng)',
        '**2 (toàn hệ thống)**',
        'Nhân viên có đơn bị từ chối (không trùng)',
        '**1 (toàn hệ thống)**',
        'Nhân viên có đơn đã hủy (không trùng)',
        '**2 (toàn hệ thống)**',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Thống kê đơn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', {
      name: 'Thống kê đơn nghỉ từ 09/12/2026 đến 20/12/2026',
    });
    expect(card.querySelectorAll('.agent-result-card-stat')).toHaveLength(1);
    expect(card.querySelectorAll('[aria-label="Đơn theo trạng thái"] .agent-result-card-breakdown-row')).toHaveLength(4);
    expect(card.querySelectorAll('.agent-result-card-progress')).toHaveLength(4);
    expect(card.querySelectorAll('[aria-label="Nhân viên theo trạng thái"] .agent-result-card-breakdown-row')).toHaveLength(5);
    expect(card).toHaveTextContent('Tổng số đơn');
    expect(card).toHaveTextContent('11');
    expect(card).toHaveTextContent('đang chờ duyệt');
    expect(card).toHaveTextContent('đã hủy');
    expect(card).toHaveTextContent('bị từ chối');
    expect(card).toHaveTextContent('Đơn theo trạng thái');
    expect(card).toHaveTextContent('Nhân viên theo trạng thái');
    expect(card).toHaveTextContent('bị từ chối');
    expect(card).not.toHaveTextContent('**11 (toàn hệ thống)**');
  });

  it('renders a single-line department statistic as a KPI card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: '**Thống kê nhân sự theo phòng HR (toàn hệ thống)** - Số nhân viên phù hợp: 1',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Phòng HR có bao nhiêu nhân viên');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', {
      name: 'Thống kê nhân sự theo phòng HR (toàn hệ thống)',
    });
    expect(card).toHaveTextContent('Số nhân viên phù hợp');
    expect(card).toHaveTextContent('1');
    expect(card.querySelectorAll('.agent-result-card-stat')).toHaveLength(1);
  });

  it('normalizes escaped Markdown before rendering one-line manager statistics', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: '\\*\\*Thống kê quản lý đang hoạt động\\*\\* - Quản lý đang hoạt động: 1',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Có bao nhiêu Manager đang hoạt động?');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Thống kê quản lý đang hoạt động' });
    expect(card).toHaveTextContent('Quản lý đang hoạt động');
    expect(card).toHaveTextContent('1');
    expect(card.querySelectorAll('.agent-result-card-stat')).toHaveLength(1);
  });

  it('renders employee lookup details inside a structured result card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Thông tin nhân viên**',
        '- Họ tên: Nguyễn Văn A',
        '- Mã nhân viên: EMP-001',
        '- Email: a@example.test',
        '- Vai trò: Employee',
        '- Phòng ban: Kỹ thuật',
        '- Trạng thái: Đang hoạt động',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tra cứu nhân viên');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Thông tin nhân viên' });
    expect(card).toHaveTextContent('Nguyễn Văn A');
    expect(card).toHaveTextContent('EMP-001');
    expect(card).toHaveTextContent('a@example.test');
    expect(card.querySelectorAll('dd')).toHaveLength(6);
  });

  it('renders multiple leave requests as separate cards in a result card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Các đơn nghỉ của Nguyễn Văn A**',
        '- Đơn 1: Nghỉ phép năm | 03/12/2026 – 04/12/2026 | 2 ngày làm việc | Đã duyệt',
        '- Đơn 2: Nghỉ ốm | 08/12/2026 – 09/12/2026 | 2 ngày làm việc | Đang chờ duyệt',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tra cứu đơn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Các đơn nghỉ của Nguyễn Văn A' });
    const requests = within(card).getAllByRole('listitem');
    expect(requests).toHaveLength(2);
    expect(requests[0]).toHaveTextContent('Nghỉ phép năm');
    expect(requests[0]).toHaveTextContent('03/12/2026 – 04/12/2026');
    expect(requests[0]).toHaveTextContent('2 ngày làm việc');
    expect(requests[0]).toHaveTextContent('Đã duyệt');
    expect(requests[1]).toHaveTextContent('Nghỉ ốm');
    expect(requests[1]).toHaveTextContent('08/12/2026 – 09/12/2026');
    expect(requests[1]).toHaveTextContent('Đang chờ duyệt');
  });

  it('renders all filtered leave requests as separate visual cards with IDs and status badges', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Các đơn nghỉ theo bộ lọc** (7/7)',
        '1. Nghỉ phép năm | Mã đơn nghỉ: ab7b31f1-027c-43cb-8c1e-64f071e38625 | 28/12/2026 – 29/12/2026 (2 ngày làm việc) — Đang chờ duyệt. Lý do: về quê',
        '2. Nghỉ không lương | Mã đơn nghỉ: 0861484e-3666-4f67-a8cd-f1a33905cb92 | 11/12/2026 – 15/12/2026 (3 ngày làm việc) — Đã duyệt. Lý do: Việc cá nhân',
        '3. Nghỉ phép năm | Mã đơn nghỉ: bc41dc12-fa80-47bc-a115-a2445da9a2c5 | 08/12/2026 – 10/12/2026 (3 ngày làm việc) — Đã duyệt. Lý do: tôi có việc cá nhân',
        '4. Nghỉ ốm | Mã đơn nghỉ: fc5f2a1e-92f8-4113-8089-8b5c243ed86e | 07/12/2026 – 10/12/2026 (4 ngày làm việc) — Đã hủy. Lý do: Nghỉ ốm',
        '5. Nghỉ phép năm | Mã đơn nghỉ: 001fea35-096d-4087-874d-658448a9456e | 20/12/2026 – 24/12/2026 (4 ngày làm việc) — Đã duyệt. Lý do: tôi bận việc cá nhân',
        '6. Nghỉ ốm | Mã đơn nghỉ: 65a2a04a-680c-459d-93b1-86b483b20b24 | 03/12/2026 – 10/12/2026 (6 ngày làm việc) — Đã từ chối. Lý do: bị ốm',
        '7. Nghỉ ốm | Mã đơn nghỉ: a33ea372-8418-46af-bc42-6f4573d5257f | 03/12/2026 – 10/12/2026 (6 ngày làm việc) — Đã từ chối. Lý do: bị ốm',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Liệt kê tất cả đơn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Các đơn nghỉ theo bộ lọc' });
    const requestCards = within(card).getAllByRole('listitem');
    expect(requestCards).toHaveLength(7);
    expect(requestCards[5]).toHaveTextContent('65a2a04a-680c-459d-93b1-86b483b20b24');
    expect(requestCards[6]).toHaveTextContent('a33ea372-8418-46af-bc42-6f4573d5257f');
    expect(requestCards[0]).toHaveTextContent('Đang chờ duyệt');
    expect(requestCards[3]).toHaveTextContent('Đã hủy');
    expect(requestCards[5]).toHaveTextContent('Đã từ chối');
    expect(requestCards[6]).toHaveTextContent('Đã từ chối');
    expect(requestCards[5]).toHaveTextContent('03/12/2026 – 10/12/2026');
    expect(requestCards[5]).toHaveTextContent('6 ngày làm việc');
    expect(requestCards[5]).toHaveTextContent('Lý do: bị ốm');
    expect(requestCards[0].querySelector('.agent-result-status')).toHaveClass('is-pending');
    expect(requestCards[1].querySelector('.agent-result-status')).toHaveClass('is-approved');
    expect(requestCards[3].querySelector('.agent-result-status')).toHaveClass('is-cancelled');
    expect(requestCards[5].querySelector('.agent-result-status')).toHaveClass('is-rejected');
    expect(within(card).getByText('7/7 đơn')).toBeInTheDocument();
  });

  it('parses legacy leave entries with the date range and working days in one parenthesis', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Đơn nghỉ đã hủy của Manager001**',
        '- Đơn 1: Nghỉ ốm (07/12/2026 – 10/12/2026, 4 ngày làm việc) — Đã hủy. Lý do: Nghỉ ốm',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Liệt kê đơn đã hủy');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Đơn nghỉ đã hủy của Manager001' });
    const request = within(card).getByRole('listitem');
    expect(request).toHaveTextContent('Nghỉ ốm');
    expect(request).toHaveTextContent('07/12/2026 – 10/12/2026');
    expect(request).toHaveTextContent('4 ngày làm việc');
    expect(request).toHaveTextContent('Đã hủy');
    expect(request).toHaveTextContent('Lý do: Nghỉ ốm');
  });

  it('keeps employee profile and recent leave requests in one structured card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Thông tin nhân viên**',
        '- Họ tên: Nguyen Van A',
        '- Mã nhân viên: Manager001',
        '- Email: examble@gmail.com',
        '- Vai trò: Manager',
        '- Phòng ban: Demo',
        '- Trạng thái: Đang hoạt động',
        '**Đơn nghỉ gần đây** (2/7)',
        '1. Nghỉ phép năm | Mã đơn nghỉ: ab7b31f1-027c-43cb-8c1e-64f071e38625 | 28/12/2026 – 29/12/2026 (2 ngày làm việc) — Đang chờ duyệt. Lý do: về quê',
        '2. Nghỉ ốm | Mã đơn nghỉ: fc5f2a1e-92f8-4113-8089-8b5c243ed86e | 07/12/2026 – 10/12/2026 (4 ngày làm việc) — Đã hủy. Lý do: Nghỉ ốm',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tra cứu hồ sơ và đơn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Thông tin nhân viên' });
    expect(card).toHaveTextContent('Manager001');
    expect(card).toHaveTextContent('Nguyen Van A');
    expect(card).toHaveTextContent('Đơn nghỉ gần đây');
    expect(within(card).getAllByRole('listitem')).toHaveLength(2);
    expect(card).toHaveTextContent('Đang chờ duyệt');
    expect(card).toHaveTextContent('Đã hủy');
  });

  it('renders department counts as compact metric tiles', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Số lượng nhân viên theo phòng ban (toàn hệ thống)**',
        '- Demo: 3 nhân viên',
        '- HR: 1 nhân viên',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Thống kê theo phòng ban');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', {
      name: 'Số lượng nhân viên theo phòng ban (toàn hệ thống)',
    });
    expect(card.querySelectorAll('.agent-result-department')).toHaveLength(2);
    expect(card).toHaveTextContent('Demo');
    expect(card).toHaveTextContent('3');
    expect(card).toHaveTextContent('HR');
    expect(card).toHaveTextContent('1');
  });

  it('renders leave request details and history in a structured card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'completed',
      text: [
        '**Chi tiết đơn nghỉ**',
        '- Loại nghỉ: Nghỉ ốm',
        '- Thời gian: 03/12/2026 – 04/12/2026',
        '- Số ngày làm việc: 2',
        '- Trạng thái: Đã duyệt',
        '**Lịch sử xử lý**',
        '- Lịch sử 1: 03/12/2026 lúc 08:30 – Đơn được tạo',
        '- Lịch sử 2: 04/12/2026 lúc 09:15 – Đơn được duyệt',
      ].join('\n'),
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Xem chi tiết đơn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const card = await screen.findByRole('group', { name: 'Chi tiết đơn nghỉ' });
    expect(card).toHaveTextContent('Nghỉ ốm');
    expect(card).toHaveTextContent('Đã duyệt');
    expect(card).toHaveTextContent('Lịch sử xử lý');
    expect(card).toHaveTextContent('Đơn được tạo');
    expect(card).toHaveTextContent('Đơn được duyệt');
    expect(card.querySelectorAll('dd')).toHaveLength(6);
  });

  it('sends a chat message and shows the returned leave proposal card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Tôi đã chuẩn bị đề xuất. Vui lòng kiểm tra.',
      pendingAction: {
        id: 'action-1',
        actionType: 'LEAVE_CREATE',
        summary: 'Nghỉ phép năm từ 2026-12-03 đến 2026-12-04 (2 ngày làm việc). Lý do: Khám bệnh',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tôi muốn xin nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    expect(await screen.findByText('Tôi đã chuẩn bị đề xuất. Vui lòng kiểm tra.')).toBeInTheDocument();
    const actionCard = await screen.findByRole('group', { name: 'Đề xuất tạo đơn nghỉ' });
    expect(actionCard).toHaveClass('agent-chat-result-card');
    expect(actionCard).toHaveTextContent('Loại nghỉ');
    expect(actionCard).toHaveTextContent('Nghỉ phép năm');
    expect(actionCard).toHaveTextContent('03/12/2026 – 04/12/2026');
    expect(actionCard).toHaveTextContent('Khám bệnh');
    expect(actionCard.querySelectorAll('dd')).toHaveLength(5);
    expect(mocks.createAgentSession).toHaveBeenCalledOnce();
    expect(mocks.sendAgentChat).toHaveBeenCalledWith('in-memory-agent-token', [
      { role: 'user', content: 'Tôi muốn xin nghỉ' },
    ]);
  });

  it('confirms a proposal and executes the leave request only after the click', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Xem lại đề xuất trước khi tạo đơn.',
      pendingAction: {
        id: 'action-2',
        actionType: 'LEAVE_CREATE',
        summary: 'Nghỉ ngày 2026-12-03',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });
    mocks.executeAgentAction.mockResolvedValue({
      actionId: 'action-2',
      leaveRequestId: 'leave-123',
      status: 'succeeded',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Xin nghỉ ngày 03/12');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));
    await user.click(await screen.findByRole('button', { name: 'Xác nhận tạo đơn' }));

    await waitFor(() => {
      expect(mocks.confirmAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'action-2');
      expect(mocks.executeAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'action-2');
    });
    expect(await screen.findByText('Đã tạo đơn nghỉ thành công. Đơn đang chờ xử lý.')).toBeInTheDocument();
    expect(screen.queryByText(/leave-123/)).not.toBeInTheDocument();
  });

  it('confirms a leave cancellation proposal with cancellation-specific labels', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Đề xuất hủy đơn nghỉ đã được chuẩn bị.',
      pendingAction: {
        id: 'cancel-action-1',
        actionType: 'LEAVE_CANCEL',
        summary: 'Hủy đơn Nghỉ ốm từ 07/12/2026 đến 08/12/2026 (2 ngày làm việc). Lý do: Sốt',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });
    mocks.executeAgentAction.mockResolvedValue({
      actionId: 'cancel-action-1',
      leaveRequestId: null,
      status: 'succeeded',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Hủy đơn nghỉ ốm');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const actionCard = await screen.findByRole('group', { name: 'Đề xuất hủy đơn nghỉ' });
    expect(actionCard).toHaveTextContent('Thao tác');
    expect(actionCard).toHaveTextContent('Hủy đơn');
    expect(actionCard).toHaveTextContent('Loại nghỉ');
    expect(actionCard).toHaveTextContent('Nghỉ ốm');
    expect(actionCard).toHaveTextContent('Sốt');
    await user.click(screen.getByRole('button', { name: 'Xác nhận hủy đơn' }));

    await waitFor(() => {
      expect(mocks.confirmAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'cancel-action-1');
      expect(mocks.executeAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'cancel-action-1');
    });
    expect(await screen.findByText('Đã hủy đơn nghỉ thành công.')).toBeInTheDocument();
  });

  it('confirms a manager leave decision only from the decision card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Đề xuất xử lý đơn nghỉ đã được chuẩn bị.',
      pendingAction: {
        id: 'decision-action-1',
        actionType: 'LEAVE_DECISION',
        decision: 'approve',
        summary: 'Duyệt đơn Nghỉ ốm của Nguyễn Văn A từ 07/12/2026 đến 08/12/2026 (2 ngày làm việc). Lý do: Sốt',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });
    mocks.executeAgentAction.mockResolvedValue({
      actionId: 'decision-action-1',
      leaveRequestId: 'leave-decision-1',
      status: 'succeeded',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Duyệt đơn nghỉ ốm');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const actionCard = await screen.findByRole('group', { name: 'Đề xuất duyệt đơn nghỉ' });
    expect(actionCard).toHaveTextContent('Thao tác');
    expect(actionCard).toHaveTextContent('Duyệt đơn');
    expect(actionCard).toHaveTextContent('Loại nghỉ');
    expect(actionCard).toHaveTextContent('Nghỉ ốm');
    expect(actionCard).toHaveTextContent('Nhân viên');
    expect(actionCard).toHaveTextContent('Nguyễn Văn A');
    await user.click(screen.getByRole('button', { name: 'Xác nhận duyệt đơn' }));

    await waitFor(() => {
      expect(mocks.confirmAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'decision-action-1');
      expect(mocks.executeAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'decision-action-1');
    });
    expect(await screen.findByText('Đã duyệt đơn nghỉ thành công.')).toBeInTheDocument();
  });

  it('shows the correct confirmation and result for a rejected leave request', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Đề xuất từ chối đơn nghỉ đã được chuẩn bị.',
      pendingAction: {
        id: 'decision-reject-action',
        actionType: 'LEAVE_DECISION',
        decision: 'reject',
        summary: 'Từ chối đơn Nghỉ ốm của Nguyễn Văn A từ 07/12/2026 đến 08/12/2026 (2 ngày làm việc). Lý do: Sốt',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });
    mocks.executeAgentAction.mockResolvedValue({
      actionId: 'decision-reject-action',
      leaveRequestId: 'leave-decision-reject',
      status: 'succeeded',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Từ chối đơn nghỉ ốm');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    const actionCard = await screen.findByRole('group', { name: 'Đề xuất từ chối đơn nghỉ' });
    expect(actionCard).toHaveTextContent('Thao tác');
    expect(actionCard).toHaveTextContent('Từ chối đơn');
    expect(actionCard).toHaveTextContent('Nhân viên');
    expect(actionCard).toHaveTextContent('Nguyễn Văn A');
    await user.click(screen.getByRole('button', { name: 'Xác nhận từ chối đơn' }));
    await waitFor(() => {
      expect(mocks.confirmAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'decision-reject-action');
      expect(mocks.executeAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'decision-reject-action');
    });
    expect(await screen.findByText('Đã từ chối đơn nghỉ thành công.')).toBeInTheDocument();
  });

  it('does not execute a proposal when the user types confirmation in chat', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat
      .mockResolvedValueOnce({
        status: 'awaiting_confirmation',
        text: 'Đề xuất đã sẵn sàng.',
        pendingAction: {
          id: 'action-chat-confirm',
          actionType: 'LEAVE_CREATE',
          summary: 'Nghỉ ốm từ 2026-12-02 đến 2026-12-04',
          expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
          status: 'Pending',
        },
      })
      .mockResolvedValueOnce({
        status: 'completed',
        text: 'Bạn vui lòng bấm nút “Xác nhận tạo đơn” trên thẻ đề xuất.',
      });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    const input = screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' });
    await user.type(input, 'Nghỉ ốm ngày mai đến thứ sáu');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));
    expect(await screen.findByRole('button', { name: 'Xác nhận tạo đơn' })).toBeInTheDocument();

    await user.clear(input);
    await user.type(input, 'xác nhận, tạo đi');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    expect(await screen.findByText('Bạn vui lòng bấm nút “Xác nhận tạo đơn” trên thẻ đề xuất.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Xác nhận tạo đơn' })).toBeInTheDocument();
    expect(mocks.confirmAgentAction).not.toHaveBeenCalled();
    expect(mocks.executeAgentAction).not.toHaveBeenCalled();
  });

  it('allows retrying an unknown execution result without confirming the proposal twice', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Xem lại đề xuất trước khi tạo đơn.',
      pendingAction: {
        id: 'action-retry',
        actionType: 'LEAVE_CREATE',
        summary: 'Nghỉ ngày 2026-12-03',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });
    mocks.executeAgentAction
      .mockRejectedValueOnce(Object.assign(new Error('Leave Service timeout'), { outcomeUnknown: true }))
      .mockResolvedValueOnce({
        actionId: 'action-retry',
        leaveRequestId: 'leave-retry',
        status: 'succeeded',
      });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Xin nghỉ ngày 03/12');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));
    await user.click(await screen.findByRole('button', { name: 'Xác nhận tạo đơn' }));

    expect(await screen.findByRole('button', { name: 'Thử đối soát lại' })).toBeInTheDocument();
    expect(mocks.confirmAgentAction).toHaveBeenCalledTimes(1);
    expect(mocks.executeAgentAction).toHaveBeenCalledTimes(1);

    await user.click(screen.getByRole('button', { name: 'Thử đối soát lại' }));

    expect(await screen.findByText('Đã xác minh đơn nghỉ được tạo thành công. Đơn đang chờ xử lý.')).toBeInTheDocument();
    expect(mocks.confirmAgentAction).toHaveBeenCalledTimes(1);
    expect(mocks.executeAgentAction).toHaveBeenCalledTimes(2);
  });

  it('retries confirmation when the first confirmation response is lost', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Xem lại đề xuất trước khi tạo đơn.',
      pendingAction: {
        id: 'action-confirm-retry',
        actionType: 'LEAVE_CREATE',
        summary: 'Nghỉ ngày 2026-12-03',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });
    mocks.confirmAgentAction
      .mockRejectedValueOnce(Object.assign(new Error('HR confirmation timeout'), { outcomeUnknown: true }))
      .mockResolvedValueOnce(undefined);
    mocks.executeAgentAction.mockResolvedValue({
      actionId: 'action-confirm-retry',
      leaveRequestId: 'leave-confirm-retry',
      status: 'succeeded',
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Xin nghỉ ngày 03/12');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));
    await user.click(await screen.findByRole('button', { name: 'Xác nhận tạo đơn' }));

    expect(await screen.findByRole('button', { name: 'Thử đối soát lại' })).toBeInTheDocument();
    expect(mocks.executeAgentAction).not.toHaveBeenCalled();

    await user.click(screen.getByRole('button', { name: 'Thử đối soát lại' }));

    expect(await screen.findByText('Đã xác minh đơn nghỉ được tạo thành công. Đơn đang chờ xử lý.')).toBeInTheDocument();
    expect(mocks.confirmAgentAction).toHaveBeenCalledTimes(2);
    expect(mocks.executeAgentAction).toHaveBeenCalledTimes(1);
  });

  it('cancels a pending proposal without executing it', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Đang chờ xác nhận.',
      pendingAction: {
        id: 'action-3',
        actionType: 'LEAVE_CREATE',
        summary: 'Nghỉ ngày 2026-12-04',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tôi muốn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));
    await user.click(await screen.findByRole('button', { name: 'Bỏ đề xuất' }));

    await waitFor(() => expect(mocks.cancelAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'action-3'));
    expect(mocks.executeAgentAction).not.toHaveBeenCalled();
    expect(screen.getByText('Đã hủy đề xuất')).toBeInTheDocument();
  });
});
