import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from 'react';
import {
  Bot, CalendarDays, Check, CheckCircle2, ChevronDown, LoaderCircle, MessageCircle,
  Send, Sparkles, X, XCircle,
} from 'lucide-react';
import {
  cancelAgentAction, confirmAgentAction, createAgentSession, executeAgentAction,
  sendAgentChat, type AgentChatMessage, type AgentPendingAction,
} from '../services/agentService';
import { DEMO_MODE } from '../services/config';
import './AgentChatWidget.css';

type ActionState = 'pending' | 'processing' | 'succeeded' | 'cancelled' | 'failed' | 'unknown';

type ChatEntry = {
  id: string;
  role: 'user' | 'assistant';
  content: string;
  pendingAction?: AgentPendingAction;
  actionState?: ActionState;
  actionConfirmed?: boolean;
  actionResult?: string;
};

function isSupportedPendingAction(action: AgentPendingAction): boolean {
  if (action.actionType === 'LEAVE_DECISION')
    return action.decision === 'approve' || action.decision === 'reject';
  return action.actionType === 'LEAVE_CREATE' || action.actionType === 'LEAVE_CANCEL';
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

type ActionSummaryRow = { label: string; value: string };

function formatActionDate(value: string): string {
  const match = value.match(/^(\d{4})-(\d{2})-(\d{2})$/);
  return match ? `${match[3]}/${match[2]}/${match[1]}` : value;
}

function parseActionSummary(summary: string, action: AgentPendingAction): ActionSummaryRow[] {
  const match = summary.match(
    /^(.*?)\s+từ\s+(\d{4}-\d{2}-\d{2}|\d{2}\/\d{2}\/\d{4})\s+đến\s+(\d{4}-\d{2}-\d{2}|\d{2}\/\d{2}\/\d{4})\s+\(([\d.,]+)\s+ngày làm việc\)\.\s*Lý do:\s*([\s\S]*)$/i,
  );
  if (!match) {
    return [{ label: 'Chi tiết', value: summary }];
  }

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

function getActionSuccessMessage(action: AgentPendingAction, verified = false): string {
  switch (action.actionType) {
    case 'LEAVE_CANCEL':
      return verified ? 'Đã xác minh đơn nghỉ đã được hủy thành công.' : 'Đã hủy đơn nghỉ thành công.';
    case 'LEAVE_DECISION':
      if (action.decision === 'approve')
        return verified ? 'Đã xác minh đơn nghỉ đã được duyệt thành công.' : 'Đã duyệt đơn nghỉ thành công.';
      if (action.decision === 'reject')
        return verified ? 'Đã xác minh đơn nghỉ đã bị từ chối.' : 'Đã từ chối đơn nghỉ thành công.';
      return verified ? 'Đã xác minh quyết định xử lý đơn nghỉ thành công.' : 'Đã xử lý đơn nghỉ thành công.';
    case 'LEAVE_CREATE':
      return verified ? 'Đã xác minh đơn nghỉ được tạo thành công. Đơn đang chờ xử lý.'
        : 'Đã tạo đơn nghỉ thành công. Đơn đang chờ xử lý.';
    default:
      return verified ? 'Đã xác minh đề xuất được thực hiện thành công.' : 'Đề xuất đã được thực hiện thành công.';
  }
}

type AgentSession = {
  agentToken: string;
  expiresAtUtc: string;
};

function createEntryId(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto
    ? crypto.randomUUID()
    : String(Date.now()) + '-' + Math.random().toString(36).slice(2);
}

function isUnknownActionOutcome(error: unknown): boolean {
  return typeof error === 'object' &&
    error !== null &&
    'outcomeUnknown' in error &&
    error.outcomeUnknown === true;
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

type LeaveRequestView = {
  leaveType: string;
  requestId: string | null;
  period: string;
  workingDays: string;
  status: string;
  reason: string;
};

type StructuredMessage = {
  title: string;
  rows: Array<{ label: string; value: string }>;
  items: string[];
  notes: string[];
  stats?: Array<{ label: string; value: string }>;
  table?: {
    ariaLabel: string;
    headers: string[];
    rows: string[][];
  };
  leaveRequests?: {
    title: string;
    returnedCount: number;
    totalCount: number;
    items: LeaveRequestView[];
  };
};

function parseLeaveBalanceMessage(content: string): StructuredMessage | null {
  const normalized = content.replace(/\s+/g, ' ').trim();
  const balancePattern = /([^:;]+):\s*còn\s+([\d.,]+)\s+ngày\s*\(\s*được cấp\s+([\d.,]+)\s*,\s*đã dùng\s+([\d.,]+)\s*,\s*đang chờ\s+([\d.,]+)\s*\)/gi;
  const balances = Array.from(normalized.matchAll(balancePattern));
  if (balances.length === 0) return null;

  const year = normalized.match(/\bnăm\s+(20\d{2})\b/i)?.[1];
  const title = year ? 'Số dư phép năm ' + year : 'Số dư phép';
  return {
    title,
    rows: [],
    items: [],
    notes: [],
    table: {
      ariaLabel: title,
      headers: ['Loại nghỉ', 'Được cấp', 'Đã dùng', 'Đang chờ', 'Còn lại'],
      rows: balances.map((balance) => [
        balance[1].trim(),
        balance[3] + ' ngày',
        balance[4] + ' ngày',
        balance[5] + ' ngày',
        balance[2] + ' ngày',
      ]),
    },
  };
}

function splitStatValue(value: string): { amount: string; context: string } {
  const match = value.match(/^([\d.,]+)(.*)$/);
  return match
    ? { amount: match[1], context: match[2].trim() }
    : { amount: value, context: '' };
}

function parseLeaveRequestLine(sourceLine: string): LeaveRequestView | null {
  const itemMatch = sourceLine.match(/^(?:\d+[.)]|[-*])\s+(.+)$/);
  if (!itemMatch) return null;

  let line = itemMatch[1].trim();
  const requestId = line.match(/Mã đơn nghỉ:\s*([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})/i)?.[1] ?? null;
  if (requestId) {
    line = line.replace(/\s*\|\s*Mã đơn nghỉ:\s*[0-9a-f-]{36}\s*(?:\|\s*)?/i, ' | ');
  }

  const dateMatch = line.match(
    /(\d{2}\/\d{2}\/\d{4})(?:\s*(?:–|—|-|đến)\s*(\d{2}\/\d{2}\/\d{4}))?/i,
  );
  const workingDaysMatch = line.match(/\(([\d.,]+)\s+ngày làm việc\)|,\s*([\d.,]+)\s+ngày làm việc\)|\|\s*([\d.,]+)\s+ngày làm việc/i);
  if (!dateMatch || dateMatch.index === undefined || !workingDaysMatch) return null;

  const statusMatch = line.match(
    /[—–-]\s*(Đang chờ duyệt|Đã duyệt|Đã từ chối|Đã hủy)(?:\.\s*Lý do:\s*([\s\S]*))?\s*$/i,
  ) ?? line.match(
    /\|\s*(Đang chờ duyệt|Đã duyệt|Đã từ chối|Đã hủy)(?:\s*\|\s*(?:Lý do:\s*)?([\s\S]*))?\s*$/i,
  );
  if (!statusMatch) return null;

  const leaveType = line
    .slice(0, dateMatch.index)
    .replace(/^\s*Đơn\s+\d+\s*:\s*/i, '')
    .replace(/\s*(?:\||:|\(|từ)\s*$/i, '')
    .trim();
  if (!leaveType) return null;

  const period = dateMatch[2]
    ? dateMatch[1] + ' – ' + dateMatch[2]
    : dateMatch[1];
  return {
    leaveType,
    requestId,
    period,
    workingDays: workingDaysMatch[1] ?? workingDaysMatch[2] ?? workingDaysMatch[3],
    status: statusMatch[1],
    reason: statusMatch[2]?.trim() || 'Không có ghi chú',
  };
}

function parseLeaveRequestsMessage(lines: string[]): StructuredMessage | null {
  const headingIndex = lines.findIndex((line) => {
    const heading = line.match(/^\*\*(.+?)\*\*/)?.[1]?.trim() ?? '';
    return /^(?:(?:các|danh sách)\s+)?(?:\d+\s+)?đơn nghỉ(?=\s|$)/i.test(heading);
  });
  if (headingIndex < 0) return null;

  const headingMatch = lines[headingIndex].match(/^\*\*(.+?)\*\*(?:\s*\((\d+)\s*\/\s*(\d+)\))?/);
  if (!headingMatch) return null;

  const requestTitle = headingMatch[1].trim();
  const items: LeaveRequestView[] = [];
  const notes: string[] = [];
  for (const line of lines.slice(headingIndex + 1)) {
    if (/^\*\*.+\*\*/.test(line)) break;
    const request = parseLeaveRequestLine(line);
    if (request) {
      items.push(request);
    } else if (line.trim() && !/^\d+[.)]\s+/.test(line)) {
      notes.push(line.replace(/^[-*]\s+/, '').trim());
    }
  }

  const returnedCount = Number(headingMatch[2] ?? items.length);
  const totalCount = Number(headingMatch[3] ?? returnedCount);
  if (items.length === 0 && returnedCount > 0) return null;

  const precedingLines = lines.slice(0, headingIndex);
  const profileTitle = precedingLines[0]?.match(/^\*\*(.+?)\*\*$/)?.[1]?.trim();
  const profileRows = precedingLines.slice(profileTitle ? 1 : 0).flatMap((line) => {
    const row = line.match(/^[-*]\s+([^:：]+)\s*[:：]\s*(.*)$/);
    return row ? [{ label: row[1].trim(), value: row[2].trim() }] : [];
  });

  return {
    title: profileTitle || requestTitle,
    rows: profileRows,
    items: [],
    notes,
    leaveRequests: {
      title: requestTitle,
      returnedCount,
      totalCount: Math.max(returnedCount, totalCount),
      items,
    },
  };
}

function parseStructuredMessage(content: string): StructuredMessage | null {
  const leaveBalance = parseLeaveBalanceMessage(content);
  if (leaveBalance) return leaveBalance;

  const lines = content.trim().split(/\r?\n/).map((line) => line.trim()).filter(Boolean);
  if (lines.length === 0) return null;

  const leaveRequests = parseLeaveRequestsMessage(lines);
  if (leaveRequests) return leaveRequests;

  const titleMatch = lines[0].match(/^\*\*(.+?)\*\*(?:\s*[-–—:]\s*(.+))?$/)
    ?? lines[0].match(/^#{1,3}\s+(.+)$/);
  const title = titleMatch?.[1]?.trim()
    ?? (/^(?:[-*]\s+|\d+[.)]\s+)/.test(lines[0]) ? 'Kết quả tra cứu' : null);
  if (!title) return null;

  const cleanText = (value: string) => value.replace(/\*\*(.*?)\*\*/g, '$1').trim();
  const isStatistics = /^thống kê (?:nhân sự|đơn nghỉ|nhân viên|quản lý)/i.test(title);
  const contentLines = titleMatch
    ? [...(titleMatch[2] ? [titleMatch[2]] : []), ...lines.slice(1)]
    : lines;
  const rows: StructuredMessage['rows'] = [];
  const items: string[] = [];
  const notes: string[] = [];
  const stats: NonNullable<StructuredMessage['stats']> = [];

  for (let index = 0; index < contentLines.length; index += 1) {
    const sourceLine = contentLines[index];
    const itemMatch = sourceLine.match(/^(?:[-*]\s+|\d+[.)]\s+)(.+)$/);
    const line = (itemMatch?.[1] ?? sourceLine).trim();
    if (!line) continue;

    if (isStatistics) {
      const nextLine = contentLines[index + 1]?.trim();
      const nextValueMatch = nextLine?.match(/^\*\*(.+)\*\*$/);
      if (nextValueMatch && /^[\d]/.test(cleanText(nextValueMatch[1]))) {
        stats.push({ label: cleanText(line), value: cleanText(nextValueMatch[1]) });
        index += 1;
        continue;
      }

      const inlineStat = line.match(/^(.+?)\s*[:：]\s*(.+)$/);
      if (inlineStat) {
        stats.push({ label: cleanText(inlineStat[1]), value: cleanText(inlineStat[2]) });
        continue;
      }
    }

    const separatorIndex = line.search(/[:：]/);
    if (itemMatch && separatorIndex > 0) {
      const label = cleanText(line.slice(0, separatorIndex));
      const value = cleanText(line.slice(separatorIndex + 1));
      if (label && value) {
        rows.push({ label, value });
        continue;
      }
    }
    if (itemMatch) items.push(cleanText(line));
    else notes.push(cleanText(line));
  }

  if (stats.length > 0) return { title, rows, items, notes, stats };
  if (rows.length < 2 && items.length === 0) return null;
  return { title, rows, items, notes };
}

