import { CalendarDays, Check, CheckCircle2, LoaderCircle, XCircle } from 'lucide-react';
import type { AgentPendingAction } from '../services/agentService';
import {
  isSupportedPendingAction,
  type AgentChatEntry,
} from '../hooks/useAgentChat';

type ActionSummaryRow = { label: string; value: string };

function formatActionDate(value: string): string {
  const match = value.match(/^(\d{4})-(\d{2})-(\d{2})$/);
  return match ? `${match[3]}/${match[2]}/${match[1]}` : value;
}

function formatExpiry(value: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return 'thời hạn ngắn';
  return date.toLocaleString('vi-VN', {
    hour: '2-digit',
    minute: '2-digit',
    day: '2-digit',
    month: '2-digit',
  });
}

function getActionTitle(action: AgentPendingAction): string {
  switch (action.actionType) {
    case 'LEAVE_CANCEL': return 'Đề xuất hủy đơn nghỉ';
    case 'LEAVE_DECISION':
      return action.decision === 'approve' ? 'Đề xuất duyệt đơn nghỉ'
        : action.decision === 'reject' ? 'Đề xuất từ chối đơn nghỉ' : 'Đề xuất xử lý đơn nghỉ';
    case 'LEAVE_CREATE': return 'Đề xuất tạo đơn nghỉ';
    default: return 'Đề xuất không hợp lệ';
  }
}

function getActionConfirmLabel(action: AgentPendingAction): string {
  switch (action.actionType) {
    case 'LEAVE_CANCEL': return 'Xác nhận hủy đơn';
    case 'LEAVE_DECISION':
      return action.decision === 'approve' ? 'Xác nhận duyệt đơn'
        : action.decision === 'reject' ? 'Xác nhận từ chối đơn' : 'Xác nhận quyết định';
    case 'LEAVE_CREATE': return 'Xác nhận tạo đơn';
    default: return 'Không thể xác nhận';
  }
}

function parseActionSummary(summary: string, action: AgentPendingAction): ActionSummaryRow[] {
  const match = summary.match(
    /^(.*?)\s+từ\s+(\d{4}-\d{2}-\d{2}|\d{2}\/\d{2}\/\d{4})\s+đến\s+(\d{4}-\d{2}-\d{2}|\d{2}\/\d{2}\/\d{4})\s+\(([\d.,]+)\s+ngày làm việc\)\.\s*Lý do:\s*([\s\S]*)$/i,
  );
  if (!match) return [{ label: 'Chi tiết', value: summary }];

  let descriptor = match[1].trim();
  let actionLabel = 'Tạo đơn';
  if (action.actionType === 'LEAVE_CANCEL') {
    actionLabel = 'Hủy đơn';
    descriptor = descriptor.replace(/^Hủy đơn\s+/i, '');
  } else if (action.actionType === 'LEAVE_DECISION') {
    actionLabel = action.decision === 'reject' ? 'Từ chối đơn' : 'Duyệt đơn';
    descriptor = descriptor.replace(/^(?:Duyệt|Từ chối) đơn\s+/i, '');
  }

  const rows: ActionSummaryRow[] = [{ label: 'Thao tác', value: actionLabel }];
  if (action.actionType === 'LEAVE_DECISION') {
    const employeeSeparator = descriptor.lastIndexOf(' của ');
    if (employeeSeparator > 0) {
      rows.push({ label: 'Loại nghỉ', value: descriptor.slice(0, employeeSeparator).trim() });
      rows.push({ label: 'Nhân viên', value: descriptor.slice(employeeSeparator + 5).trim() });
    } else {
      rows.push({ label: 'Đơn nghỉ', value: descriptor });
    }
  } else {
    rows.push({ label: 'Loại nghỉ', value: descriptor });
  }

  rows.push({
    label: 'Thời gian',
    value: `${formatActionDate(match[2])} – ${formatActionDate(match[3])}`,
  });
  rows.push({ label: 'Số ngày làm việc', value: match[4] });
  if (match[5].trim()) rows.push({ label: 'Lý do', value: match[5].trim() });
  return rows;
}

type AgentActionCardProps = {
  entry: AgentChatEntry;
  actingEntryId: string | null;
  onConfirm: (entry: AgentChatEntry) => void;
  onRetry: (entry: AgentChatEntry) => void;
  onCancel: (entry: AgentChatEntry) => void;
};

export function AgentActionCard({
  entry,
  actingEntryId,
  onConfirm,
  onRetry,
  onCancel,
}: AgentActionCardProps) {
  if (!entry.pendingAction) return null;
  const action = entry.pendingAction;

  return (
    <section
      className="agent-action-card agent-chat-result-card"
      role="group"
      aria-label={getActionTitle(action)}
    >
      <header className="agent-action-card-title agent-result-card-heading">
        <CalendarDays size={16} />
        <strong>{getActionTitle(action)}</strong>
      </header>
      <dl className="agent-result-card-rows">
        {parseActionSummary(action.summary, action).map((row, index) => (
          <div className="agent-result-card-row" key={row.label + '-' + index}>
            <dt>{row.label}</dt>
            <dd>{row.value}</dd>
          </div>
        ))}
      </dl>
      <small className="agent-action-expiry">Đề xuất hết hạn lúc {formatExpiry(action.expiresAtUtc)}</small>
      {entry.actionState === 'pending' && (
        <div className="agent-action-buttons">
          <button
            type="button"
            className="agent-action-confirm"
            disabled={actingEntryId !== null || !isSupportedPendingAction(action)}
            onClick={() => onConfirm(entry)}
          >
            <Check size={15} /> {getActionConfirmLabel(action)}
          </button>
          <button
            type="button"
            className="agent-action-cancel"
            disabled={actingEntryId !== null}
            onClick={() => onCancel(entry)}
          >
            Bỏ đề xuất
          </button>
        </div>
      )}
      {entry.actionState === 'processing' && (
        <div className="agent-action-status"><LoaderCircle size={15} /> Đang thực hiện...</div>
      )}
      {entry.actionState === 'succeeded' && (
        <div className="agent-action-status is-success"><CheckCircle2 size={15} /> {entry.actionResult}</div>
      )}
      {entry.actionState === 'cancelled' && (
        <div className="agent-action-status"><XCircle size={15} /> Đã hủy đề xuất</div>
      )}
      {entry.actionState === 'failed' && (
        <div className="agent-action-status is-error"><XCircle size={15} /> Không thể xác nhận đề xuất</div>
      )}
      {entry.actionState === 'unknown' && (
        <>
          <div className="agent-action-status is-warning"><XCircle size={15} /> Chưa xác định kết quả thực hiện</div>
          <div className="agent-action-buttons">
            <button
              type="button"
              className="agent-action-confirm"
              disabled={actingEntryId !== null}
              onClick={() => onRetry(entry)}
            >
              <Check size={15} /> Thử đối soát lại
            </button>
          </div>
        </>
      )}
    </section>
  );
}
