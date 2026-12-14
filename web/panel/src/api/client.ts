// Client HTTP tipizzato con gestione automatica CSRF (in memoria), credentials same-origin e callback 401 (SC-14).
// Le richieste automatiche (non causate da un gesto dell'operatore) inviano X-Underdome-Background: 1
// e non rinnovano la sessione sul server (piano 032, SC-14).

import { ApiError, isCsrfError, parseApiError } from '../lib/errors';
import type { CsrfTokenResponse } from './types';

export const CSRF_HEADER_NAME = 'X-CSRF-TOKEN';
export const BACKGROUND_HEADER_NAME = 'X-Underdome-Background';

export type HttpMethod = 'GET' | 'POST' | 'PUT' | 'PATCH' | 'DELETE';

export interface ApiRequestOptions {
  method?: HttpMethod;
  body?: unknown;
  headers?: Record<string, string>;
  signal?: AbortSignal;
  /** Esclude l'invio dell'header X-CSRF-TOKEN (solo per POST /api/auth/login, Q40). */
  skipCsrf?: boolean;
  /** Non invoca la callback globale onUnauthorized su 401 (es. verifica iniziale /api/auth/me o login). */
  suppressUnauthorizedCallback?: boolean;
  /** Richiesta automatica (refetch dopo eventi, riconnessione): invia X-Underdome-Background: 1 (SC-14). */
  background?: boolean;
}

