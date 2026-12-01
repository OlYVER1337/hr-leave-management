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
}

export interface AgentChatResponse {
  status: 'completed' | 'awaiting_confirmation';
  text: string;
  pendingAction?: AgentPendingAction | null;
  actionOutcome?: {
    actionId: string;
    status: 'succeeded' | 'failed' | 'unknown';
  } | null;
}

export interface AgentExecuteResponse {
  actionId: string;
  leaveRequestId: string | null;
  status: string;
}

const agentApi = axios.create({
  baseURL: AGENT_API_BASE_URL,
  timeout: 180000,
});

const agentHrApi = axios.create({
  baseURL: HR_API_BASE_URL,
  timeout: 12000,
  withCredentials: true,
});

function withAgentAuthorization(agentToken: string) {
  return {
    headers: {
      Authorization: 'Bearer ' + agentToken,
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
    rethrowApiError(error);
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
    rethrowApiError(error);
  }
}
