// Endpoint di autenticazione del pannello (/api/auth/*; piano 016, PN-14, SC-14).

import { apiClient } from './client';
import type { AuthSessionResponse, LoginOperatorSummary, LoginRequest } from './types';

export function getOperators(signal?: AbortSignal): Promise<LoginOperatorSummary[]> {
  return apiClient.get<LoginOperatorSummary[]>('/api/auth/operators', {
    signal,
    suppressUnauthorizedCallback: true,
  });
}

export async function getMe(signal?: AbortSignal): Promise<AuthSessionResponse> {
  const session = await apiClient.get<AuthSessionResponse>('/api/auth/me', {
    signal,
    suppressUnauthorizedCallback: true,
  });
  apiClient.setCsrfToken(session.csrfToken);
  return session;
}

export async function login(operatorId: string, pin: string): Promise<AuthSessionResponse> {
  const payload: LoginRequest = { operatorId, pin };
  const session = await apiClient.post<AuthSessionResponse>('/api/auth/login', payload, {
    skipCsrf: true,
    suppressUnauthorizedCallback: true,
  });
  apiClient.setCsrfToken(session.csrfToken);
  return session;
}

export async function logout(): Promise<void> {
  try {
    await apiClient.post<undefined>('/api/auth/logout', undefined, {
      suppressUnauthorizedCallback: true,
    });
  } finally {
    apiClient.setCsrfToken(null);
  }
}

export function getCsrf(signal?: AbortSignal): Promise<string> {
  return apiClient.refreshCsrfToken(signal);
}
