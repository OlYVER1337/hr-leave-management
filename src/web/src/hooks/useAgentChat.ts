import { useEffect, useRef, useState, type FormEvent, type KeyboardEvent } from 'react';
import {
  cancelAgentAction,
  confirmAgentAction,
  createAgentSession,
  executeAgentAction,
  sendAgentChat,
  type AgentChatMessage,
  type AgentPendingAction,
} from '../services/agentService';
import { AGENT_CHAT_TRANSCRIPT_STORAGE_KEY } from '../services/config';

export type AgentActionState =
  | 'pending'
  | 'processing'
  | 'succeeded'
  | 'cancelled'
  | 'failed'
  | 'unknown';

export type AgentChatEntry = {
  id: string;
  role: 'user' | 'assistant';
  content: string;
  pendingAction?: AgentPendingAction;
  actionState?: AgentActionState;
  actionConfirmed?: boolean;
  actionResult?: string;
};

type AgentSession = {
  agentToken: string;
  expiresAtUtc: string;
};

function createEntryId(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto
    ? crypto.randomUUID()
    : String(Date.now()) + '-' + Math.random().toString(36).slice(2);
}

function loadAgentTranscript(): AgentChatEntry[] {
  try {
    const raw = sessionStorage.getItem(AGENT_CHAT_TRANSCRIPT_STORAGE_KEY);
    if (!raw) return [];
    const parsed = JSON.parse(raw) as unknown;
    if (!Array.isArray(parsed)) return [];
    return parsed
      .filter((entry): entry is AgentChatEntry =>
        typeof entry === 'object' &&
        entry !== null &&
        ('role' in entry) &&
        (entry.role === 'user' || entry.role === 'assistant') &&
        'content' in entry &&
        typeof entry.content === 'string')
      .slice(-20);
  } catch {
    return [];
  }
}

export function isSupportedPendingAction(action: AgentPendingAction): boolean {
  if (action.actionType === 'LEAVE_DECISION')
    return action.decision === 'approve' || action.decision === 'reject';
  return action.actionType === 'LEAVE_CREATE' || action.actionType === 'LEAVE_CANCEL';
}

export function isUnknownActionOutcome(error: unknown): boolean {
  return typeof error === 'object' &&
    error !== null &&
    'outcomeUnknown' in error &&
    error.outcomeUnknown === true;
}

