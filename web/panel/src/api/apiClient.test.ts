import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../lib/errors';
import { CSRF_HEADER_NAME, createApiClient } from './client';

function jsonResponse(body: unknown, status = 200, headers?: Record<string, string>): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json', ...headers },
  });
}

describe('apiClient CSRF, credentials e gestione errori (SC-14)', () => {
  it('invia X-CSRF-TOKEN e credentials same-origin sulle mutazioni POST/PUT/DELETE', async () => {
    const fetchMock = vi.fn<typeof fetch>(() => Promise.resolve(jsonResponse({ ok: true })));
    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-123');

    await client.post('/api/stations/1/wake', { test: true });

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const firstCall = fetchMock.mock.calls[0];
    expect(firstCall).toBeDefined();
    const [url, init] = firstCall ?? ['', undefined];
    expect(url).toBe('/api/stations/1/wake');
    expect(init?.credentials).toBe('same-origin');
    const headers = new Headers(init?.headers);
    expect(headers.get(CSRF_HEADER_NAME)).toBe('tok-123');
    expect(headers.get('Content-Type')).toBe('application/json');
  });

  it('esegue il refresh di /api/auth/csrf e ritenta una volta se riceve 400 CSRF scaduto', async () => {
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ error: 'Token CSRF mancante o non valido.' }, 400))
      .mockResolvedValueOnce(jsonResponse({ token: 'tok-fresh' }, 200))
      .mockResolvedValueOnce(jsonResponse({ accepted: true }, 200));

    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-stale');

    const result = await client.post<{ accepted: boolean }>('/api/access-requests/1/accept');

    expect(result).toEqual({ accepted: true });
    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(fetchMock.mock.calls[1]?.[0]).toBe('/api/auth/csrf');

    const retryHeaders = new Headers(fetchMock.mock.calls[2]?.[1]?.headers);
    expect(retryHeaders.get(CSRF_HEADER_NAME)).toBe('tok-fresh');
    expect(client.getCsrfToken()).toBe('tok-fresh');
  });

  it('invoca onUnauthorized su 401 e propaga ApiError con retryAfterSeconds su 423', async () => {
    const onUnauthorized = vi.fn();
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ error: 'Non autenticato.' }, 401))
      .mockResolvedValueOnce(
        jsonResponse({ error: 'Bloccato', retryAfterSeconds: 45 }, 423, { 'Retry-After': '45' }),
      );

    const client = createApiClient(fetchMock);
    client.setUnauthorizedHandler(onUnauthorized);

    await expect(client.get('/api/stations')).rejects.toMatchObject({
      status: 401,
    });
    expect(onUnauthorized).toHaveBeenCalledTimes(1);

    try {
      await client.post('/api/auth/login', { operatorId: '1', pin: '0000' }, { skipCsrf: true });
      expect.unreachable('Atteso ApiError 423');
    } catch (err) {
      expect(err).toBeInstanceOf(ApiError);
      expect((err as ApiError).status).toBe(423);
      expect((err as ApiError).retryAfterSeconds).toBe(45);
    }
  });
});
