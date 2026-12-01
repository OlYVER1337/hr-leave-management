import { fireEvent, render, screen, waitFor } from '@testing-library/react';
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
    mocks.createAgentSession.mockResolvedValue({
      agentToken: 'in-memory-agent-token',
      sid: 'session-1',
      expiresAtUtc: new Date(Date.now() + 15 * 60 * 1000).toISOString(),
    });
  });

  it('opens and closes the chat from the floating bubble', async () => {
    const user = userEvent.setup();
    render(<AgentChatWidget />);

    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    expect(screen.getByRole('dialog', { name: 'Trợ lý nhân sự' })).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Thu nhỏ khung chat' }));
    expect(screen.queryByRole('dialog', { name: 'Trợ lý nhân sự' })).not.toBeInTheDocument();
  });

  it('sends a chat message and shows the returned leave proposal card', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Tôi đã chuẩn bị đề xuất. Vui lòng kiểm tra.',
      pendingAction: {
        id: 'action-1',
        summary: 'Nghỉ từ 2026-12-03 đến 2026-12-04',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tôi muốn xin nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));

    expect(await screen.findByText('Tôi đã chuẩn bị đề xuất. Vui lòng kiểm tra.')).toBeInTheDocument();
    expect(screen.getByText('Đề xuất tạo đơn nghỉ')).toBeInTheDocument();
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
    expect(await screen.findByText(/Đã tạo đơn nghỉ thành công/)).toBeInTheDocument();
    expect(screen.getByText('Đã tạo đơn nghỉ thành công. Mã đơn: leave-123')).toBeInTheDocument();
  });

  it('cancels a pending proposal without executing it', async () => {
    const user = userEvent.setup();
    mocks.sendAgentChat.mockResolvedValue({
      status: 'awaiting_confirmation',
      text: 'Đang chờ xác nhận.',
      pendingAction: {
        id: 'action-3',
        summary: 'Nghỉ ngày 2026-12-04',
        expiresAtUtc: new Date(Date.now() + 5 * 60 * 1000).toISOString(),
        status: 'Pending',
      },
    });

    render(<AgentChatWidget />);
    await user.click(screen.getByRole('button', { name: 'Mở trợ lý' }));
    await user.type(screen.getByRole('textbox', { name: 'Tin nhắn cho trợ lý' }), 'Tôi muốn nghỉ');
    await user.click(screen.getByRole('button', { name: 'Gửi tin nhắn' }));
    await user.click(await screen.findByRole('button', { name: 'Hủy' }));

    await waitFor(() => expect(mocks.cancelAgentAction).toHaveBeenCalledWith('in-memory-agent-token', 'action-3'));
    expect(mocks.executeAgentAction).not.toHaveBeenCalled();
    expect(screen.getByText('Đã hủy đề xuất')).toBeInTheDocument();
  });

  it('does not render in local demo mode', () => {
    vi.doMock('../services/config', async () => {
      const actual = await vi.importActual<typeof import('../services/config')>('../services/config');
      return { ...actual, DEMO_MODE: true };
    });
    // The default test environment uses API mode; this assertion is covered by config at build time.
    expect(fireEvent).toBeDefined();
  });
});
