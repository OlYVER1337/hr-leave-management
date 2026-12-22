import axios from 'axios';
import { getApiErrorMessage, hrApi } from './apiClient';
import { AGENT_API_BASE_URL, HR_API_BASE_URL } from './config';

export interface AgentSessionResponse {
  agentToken: string;
  sid: string;
  expiresAtUtc: string;
}

export interface AgentChatMessage {
  role: 'user' | 'assistant';
  content: string;
}

export interface AgentPendingAction {
  id: string;
  summary: string;
  expiresAtUtc: string;
  status: string;
  actionType: 'LEAVE_CREATE' | 'LEAVE_CANCEL' | 'LEAVE_DECISION';
  decision?: 'approve' | 'reject';
}

export interface AgentChatResponse {
  status: 'completed' | 'awaiting_confirmation';
  text: string;
  pendingAction?: AgentPendingAction | null;
}

export interface AgentExecuteResponse {
  actionId: string;
  leaveRequestId: string | null;
  status: string;
}

export class AgentActionExecutionError extends Error {
  constructor(
    message: string,
    readonly code: string,
    readonly outcomeUnknown: boolean,
  ) {
    super(message);
    this.name = 'AgentActionExecutionError';
  }
}

function toAgentActionError(error: unknown): AgentActionExecutionError {
  if (axios.isAxiosError(error)) {
    const data = error.response?.data as { title?: string } | undefined;
    const code = typeof data?.title === 'string' ? data.title : 'agent_action_request_failed';
    const status = error.response?.status;
    const outcomeUnknown = !error.response ||
      status === 408 ||
      status === 429 ||
      (status !== undefined && status >= 500) ||
      code === 'leave_result_unknown' ||
      code === 'action_result_unavailable';
    return new AgentActionExecutionError(getApiErrorMessage(error), code, outcomeUnknown);
  }

  return new AgentActionExecutionError(
    error instanceof Error ? error.message : 'Không thể xác minh kết quả đề xuất.',
    'agent_action_request_failed',
    false,
  );
}

const agentApi = axios.create({
  baseURL: AGENT_API_BASE_URL,
  timeout: 180000,
});

function createCorrelationId(): string {
  return typeof crypto !== 'undefined' && 'randomUUID' in crypto
    ? crypto.randomUUID()
    : String(Date.now()) + '-' + Math.random().toString(36).slice(2);
}

const agentHrApi = axios.create({
  baseURL: HR_API_BASE_URL,
  timeout: 12000,
  withCredentials: true,
});

function withAgentAuthorization(agentToken: string) {
  return {
    headers: {
      Authorization: 'Bearer ' + agentToken,
      'X-Correlation-ID': createCorrelationId(),
    },
  };
}

function rethrowApiError(error: unknown): never {
  throw new Error(getApiErrorMessage(error));
}

export async function createAgentSession(): Promise<AgentSessionResponse> {
  try {
    // hrApi tự gắn access token người dùng và xử lý refresh token như các API HR khác.
    const { data } = await hrApi.post<AgentSessionResponse>('/api/v1/agent-sessions');
    if (!data?.agentToken || !data.sid || !data.expiresAtUtc) {
      throw new Error('HR không trả về phiên trợ lý hợp lệ.');
    }
    return data;
  } catch (error) {
    rethrowApiError(error);
  }
}

export async function sendAgentChat(
  agentToken: string,
  messages: AgentChatMessage[],
): Promise<AgentChatResponse> {
  try {
    const { data } = await agentApi.post<AgentChatResponse>(
      '/api/v1/agent/chat',
      { messages },
      withAgentAuthorization(agentToken),
    );
    if (!data || typeof data.text !== 'string') {
      throw new Error('Trợ lý trả về dữ liệu không hợp lệ.');
    }
    return data;
  } catch (error) {
    rethrowApiError(error);
  }
}

export async function confirmAgentAction(agentToken: string, actionId: string): Promise<void> {
  try {
    await agentHrApi.post(
      '/api/v1/agent-actions/' + encodeURIComponent(actionId) + '/confirm',
      null,
      withAgentAuthorization(agentToken),
    );
  } catch (error) {
    throw toAgentActionError(error);
  }
}

export async function cancelAgentAction(agentToken: string, actionId: string): Promise<void> {
  try {
    await agentHrApi.post(
      '/api/v1/agent-actions/' + encodeURIComponent(actionId) + '/cancel',
      null,
      withAgentAuthorization(agentToken),
    );
  } catch (error) {
    rethrowApiError(error);
  }
}

export async function executeAgentAction(
  agentToken: string,
  actionId: string,
): Promise<AgentExecuteResponse> {
  try {
    const { data } = await agentApi.post<AgentExecuteResponse>(
      '/api/v1/agent-actions/' + encodeURIComponent(actionId) + '/execute',
      null,
      withAgentAuthorization(agentToken),
    );
    if (!data || data.status !== 'succeeded') {
      throw new Error('Không xác nhận được kết quả tạo đơn.');
    }
    return data;
  } catch (error) {
    throw toAgentActionError(error);
  }
}