function normalizeEscapedMarkdown(content: string): string {
  return content.replace(/\\([*_])/g, '$1');
}

function getLeaveStatusClass(status: string): string {
  switch (status) {
    case 'Đang chờ duyệt': return 'is-pending';
    case 'Đã duyệt': return 'is-approved';
    case 'Đã từ chối': return 'is-rejected';
    case 'Đã hủy': return 'is-cancelled';
    default: return '';
  }
}

function AssistantMessage({ content }: { content: string }) {
  const displayContent = normalizeEscapedMarkdown(content);
  const structured = parseStructuredMessage(displayContent);
  if (!structured) return <div className="agent-chat-bubble">{displayContent}</div>;

  const stats = structured.stats ?? [];
  const employeeBreakdown = stats.filter((stat) => /^nhân viên có/i.test(stat.label));
  const orderBreakdown = stats.filter((stat) =>
    /^đơn\s+/i.test(stat.label) && !/^tổng số đơn$/i.test(stat.label));
  const headlineStats = stats.filter((stat) =>
    !/^nhân viên có/i.test(stat.label) &&
    !/^đơn\s+/i.test(stat.label));
  const totalOrders = Number(headlineStats.find((stat) => /^tổng số đơn$/i.test(stat.label))
    ?.value.match(/^[\d.,]+/)?.[0]?.replace(',', '.') ?? 0);
  const departmentRows = /số lượng nhân viên theo phòng ban/i.test(structured.title)
    ? structured.rows
    : [];
  const profileRows = departmentRows.length > 0 ? [] : structured.rows;

  return (
    <section className="agent-chat-bubble agent-chat-result-card" role="group" aria-label={structured.title}>
      <header className="agent-result-card-heading">
        <strong>{structured.title}</strong>
        {structured.leaveRequests && (
          <span className="agent-result-card-count">
            {structured.leaveRequests.returnedCount}/{structured.leaveRequests.totalCount} đơn
          </span>
        )}
      </header>
      {headlineStats.length > 0 && (
        <dl className="agent-result-card-stats">
          {headlineStats.map((stat, index) => {
            const value = splitStatValue(stat.value);
            return (
              <div
                className={'agent-result-card-stat' + (index === 0 ? ' is-primary' : '')}
                key={stat.label + '-' + index}
              >
                <dt>{stat.label}</dt>
                <dd>
                  <strong>{value.amount}</strong>
                  {value.context && <small>{value.context}</small>}
                </dd>
              </div>
            );
          })}
        </dl>
      )}
      {orderBreakdown.length > 0 && (
        <section className="agent-result-card-breakdown" aria-label="Đơn theo trạng thái">
          <h4>Đơn theo trạng thái</h4>
          <dl>
            {orderBreakdown.map((stat, index) => {
              const value = splitStatValue(stat.value);
              const label = stat.label.replace(/^Đơn\s*/i, '');
              const amount = Number(value.amount.replace(',', '.')) || 0;
              const ratio = totalOrders > 0 ? Math.min(100, (amount / totalOrders) * 100) : 0;
              return (
                <div className="agent-result-card-breakdown-row is-with-bar" key={stat.label + '-' + index}>
                  <div className="agent-result-card-breakdown-line">
                    <dt>{label}</dt>
                    <dd>
                      <strong>{value.amount}</strong>
                      {value.context && <small>{value.context}</small>}
                    </dd>
                  </div>
                  {totalOrders > 0 && (
                    <div className="agent-result-card-progress" aria-hidden="true">
                      <span style={{ width: ratio + '%' }} />
                    </div>
                  )}
                </div>
              );
            })}
          </dl>
        </section>
      )}
      {employeeBreakdown.length > 0 && (
        <section className="agent-result-card-breakdown" aria-label="Nhân viên theo trạng thái">
          <h4>Nhân viên theo trạng thái</h4>
          <dl>
            {employeeBreakdown.map((stat, index) => {
              const value = splitStatValue(stat.value);
              const label = stat.label.replace(/^Nhân viên có\s*/i, '').replace(/\s*\(không trùng\)/i, '');
              return (
                <div className="agent-result-card-breakdown-row" key={stat.label + '-' + index}>
                  <dt>{label}</dt>
                  <dd>
                    <strong>{value.amount}</strong>
                    {value.context && <small>{value.context}</small>}
                  </dd>
                </div>
              );
            })}
          </dl>
        </section>
      )}
      {profileRows.length > 0 && (
        <dl className="agent-result-card-rows">
          {profileRows.map((row, index) => (
            <div className="agent-result-card-row" key={row.label + '-' + index}>
              <dt>{row.label}</dt>
              <dd>{row.value}</dd>
            </div>
          ))}
        </dl>
      )}
      {departmentRows.length > 0 && (
        <section className="agent-result-departments" aria-label="Nhân viên theo phòng ban">
          {departmentRows.map((row, index) => {
            const value = splitStatValue(row.value);
            return (
              <div className="agent-result-department" key={row.label + '-' + index}>
                <strong>{value.amount}</strong>
                <span>{row.label}</span>
                {value.context && <small>{value.context}</small>}
              </div>
            );
          })}
        </section>
      )}
      {structured.leaveRequests && (
        <section className="agent-result-requests" aria-label={structured.leaveRequests.title}>
          {structured.leaveRequests.title !== structured.title && (
            <div className="agent-result-requests-heading">
              <h4>{structured.leaveRequests.title}</h4>
            </div>
          )}
          {structured.leaveRequests.items.length > 0 ? (
            <ol className="agent-result-request-list">
              {structured.leaveRequests.items.map((request, index) => (
                <li className="agent-result-request" key={request.requestId ?? `${request.period}-${index}`}>
                  <div className="agent-result-request-top">
                    <strong>{index + 1}. {request.leaveType}</strong>
                    <span className={'agent-result-status ' + getLeaveStatusClass(request.status)}>
                      {request.status}
                    </span>
                  </div>
                  <div className="agent-result-request-meta">
                    <span>{request.period}</span>
                    <span>{request.workingDays} ngày làm việc</span>
                  </div>
                  {request.requestId && (
                    <div className="agent-result-request-id">
                      <span>Mã đơn nghỉ</span>
                      <code>{request.requestId}</code>
                    </div>
                  )}
                  <p><span>Lý do:</span> {request.reason}</p>
                </li>
              ))}
            </ol>
          ) : (
            <p className="agent-result-requests-empty">Không tìm thấy đơn nghỉ phù hợp.</p>
          )}
        </section>
      )}
      {structured.table && (
        <div className="agent-result-card-table-wrap">
          <table className="agent-result-card-table" aria-label={structured.table.ariaLabel}>
            <thead>
              <tr>
                {structured.table.headers.map((header) => <th scope="col" key={header}>{header}</th>)}
              </tr>
            </thead>
            <tbody>
              {structured.table.rows.map((row, index) => (
                <tr key={row[0] + '-' + index}>
                  <th scope="row">{row[0]}</th>
                  {row.slice(1).map((value, valueIndex) => <td key={valueIndex}>{value}</td>)}
                </tr>
              ))}
            </tbody>
          </table>
        </div>
      )}
      {structured.items.length > 0 && (
        <ul className="agent-result-card-items">
          {structured.items.map((item, index) => <li key={index}>{item}</li>)}
        </ul>
      )}
      {structured.notes.length > 0 && (
        <div className="agent-result-card-notes">
          {structured.notes.map((note, index) => <p key={index}>{note}</p>)}
        </div>
      )}
    </section>
  );
}