export function getAgentActionSuccessMessage(action: AgentPendingAction, verified = false): string {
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

export function useAgentChat() {
  const [isOpen, setIsOpen] = useState(false);
  const [draft, setDraft] = useState('');
  const [entries, setEntries] = useState<AgentChatEntry[]>(loadAgentTranscript);
  const [isSending, setIsSending] = useState(false);
  const [actingEntryId, setActingEntryId] = useState<string | null>(null);
  const [errorMessage, setErrorMessage] = useState<string | null>(null);
  const [retryDraft, setRetryDraft] = useState<string | null>(null);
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
    try {
      sessionStorage.setItem(
        AGENT_CHAT_TRANSCRIPT_STORAGE_KEY,
        JSON.stringify(entries.slice(-20)),
      );
    } catch {
      // Keep the current chat usable if browser storage is unavailable.
    }
  }, [entries]);

  useEffect(() => {
    const clearAgentSession = () => {
      sessionRef.current = null;
      setEntries([]);
    };
    window.addEventListener('auth:session-expired', clearAgentSession);
    return () => window.removeEventListener('auth:session-expired', clearAgentSession);
  }, []);

  async function getAgentToken(): Promise<string> {
    const current = sessionRef.current;
    if (current && new Date(current.expiresAtUtc).getTime() > Date.now() + 30000)
      return current.agentToken;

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

    const userEntry: AgentChatEntry = { id: createEntryId(), role: 'user', content };
    const conversation = [...entries, userEntry];
    setEntries(conversation);
    setDraft('');
    setErrorMessage(null);
    setRetryDraft(null);
    setIsSending(true);

    try {
      const agentToken = await getAgentToken();
      const requestMessages: AgentChatMessage[] = conversation
        .slice(-20)
        .map(({ role, content: messageContent }) => ({ role, content: messageContent }));
      const response = await sendAgentChat(agentToken, requestMessages);
      const assistantEntry: AgentChatEntry = {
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
      const message = error instanceof Error ? error.message : 'Không thể kết nối trợ lý.';
      setRetryDraft(content);
      setErrorMessage(message);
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

  async function handleConfirm(entry: AgentChatEntry) {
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
      const resultText = getAgentActionSuccessMessage(entry.pendingAction);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: 'succeeded', actionConfirmed: true, actionResult: resultText }
        : item));
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Không thể thực hiện đề xuất.';
      const outcomeUnknown = isUnknownActionOutcome(error);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: outcomeUnknown ? 'unknown' : 'failed', actionConfirmed: confirmed }
        : item));
      setErrorMessage(outcomeUnknown
        ? message + ' Kết quả chưa xác định; hãy đối soát lại chính đề xuất này.'
        : message);
    } finally {
      setActingEntryId(null);
    }
  }

  async function handleRetry(entry: AgentChatEntry) {
    if (!entry.pendingAction || !isSupportedPendingAction(entry.pendingAction) ||
        entry.actionState !== 'unknown' || actingEntryId) return;
    setActingEntryId(entry.id);
    setErrorMessage(null);
    setEntries((current) => current.map((item) =>
      item.id === entry.id ? { ...item, actionState: 'processing' } : item));

    let confirmed = entry.actionConfirmed === true;
    try {
      const agentToken = await getAgentToken();
      if (!confirmed) {
        await confirmAgentAction(agentToken, entry.pendingAction.id);
        confirmed = true;
      }
      await executeAgentAction(agentToken, entry.pendingAction.id);
      const resultText = getAgentActionSuccessMessage(entry.pendingAction, true);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: 'succeeded', actionConfirmed: true, actionResult: resultText }
        : item));
    } catch (error) {
      const message = error instanceof Error ? error.message : 'Chưa thể xác minh kết quả thực hiện.';
      const outcomeUnknown = isUnknownActionOutcome(error);
      setEntries((current) => current.map((item) => item.id === entry.id
        ? { ...item, actionState: outcomeUnknown ? 'unknown' : 'failed', actionConfirmed: confirmed }
        : item));
      setErrorMessage(outcomeUnknown
        ? message + ' Có thể thử đối soát lại bằng chính đề xuất này; không tạo đề xuất mới.'
        : message);
    } finally {
      setActingEntryId(null);
    }
  }

  async function handleCancel(entry: AgentChatEntry) {
    if (!entry.pendingAction || entry.actionState !== 'pending' || actingEntryId) return;
    setActingEntryId(entry.id);
    setErrorMessage(null);
    try {
      const agentToken = await getAgentToken();
      await cancelAgentAction(agentToken, entry.pendingAction.id);
      setEntries((current) => current.map((item) =>
        item.id === entry.id ? { ...item, actionState: 'cancelled' } : item));
    } catch (error) {
      setErrorMessage(error instanceof Error ? error.message : 'Không thể hủy đề xuất.');
    } finally {
      setActingEntryId(null);
    }
  }

  async function resendLastMessage() {
    if (!retryDraft || isSending || actingEntryId) return;
    setIsSending(true);
    setErrorMessage(null);

    try {
      const agentToken = await getAgentToken();
      const requestMessages: AgentChatMessage[] = entries
        .slice(-20)
        .map(({ role, content: messageContent }) => ({ role, content: messageContent }));
      const response = await sendAgentChat(agentToken, requestMessages);
      const assistantEntry: AgentChatEntry = {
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
      setRetryDraft(null);
      if (!isOpenRef.current) setHasUnread(true);
    } catch (error) {
      setErrorMessage(error instanceof Error ? error.message : 'Không thể kết nối trợ lý.');
    } finally {
      setIsSending(false);
    }
  }

  async function retryLastMessage() {
    if (!retryDraft || isSending || actingEntryId) return;
    await resendLastMessage();
  }

  return {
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
  };
}
