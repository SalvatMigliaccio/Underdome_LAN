import { describe, expect, it, vi } from 'vitest';
import config from '../../vite.config';
import { ApiError } from '../lib/errors';
import { CSRF_HEADER_NAME, createApiClient } from './client';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('QA apiClient CSRF, metodi HTTP e retry singolo (SC-14)', () => {
  it('non invia X-CSRF-TOKEN sulle GET ma mantiene credentials same-origin', async () => {
    const fetchMock = vi.fn<typeof fetch>(() => Promise.resolve(jsonResponse({ items: [] })));
    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-present');

    await client.get('/api/stations');

    expect(fetchMock).toHaveBeenCalledTimes(1);
    const [, init] = fetchMock.mock.calls[0] ?? ['', undefined];
    expect(init?.credentials).toBe('same-origin');
    const headers = new Headers(init?.headers);
    expect(headers.get(CSRF_HEADER_NAME)).toBeNull();
  });

  it('invia X-CSRF-TOKEN e credentials same-origin su PUT, PATCH e DELETE', async () => {
    const fetchMock = vi.fn<typeof fetch>(() => Promise.resolve(jsonResponse({ ok: true })));
    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-mut');

    await client.put('/api/settings/billing', { minimumMinutes: 30 });
    await client.patch('/api/operators/1', { isEnabled: false });
    await client.del('/api/catalog/1');

    expect(fetchMock).toHaveBeenCalledTimes(3);
    for (const call of fetchMock.mock.calls) {
      const [, init] = call;
      expect(init?.credentials).toBe('same-origin');
      const headers = new Headers(init?.headers);
      expect(headers.get(CSRF_HEADER_NAME)).toBe('tok-mut');
    }
  });

  it('recupera automaticamente /api/auth/csrf se csrfToken è null prima di una mutazione', async () => {
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ token: 'tok-auto' }, 200))
      .mockResolvedValueOnce(jsonResponse({ ok: true }, 200));

    const client = createApiClient(fetchMock);
    await client.post('/api/stations/1/wake');

    expect(fetchMock).toHaveBeenCalledTimes(2);
    expect(fetchMock.mock.calls[0]?.[0]).toBe('/api/auth/csrf');
    const headers = new Headers(fetchMock.mock.calls[1]?.[1]?.headers);
    expect(headers.get(CSRF_HEADER_NAME)).toBe('tok-auto');
  });

  it('su 403 CSRF (risposta reale server) fa refresh una sola volta e non entra in loop', async () => {
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ error: 'Token CSRF mancante o non valido.' }, 403))
      .mockResolvedValueOnce(jsonResponse({ token: 'tok-new' }, 200))
      .mockResolvedValueOnce(jsonResponse({ error: 'Token CSRF mancante o non valido.' }, 403));

    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-old');

    await expect(client.post('/api/stations/1/wake')).rejects.toMatchObject({ status: 403 });
    expect(fetchMock).toHaveBeenCalledTimes(3);
    expect(fetchMock.mock.calls[1]?.[0]).toBe('/api/auth/csrf');
    const retryHeaders = new Headers(fetchMock.mock.calls[2]?.[1]?.headers);
    expect(retryHeaders.get(CSRF_HEADER_NAME)).toBe('tok-new');
  });

  it('su 403 non-CSRF (es. ruolo insufficiente) non fa refresh CSRF', async () => {
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ error: 'Operazione non consentita.' }, 403));

    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-ok');

    await expect(client.del('/api/operators/1')).rejects.toBeInstanceOf(ApiError);
    expect(fetchMock).toHaveBeenCalledTimes(1);
  });

  it('azzera csrfToken in memoria quando riceve 401', async () => {
    const onUnauthorized = vi.fn();
    const fetchMock = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(jsonResponse({ error: 'Non autenticato.' }, 401));

    const client = createApiClient(fetchMock);
    client.setCsrfToken('tok-before-401');
    client.setUnauthorizedHandler(onUnauthorized);

    await expect(client.get('/api/stations')).rejects.toMatchObject({ status: 401 });
    expect(client.getCsrfToken()).toBeNull();
    expect(onUnauthorized).toHaveBeenCalledTimes(1);
  });
});

describe('QA vite.config.ts proxy di sviluppo (piano 023 §5.1)', () => {
  it('punta /api, /hubs (ws: true) e /health a https://localhost:5443 con secure: false', () => {
    const proxy = config.server?.proxy ?? {};
    for (const path of ['/api', '/hubs', '/health'] as const) {
      const entry = proxy[path];
      expect(typeof entry).toBe('object');
      if (typeof entry === 'object') {
        expect(entry.target).toBe('https://localhost:5443');
        expect(entry.changeOrigin).toBe(true);
        expect(entry.secure).toBe(false);
      }
    }
    const hubs = proxy['/hubs'];
    expect(typeof hubs === 'object' && hubs.ws).toBe(true);
  });
});
