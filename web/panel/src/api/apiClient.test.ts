import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../lib/errors';
import {
  BACKGROUND_HEADER_NAME,
  CSRF_HEADER_NAME,
  apiClient,
  backgroundApiClient,
  createApiClient,
} from './client';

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

describe('apiClient richieste di background (piano 032; SC-14)', () => {
  it('get con background: true invia X-Underdome-Background: 1; una get normale no', async () => {
    const fetchMock = vi.fn<typeof fetch>(() => Promise.resolve(jsonResponse({ ok: true })));
    const client = createApiClient(fetchMock);

    await client.get('/api/x', { background: true });
    await client.get('/api/x');

    expect(new Headers(fetchMock.mock.calls[0]?.[1]?.headers).get(BACKGROUND_HEADER_NAME)).toBe(
      '1',
    );
    expect(new Headers(fetchMock.mock.calls[1]?.[1]?.headers).has(BACKGROUND_HEADER_NAME)).toBe(
      false,
    );
  });

  it('la vista asBackground forza l header su ogni metodo e condivide il token CSRF', async () => {
    const fetchMock = vi.fn<typeof fetch>(() => Promise.resolve(jsonResponse({ ok: true })));
    const client = createApiClient(fetchMock);
    const background = client.asBackground();
    client.setCsrfToken('t');

    await background.get('/api/a');
    await background.post('/api/b', { v: 1 });
    await background.put('/api/c', { v: 2 });
    await background.patch('/api/d', { v: 3 });
    await background.del('/api/e');
    await background.request('/api/f');

    expect(fetchMock).toHaveBeenCalledTimes(6);
    for (const call of fetchMock.mock.calls) {
      expect(new Headers(call[1]?.headers).get(BACKGROUND_HEADER_NAME)).toBe('1');
    }
    const postHeaders = new Headers(fetchMock.mock.calls[1]?.[1]?.headers);
    expect(postHeaders.get(CSRF_HEADER_NAME)).toBe('t');

    background.setCsrfToken('t2');
    expect(client.getCsrfToken()).toBe('t2');
    expect(background.asBackground()).toBe(background);
    expect(client.asBackground()).toBe(background);
  });

  it('backgroundApiClient esportato invia l header e condivide il token con apiClient', async () => {
    const fetchSpy = vi
      .spyOn(globalThis, 'fetch')
      .mockImplementation(() => Promise.resolve(jsonResponse({ ok: true })));
    try {
      apiClient.setCsrfToken('shared-token');
      await backgroundApiClient.post('/api/x', { a: 1 });
      await apiClient.get('/api/y');

      const bgHeaders = new Headers(fetchSpy.mock.calls[0]?.[1]?.headers);
      expect(bgHeaders.get(BACKGROUND_HEADER_NAME)).toBe('1');
      expect(bgHeaders.get(CSRF_HEADER_NAME)).toBe('shared-token');
      expect(new Headers(fetchSpy.mock.calls[1]?.[1]?.headers).has(BACKGROUND_HEADER_NAME)).toBe(
        false,
      );
    } finally {
      fetchSpy.mockRestore();
      apiClient.setCsrfToken(null);
    }
  });

  it('il refresh CSRF e il retry di una richiesta di background portano l header', async () => {
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ token: 'tok-1' }, 200))
      .mockResolvedValueOnce(jsonResponse({ error: 'Token CSRF mancante o non valido.' }, 400))
      .mockResolvedValueOnce(jsonResponse({ token: 'tok-2' }, 200))
      .mockResolvedValueOnce(jsonResponse({ ok: true }, 200));
    const client = createApiClient(fetchMock);

    await client.asBackground().post('/api/x');

    expect(fetchMock.mock.calls.map((c) => c[0])).toEqual([
      '/api/auth/csrf',
      '/api/x',
      '/api/auth/csrf',
      '/api/x',
    ]);
    for (const call of fetchMock.mock.calls) {
      expect(new Headers(call[1]?.headers).get(BACKGROUND_HEADER_NAME)).toBe('1');
    }
    expect(new Headers(fetchMock.mock.calls[3]?.[1]?.headers).get(CSRF_HEADER_NAME)).toBe('tok-2');
  });

  it('un 401 su una richiesta di background invoca comunque onUnauthorized', async () => {
    const onUnauthorized = vi.fn();
    const fetchMock = vi.fn<typeof fetch>(() =>
      Promise.resolve(jsonResponse({ error: 'Non autenticato.' }, 401)),
    );
    const client = createApiClient(fetchMock);
    client.setUnauthorizedHandler(onUnauthorized);

    await expect(client.asBackground().get('/api/stations')).rejects.toMatchObject({
      status: 401,
    });
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });

  it('getLastInteractiveAt registra solo le richieste interattive accettate (non 0, non 401)', async () => {
    vi.useFakeTimers();
    try {
      vi.setSystemTime(new Date('2026-12-14T10:00:00Z'));
      const fetchMock = vi
        .fn<typeof fetch>()
        .mockResolvedValueOnce(jsonResponse({ ok: true }, 200)) // background
        .mockResolvedValueOnce(jsonResponse({ error: 'x' }, 401)) // interattiva 401
        .mockRejectedValueOnce(new TypeError('offline')) // interattiva, rete
        .mockResolvedValueOnce(jsonResponse({ error: 'non trovato' }, 404)); // interattiva 404
      const client = createApiClient(fetchMock);

      await client.asBackground().get('/api/a');
      expect(client.getLastInteractiveAt()).toBeNull();

      await expect(client.get('/api/b')).rejects.toMatchObject({ status: 401 });
      expect(client.getLastInteractiveAt()).toBeNull();

      await expect(client.get('/api/c')).rejects.toMatchObject({ status: 0 });
      expect(client.getLastInteractiveAt()).toBeNull();

      await expect(client.get('/api/d')).rejects.toMatchObject({ status: 404 });
      expect(client.getLastInteractiveAt()).toBe(Date.parse('2026-12-14T10:00:00Z'));
      expect(client.asBackground().getLastInteractiveAt()).toBe(client.getLastInteractiveAt());

      client.setCsrfToken(null);
      expect(client.getLastInteractiveAt()).not.toBeNull();
      client.resetSessionTracking();
      expect(client.getLastInteractiveAt()).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });
});
