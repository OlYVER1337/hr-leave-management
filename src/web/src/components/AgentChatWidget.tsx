import {
  Bot, CalendarDays, ChevronDown, LoaderCircle, MessageCircle,
  Send, Sparkles, X,
} from 'lucide-react';
import { useAgentChat } from '../hooks/useAgentChat';
import { AgentActionCard } from './AgentActionCard';
import { DEMO_MODE } from '../services/config';
import './AgentChatWidget.css';

type LeaveRequestView = {
  leaveType: string;
  requestId: string | null;
  period: string;
  workingDays: string;
  status: string;
  reason: string;
};

type EmployeeView = {
  code: string;
  name: string;
  email: string;
  role: string;
  hireDate: string;
  status: string;
  department: string;
  manager: string;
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
  employees?: {
    returnedCount: number;
    totalCount: number;
    items: EmployeeView[];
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

function parseEmployeeField(segment: string): { label: string; value: string } | null {
  const match = segment.trim().match(/^([^:：]+)\s*[:：]\s*(.+)$/);
  if (!match) return null;
  return {
    label: match[1].replace(/^\*\*|\*\*$/g, '').trim(),
    value: match[2].replace(/^\*\*|\*\*$/g, '').trim(),
  };
}

const EMPLOYEE_FIELD_LABELS =
  'Mã nhân viên|Mã NV|Mã|Họ và tên|Họ tên|Tên|Email|Vai trò|Ngày vào làm|Trạng thái|Phòng ban|Quản lý trực tiếp';

function splitEmployeeSegments(text: string): string[] {
  let body = text.replace(/\*\*/g, '').trim();
  const segments: string[] = [];

  const leadingCode = body.match(
    new RegExp(`^([A-Za-z]+\\d+[A-Za-z0-9]*)\\s*[-–—:]\\s+(?=(?:${EMPLOYEE_FIELD_LABELS})\\s*:)`, 'i'),
  );
  if (leadingCode) {
    segments.push(`Mã nhân viên: ${leadingCode[1]}`);
    body = body.slice(leadingCode[0].length);
  }

  const nameWithCode = body.match(/^([^:|]+?)\s*\(\s*(?:Mã nhân viên|Mã NV|Mã)\s*:\s*([^)]+)\)\s*(?:[|,;-]\s*)?(.*)$/i);
  if (nameWithCode) {
    segments.push(`Họ tên: ${nameWithCode[1].trim()}`, `Mã nhân viên: ${nameWithCode[2].trim()}`);
    body = nameWithCode[3];
  }

  const splitter = new RegExp(`\\s*(?:\\||[-–—,;])\\s+(?=(?:${EMPLOYEE_FIELD_LABELS})\\s*:)`, 'i');
  segments.push(...body.split(splitter).filter((segment) => segment.trim()));
  return segments;
}

function parseManagedEmployeesMessage(lines: string[]): StructuredMessage | null {
  const titleIndex = lines.findIndex((line) =>
    /^#*\s*\*\*Danh sách nhân viên|^#*\s*Danh sách nhân viên/i.test(line));
  if (titleIndex < 0) return null;

  const title = lines[titleIndex]
    .replace(/^#*\s*/, '')
    .replace(/\*\*(.*?)\*\*/g, '$1')
    .replace(/Hiển thị\s*\d+\s*\/\s*\d+\s*nhân viên/i, '')
    .replace(/[\s:]+$/, '')
    .trim();

  const countLine = lines.find((line) =>
    /(?:Số nhân viên trả về\s*:?|Hiển thị)\s*\d+\s*\/\s*\d+/i.test(line));
  const countMatch = countLine?.match(/(?:Số nhân viên trả về\s*:?|Hiển thị)\s*(\d+)\s*\/\s*(\d+)/i);
  const returnedCount = Number(countMatch?.[1] ?? 0);
  const totalCount = Number(countMatch?.[2] ?? returnedCount);

  const employees: EmployeeView[] = [];
  let current: EmployeeView | null = null;
  for (const line of lines.slice(titleIndex + 1)) {
    if (/^\*\*Số nhân viên trả về\s*:/i.test(line)) continue;
    const bulletMatch = line.match(/^(?:[-*•]|\d+[.)])\s+(.+)$/);
    const bareEmployeeLine = !bulletMatch &&
      new RegExp(`^[A-Za-z]+\\d+\\S*\\s*[-–—:]\\s+(?:${EMPLOYEE_FIELD_LABELS})\\s*:`, 'i').test(line);
    const itemText = bulletMatch?.[1] ?? (bareEmployeeLine ? line : null);
    if (!itemText) continue;

    const segments = splitEmployeeSegments(itemText);
    const fields = segments
      .map(parseEmployeeField)
      .filter((field): field is { label: string; value: string } => field !== null);

    if (fields.length === 0) continue;
    const codeField = fields.find((field) =>
      /mã\s*(nhân viên)?|code/i.test(field.label));
    const nameField = fields.find((field) =>
      /họ\s*(và tên|tên)|tên|name/i.test(field.label));

    if (codeField || nameField) {
      if (current &&
          (fields.length === 1 || (codeField && current.code !== '')) &&
          !nameField) {
        for (const field of fields) {
          if (/họ\s*(và tên|tên)|tên|name/i.test(field.label)) current.name = field.value;
          if (/email/i.test(field.label)) current.email = field.value;
          if (/vai trò|role/i.test(field.label)) current.role = field.value;
          if (/ngày vào làm|hire/i.test(field.label)) current.hireDate = field.value;
          if (/trạng thái|status/i.test(field.label)) current.status = field.value;
          if (/phòng ban|department/i.test(field.label)) current.department = field.value;
          if (/quản lý trực tiếp|manager/i.test(field.label)) current.manager = field.value;
        }
        continue;
      }

      const record: EmployeeView = {
        code: '',
        name: '',
        email: '',
        role: '',
        hireDate: '',
        status: '',
        department: '',
        manager: '',
      };
      for (const field of fields) {
        if (/mã\s*(nhân viên)?|code/i.test(field.label)) record.code = field.value;
        if (/họ\s*(và tên|tên)|tên|name/i.test(field.label)) record.name = field.value;
        if (/email/i.test(field.label)) record.email = field.value;
        if (/vai trò|role/i.test(field.label)) record.role = field.value;
        if (/ngày vào làm|hire/i.test(field.label)) record.hireDate = field.value;
        if (/trạng thái|status/i.test(field.label)) record.status = field.value;
        if (/phòng ban|department/i.test(field.label)) record.department = field.value;
        if (/quản lý trực tiếp|manager/i.test(field.label)) record.manager = field.value;
      }
      if (record.code || record.name) {
        employees.push(record);
        current = record;
      }
    }
  }

  if (employees.length === 0) return null;
  return {
    title,
    rows: [],
    items: [],
    notes: [],
    employees: {
      returnedCount: returnedCount || employees.length,
      totalCount: totalCount || employees.length,
      items: employees,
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

  const managedEmployees = parseManagedEmployeesMessage(lines);
  if (managedEmployees) return managedEmployees;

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
      {structured.employees && (
        <section className="agent-result-employees" aria-label="Danh sách nhân viên">
          <div className="agent-result-employees-heading">
            <strong>
              Hiển thị {structured.employees.returnedCount}/{structured.employees.totalCount} nhân viên
            </strong>
          </div>
          <div className="agent-result-employee-list">
            {structured.employees.items.map((employee, index) => (
              <article className="agent-result-employee" key={employee.code || employee.name || index}>
                <header>
                  <div className="agent-result-employee-avatar">
                    {(employee.name || employee.code || '?').charAt(0).toUpperCase()}
                  </div>
                  <div>
                    <strong>{employee.name || 'Chưa có tên'}</strong>
                    {employee.code && <span>{employee.code}</span>}
                  </div>
                  {employee.status && (
                    <span className={'agent-result-employee-status ' + (employee.status === 'Đang hoạt động' ? 'is-active' : '')}>
                      {employee.status}
                    </span>
                  )}
                </header>
                <dl>
                  {employee.email && <div><dt>Email</dt><dd>{employee.email}</dd></div>}
                  {employee.role && <div><dt>Vai trò</dt><dd>{employee.role}</dd></div>}
                  {employee.department && <div><dt>Phòng ban</dt><dd>{employee.department}</dd></div>}
                  {employee.manager && <div><dt>Quản lý trực tiếp</dt><dd>{employee.manager}</dd></div>}
                  {employee.hireDate && <div><dt>Ngày vào làm</dt><dd>{employee.hireDate}</dd></div>}
                </dl>
              </article>
            ))}
          </div>
          {structured.employees.returnedCount < structured.employees.totalCount && (
            <p className="agent-result-employee-more">
              Danh sách còn nhiều nhân viên. Hãy thêm tên/mã, vai trò, phòng ban hoặc trạng thái để lọc bớt.
            </p>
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
  const {
    isOpen,
    setIsOpen,
    draft,
    setDraft,
    entries,
    isSending,
    actingEntryId,
    errorMessage,
    retryLastMessage,
    hasUnread,
    transcriptRef,
    inputRef,
    submitMessage,
    handleSubmit,
    handleInputKeyDown,
    handleConfirm,
    handleRetry,
    handleCancel,
  } = useAgentChat();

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
                    <AgentActionCard
                      entry={entry}
                      actingEntryId={actingEntryId}
                      onConfirm={(item) => void handleConfirm(item)}
                      onRetry={(item) => void handleRetry(item)}
                      onCancel={(item) => void handleCancel(item)}
                    />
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

          {errorMessage && (
            <div className="agent-chat-error" role="alert">
              <span>{errorMessage}</span>
              <button type="button" onClick={() => void retryLastMessage()}>
                Thử lại
              </button>
            </div>
          )}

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