export interface ApiClient {
  getCsrfToken(): string | null;
  setCsrfToken(token: string | null): void;
  setUnauthorizedHandler(handler: (() => void) | null): void;
  refreshCsrfToken(signal?: AbortSignal): Promise<string>;
  /** Vista dello stesso client (stesso token CSRF e handler 401) che forza background: true. */
  asBackground(): ApiClient;
  /** Istante (ms epoch) dell'ultima richiesta interattiva accettata dal server, o null. */
  getLastInteractiveAt(): number | null;
  /** Azzera il tracciamento delle richieste interattive (login, blocco, scadenza). */
  resetSessionTracking(): void;
  request<T>(path: string, options?: ApiRequestOptions): Promise<T>;
  get<T>(path: string, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
  post<T>(
    path: string,
    body?: unknown,
    options?: Omit<ApiRequestOptions, 'method' | 'body'>,
  ): Promise<T>;
  put<T>(
    path: string,
    body?: unknown,
    options?: Omit<ApiRequestOptions, 'method' | 'body'>,
  ): Promise<T>;
  patch<T>(
    path: string,
    body?: unknown,
    options?: Omit<ApiRequestOptions, 'method' | 'body'>,
  ): Promise<T>;
  del<T>(path: string, options?: Omit<ApiRequestOptions, 'method' | 'body'>): Promise<T>;
}

function isMutatingMethod(method: HttpMethod): boolean {
  return method === 'POST' || method === 'PUT' || method === 'PATCH' || method === 'DELETE';
}

async function readResponseBody(response: Response): Promise<unknown> {
  if (response.status === 204 || response.status === 205) {
    return undefined;
  }
  const text = await response.text();
  if (text.trim().length === 0) {
    return undefined;
  }
  try {
    return JSON.parse(text) as unknown;
  } catch {
    return { error: text };
  }
}

export function createApiClient(fetchImpl: typeof fetch = globalThis.fetch): ApiClient {
  let csrfToken: string | null = null;
  let onUnauthorized: (() => void) | null = null;

  let lastInteractiveAt: number | null = null;

  const refreshCsrfToken = async (signal?: AbortSignal, background = false): Promise<string> => {
    const headers: Record<string, string> = { Accept: 'application/json' };
    if (background) {
      headers[BACKGROUND_HEADER_NAME] = '1';
    }
    let response: Response;
    try {
      response = await fetchImpl('/api/auth/csrf', {
        method: 'GET',
        credentials: 'same-origin',
        headers,
        signal,
      });
    } catch {
      throw new ApiError({ status: 0, message: 'Network error' });
    }

    const body = await readResponseBody(response);
    if (!response.ok) {
      throw parseApiError(response, body);
    }

    const parsed = body as CsrfTokenResponse | undefined;
    if (parsed === undefined || typeof parsed.token !== 'string' || parsed.token.length === 0) {
      throw new ApiError({ status: 500, message: 'Missing CSRF token in server response' });
    }

    csrfToken = parsed.token;
    return parsed.token;
  };

  const executeRequest = async <T>(
    path: string,
    options: ApiRequestOptions,
    allowCsrfRetry: boolean,
  ): Promise<T> => {
    const method: HttpMethod = options.method ?? 'GET';
    const needsCsrf = isMutatingMethod(method) && options.skipCsrf !== true;
    const background = options.background === true;

    if (needsCsrf && csrfToken === null) {
      await refreshCsrfToken(options.signal, background);
    }

    const headers = new Headers(options.headers);
    headers.set('Accept', 'application/json');
    if (background) {
      headers.set(BACKGROUND_HEADER_NAME, '1');
    }

    let serializedBody: BodyInit | undefined;
    if (options.body !== undefined) {
      if (options.body instanceof FormData) {
        serializedBody = options.body;
      } else {
        headers.set('Content-Type', 'application/json');
        serializedBody = JSON.stringify(options.body);
      }
    }

    if (needsCsrf && csrfToken !== null) {
      headers.set(CSRF_HEADER_NAME, csrfToken);
    }

    let response: Response;
    try {
      response = await fetchImpl(path, {
        method,
        credentials: 'same-origin',
        headers,
        body: serializedBody,
        signal: options.signal,
      });
    } catch {
      throw new ApiError({ status: 0, message: 'Network error' });
    }

    // Una risposta diversa da 401 a una richiesta interattiva significa che il server ha
    // accettato la sessione e l'ha rinnovata (piano 029).
    if (!background && response.status !== 0 && response.status !== 401) {
      lastInteractiveAt = Date.now();
    }

    const body = await readResponseBody(response);

    if (response.ok) {
      return body as T;
    }

    if (needsCsrf && allowCsrfRetry && isCsrfError(response.status, body)) {
      await refreshCsrfToken(options.signal, background);
      return executeRequest<T>(path, options, false);
    }

    if (response.status === 401 && options.suppressUnauthorizedCallback !== true) {
      csrfToken = null;
      onUnauthorized?.();
    }

    throw parseApiError(response, body);
  };

  const buildView = (forceBackground: boolean): ApiClient => {
    const request = <T>(path: string, options: ApiRequestOptions = {}): Promise<T> =>
      executeRequest<T>(path, forceBackground ? { ...options, background: true } : options, true);

    const view: ApiClient = {
      getCsrfToken: () => csrfToken,
      setCsrfToken: (token) => {
        csrfToken = token;
      },
      setUnauthorizedHandler: (handler) => {
        onUnauthorized = handler;
      },
      refreshCsrfToken: (signal) => refreshCsrfToken(signal, forceBackground),
      asBackground: () => (forceBackground ? view : backgroundView),
      getLastInteractiveAt: () => lastInteractiveAt,
      resetSessionTracking: () => {
        lastInteractiveAt = null;
      },
      request,
      get: (path, options) => request(path, { ...options, method: 'GET' }),
      post: (path, body, options) => request(path, { ...options, method: 'POST', body }),
      put: (path, body, options) => request(path, { ...options, method: 'PUT', body }),
      patch: (path, body, options) => request(path, { ...options, method: 'PATCH', body }),
      del: (path, options) => request(path, { ...options, method: 'DELETE' }),
    };
    return view;
  };

  const backgroundView = buildView(true);
  return buildView(false);
}

export const apiClient: ApiClient = createApiClient((input, init) => globalThis.fetch(input, init));

/** Client per le richieste automatiche: ogni richiesta invia X-Underdome-Background: 1 (piano 032). */
export const backgroundApiClient: ApiClient = apiClient.asBackground();