export function AgentChatWidget() {
  const [isOpen, setIsOpen] = useState(false);
  const [draft, setDraft] = useState('');
  const [entries, setEntries] = useState<ChatEntry[]>([]);
  const [isSending, setIsSending] = useState(false);
  const [actingEntryId, setActingEntryId] = useState<string | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [hasUnread, setHasUnread] = useState(false);
  const sessionRef = useRef<AgentSession | null>(null);
  const isOpenRef = useRef(isOpen);
  const transcriptRef = useRef<HTMLDivElement | null>(null);
  const inputRef = useRef<HTMLTextAreaElement | null>(null);

  useEffect(() => {
    isOpenRef.current = isOpen;
    if (isOpen) {
      setHasUnread(false);
      inputRef.current?.focus();
    }
  }, [isOpen]);

  useEffect(() => {
    transcriptRef.current?.scrollTo?.({
      top: transcriptRef.current.scrollHeight,
      behavior: 'smooth',
    });
  }, [entries, isSending, isOpen]);

  useEffect(() => {
    const clearAgentSession = () => {
      sessionRef.current = null;
    };
    window.addEventListener('auth:session-expired', clearAgentSession);
    return () => window.removeEventListener('auth:session-expired', clearAgentSession);
  }, []);


  async function getAgentToken(): Promise<string> {
    const current = sessionRef.current;
    if (current && new Date(current.expiresAtUtc).getTime() > Date.now() + 30000) {
      return current.agentToken;
    }

    sessionRef.current = null;
    const session = await createAgentSession();
    sessionRef.current = {
      agentToken: session.agentToken,
      expiresAtUtc: session.expiresAtUtc,
    };
    return session.agentToken;
  }

  async function submitMessage(value: string) {
    const content = value.trim();
    if (!content || isSending || content.length > 2000) return;

    const userEntry: ChatEntry = { id: createEntryId(), role: 'user', content };
    const conversation = [...entries, userEntry];
    setEntries(conversation);
    setDraft('');
    setErrorMessage(null);
    setIsSending(true);

    try {
      const agentToken = await getAgentToken();
      const requestMessages: AgentChatMessage[] = conversation
        .slice(-20)
        .map(({ role, content: messageContent }) => ({ role, content: messageContent }));
      const response = await sendAgentChat(agentToken, requestMessages);
      const assistantEntry: ChatEntry = {
        id: createEntryId(),
        role: 'assistant',
        content: response.text,
        pendingAction: response.status === 'awaiting_confirmation'
          ? response.pendingAction ?? undefined
          : undefined,
        actionState: response.status === 'awaiting_confirmation' && response.pendingAction
          ? 'pending'
          : undefined,
      };
      setEntries((current) => [...current, assistantEntry]);
      if (!isOpenRef.current) setHasUnread(true);
    } catch (error) {
      setErrorMessage(error instanceof Error ? error.message : 'Không thể kết nối trợ lý.');
    } finally {
      setIsSending(false);
    }
  }

  async function handleSubmit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    await submitMessage(draft);
  }

  function handleInputKeyDown(event: KeyboardEvent<HTMLTextAreaElement>) {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      void submitMessage(draft);
    }
  }

  async function handleConfirm(entry: ChatEntry) {
    if (!entry.pendingAction || !isSupportedPendingAction(entry.pendingAction) ||
        entry.actionState !== 'pending' || actingEntryId) return;
    setActingEntryId(entry.id);
    setErrorMessage(null);
    setEntries((current) => current.map((item) =>
      item.id === entry.id ? { ...item, actionState: 'processing' } : item));

    let confirmed = false;
    try {
      const agentToken = await getAgentToken();
      await confirmAgentAction(agentToken, entry.pendingAction.id);
      confirmed = true;
      await executeAgentAction(agentToken, entry.pendingAction.id);
      const resultText = getActionSuccessMessage(entry.pendingAction);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: 'succeeded' as const, actionConfirmed: true, actionResult: resultText }
        : item));
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Không thể thực hiện đề xuất.';
      const outcomeUnknown = isUnknownActionOutcome(error);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? {
            ...item,
            actionState: outcomeUnknown ? 'unknown' : 'failed',
            actionConfirmed: confirmed,
          }
        : item));
      setErrorMessage(outcomeUnknown
        ? message + ' Kết quả chưa xác định; hãy đối soát lại chính đề xuất này.'
        : message);
    } finally {
      setActingEntryId(null);
    }
  }

  async function handleRetry(entry: ChatEntry) {
    if (!entry.pendingAction || !isSupportedPendingAction(entry.pendingAction) ||
        entry.actionState !== 'unknown' || actingEntryId) return;
    setActingEntryId(entry.id);
    setErrorMessage(null);
    setEntries((current) => current.map((item) =>
      item.id === entry.id ? { ...item, actionState: 'processing' } : item));

    let confirmed = entry.actionConfirmed === true;
    try {
      const agentToken = await getAgentToken();
      // Nếu lần xác nhận trước bị timeout, HR có thể đã ghi nhận Confirmed.
      // Endpoint confirm idempotent nên gọi lại chỉ xác nhận cùng action, không tạo action mới.
      if (!confirmed) {
        await confirmAgentAction(agentToken, entry.pendingAction.id);
        confirmed = true;
      }
      await executeAgentAction(agentToken, entry.pendingAction.id);
      const resultText = getActionSuccessMessage(entry.pendingAction, true);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: 'succeeded' as const, actionConfirmed: true, actionResult: resultText }
        : item));
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Chưa thể xác minh kết quả thực hiện.';
      const outcomeUnknown = isUnknownActionOutcome(error);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? {
            ...item,
            actionState: outcomeUnknown ? 'unknown' as const : 'failed' as const,
            actionConfirmed: confirmed,
          }
        : item));
      setErrorMessage(outcomeUnknown
        ? message + ' Có thể thử đối soát lại bằng chính đề xuất này; không tạo đề xuất mới.'
        : message);
    } finally {
      setActingEntryId(null);
    }
  }

  async function handleCancel(entry: ChatEntry) {
    if (!entry.pendingAction || entry.actionState !== 'pending' || actingEntryId) return;
    setActingEntryId(entry.id);
    setErrorMessage(null);
    try {
      const agentToken = await getAgentToken();
      await cancelAgentAction(agentToken, entry.pendingAction.id);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: 'cancelled' }
        : item));
    } catch (error) {
      setErrorMessage(error instanceof Error ? error.message : 'Không thể hủy đề xuất.');
    } finally {
      setActingEntryId(null);
    }
  }

  return (
    <div className="agent-chat-widget">
      {isOpen && (
        <section className="agent-chat-panel" role="dialog" aria-label="Trợ lý nhân sự">
          <header className="agent-chat-header">
            <div className="agent-chat-brand">
              <div className="agent-chat-brand-icon"><Bot size={20} /></div>
              <div>
                <strong>Trợ lý nhân sự</strong>
                <span><i /> Sẵn sàng hỗ trợ</span>
              </div>
            </div>
            <button
              className="agent-chat-header-button"
              type="button"
              aria-label="Thu nhỏ khung chat"
              onClick={() => setIsOpen(false)}
            >
              <ChevronDown size={19} />
            </button>
          </header>

          <div className="agent-chat-intro">
            <div className="agent-chat-intro-icon"><Sparkles size={16} /></div>
            <div>
              <strong>Xin chào, tôi có thể hỗ trợ gì?</strong>
              <p>Tra cứu số dư phép và chuẩn bị đơn nghỉ. Đơn chỉ được gửi sau khi bạn xác nhận.</p>
            </div>
          </div>

          {DEMO_MODE ? (
            <div className="agent-chat-demo-notice" role="status">
              <strong>Trợ lý chưa được bật</strong>
              <p>Ứng dụng đang ở chế độ Demo. Đặt <code>VITE_DEMO_MODE=false</code>, sau đó khởi động lại hoặc build lại frontend để kết nối Agent API.</p>
            </div>
          ) : (
          <>
          <div className="agent-chat-transcript" ref={transcriptRef} aria-live="polite">
            {entries.length === 0 && (
              <div className="agent-chat-suggestions">
                <button type="button" onClick={() => void submitMessage('Kiểm tra số dư phép năm nay của tôi')}>
                  <CalendarDays size={15} /> Kiểm tra số dư phép
                </button>
                <button type="button" onClick={() => void submitMessage('Hướng dẫn tôi tạo đơn nghỉ phép')}>
                  <MessageCircle size={15} /> Tạo đơn nghỉ phép
                </button>
              </div>
            )}

            {entries.map((entry) => (
              <article className={'agent-chat-message agent-chat-message-' + entry.role} key={entry.id}>
                {entry.role === 'assistant' && <div className="agent-chat-avatar"><Bot size={15} /></div>}
                <div className="agent-chat-message-content">
                  {entry.role === 'assistant'
                    ? <AssistantMessage content={entry.content} />
                    : <div className="agent-chat-bubble">{entry.content}</div>}
                  {entry.pendingAction && (
                    <section
                      className="agent-action-card agent-chat-result-card"
                      role="group"
                      aria-label={getActionTitle(entry.pendingAction)}
                    >
                      <header className="agent-action-card-title agent-result-card-heading">
                        <CalendarDays size={16} />
                        <strong>{getActionTitle(entry.pendingAction)}</strong>
                      </header>
                      <dl className="agent-result-card-rows">
                        {parseActionSummary(entry.pendingAction.summary, entry.pendingAction).map((row, index) => (
                          <div className="agent-result-card-row" key={row.label + '-' + index}>
                            <dt>{row.label}</dt>
                            <dd>{row.value}</dd>
                          </div>
                        ))}
                      </dl>
                      <small className="agent-action-expiry">Đề xuất hết hạn lúc {formatExpiry(entry.pendingAction.expiresAtUtc)}</small>
                      {entry.actionState === 'pending' && (
                        <div className="agent-action-buttons">
                          <button
                            type="button"
                            className="agent-action-confirm"
                            disabled={actingEntryId !== null || !isSupportedPendingAction(entry.pendingAction)}
                            onClick={() => void handleConfirm(entry)}
                          >
                            <Check size={15} /> {getActionConfirmLabel(entry.pendingAction)}
                          </button>
                          <button
                            type="button"
                            className="agent-action-cancel"
                            disabled={actingEntryId !== null}
                            onClick={() => void handleCancel(entry)}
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
                              onClick={() => void handleRetry(entry)}
                            >
                              <Check size={15} /> Thử đối soát lại
                            </button>
                          </div>
                        </>
                      )}
                    </section>
                  )}
                </div>
              </article>
            ))}

            {isSending && (
              <div className="agent-chat-typing" role="status">
                <span /><span /><span /> Đang xử lý yêu cầu
              </div>
            )}
          </div>

          {errorMessage && <div className="agent-chat-error" role="alert">{errorMessage}</div>}

          <form className="agent-chat-compose" onSubmit={handleSubmit}>
            <textarea
              ref={inputRef}
              aria-label="Tin nhắn cho trợ lý"
              placeholder="Nhập câu hỏi hoặc yêu cầu..."
              value={draft}
              maxLength={2000}
              rows={2}
              disabled={isSending || actingEntryId !== null}
              onChange={(event) => setDraft(event.target.value)}
              onKeyDown={handleInputKeyDown}
            />
            <div className="agent-chat-compose-footer">
              <span>Enter để gửi · Shift + Enter xuống dòng</span>
              <button
                type="submit"
                aria-label="Gửi tin nhắn"
                disabled={!draft.trim() || draft.length > 2000 || isSending || actingEntryId !== null}
              >
                {isSending ? <LoaderCircle size={17} className="agent-chat-spin" /> : <Send size={17} />}
              </button>
            </div>
          </form>
          </>
          )}
        </section>
      )}

      <button
        type="button"
        className={'agent-chat-launcher' + (isOpen ? ' is-open' : '')}
        aria-label={isOpen ? 'Đóng trợ lý' : 'Mở trợ lý'}
        aria-expanded={isOpen}
        onClick={() => setIsOpen((current) => !current)}
      >
        {isOpen ? <X size={23} /> : <MessageCircle size={24} />}
        {!isOpen && hasUnread && <span className="agent-chat-unread-dot" />}
      </button>
    </div>
  );
}
