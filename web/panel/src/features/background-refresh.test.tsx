// Piano 032, criterio 2: i refetch automatici (eventi SignalR, riconnessione) inviano
// X-Underdome-Background: 1; caricamento iniziale e azioni dell'operatore no. [SC-14, PN-01]

import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { BACKGROUND_HEADER_NAME, apiClient } from '../api/client';
import { it } from '../i18n/it';
import { AuthContext } from '../state/useAuth';
import type { AuthContextValue } from '../state/useAuth';
import { RealtimeContext } from '../state/useRealtime';
import { CashPage } from './cash/CashPage';
import { CatalogPage } from './catalog/CatalogPage';
import { SettingsPage } from './settings/SettingsPage';
import { StationsPage } from './stations/StationsPage';
import {
  createFakeRealtime,
  makeBill,
  makeDailyReport,
  makeStation,
} from './stations/testFixtures';

interface RecordedRequest {
  url: string;
  method: string;
  background: boolean;
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

type Router = (url: string, method: string) => Response;

function installFetchRecorder(router: Router) {
  const requests: RecordedRequest[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    const method = init?.method ?? 'GET';
    const headers = new Headers(init?.headers);
    requests.push({ url, method, background: headers.get(BACKGROUND_HEADER_NAME) === '1' });
    return Promise.resolve(router(url, method));
  });
  return {
    requests,
    since: (index: number) => requests.slice(index),
  };
}

function makeAuthValue(): AuthContextValue {
  return {
    status: 'authenticated',
    operator: { id: 'op-max', name: 'Max', role: 'Admin' },
    inactivityMinutes: 15,
    lockReason: null,
    login: vi.fn(),
    lock: vi.fn(),
    clearLockReason: vi.fn(),
    setInactivityMinutes: vi.fn(),
  };
}

describe('Richieste automatiche con header di background (piano 032; SC-14, PN-01)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('POSTAZIONI: SessionClosed e riconnessione sono di background; caricamento iniziale e Riprova no', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    let stationsCalls = 0;
    const recorder = installFetchRecorder((url) => {
      if (url === '/api/stations') {
        stationsCalls += 1;
        return stationsCalls === 1
          ? jsonResponse({ error: 'boom' }, 500)
          : jsonResponse([makeStation(1)]);
      }
      if (url.startsWith('/api/alerts')) {
        return jsonResponse([]);
      }
      if (url.startsWith('/api/reports/daily')) {
        return jsonResponse(makeDailyReport());
      }
      return new Response(null, { status: 404 });
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    // Caricamento iniziale fallito: richieste interattive.
    const retry = await screen.findByRole('button', { name: it.stations.retry });
    expect(recorder.requests.length).toBeGreaterThan(0);
    expect(recorder.requests.every((r) => !r.background)).toBe(true);

    // Azione dell'operatore (Riprova): interattiva.
    const beforeRetry = recorder.requests.length;
    await user.click(retry);
    await waitFor(() => {
      expect(recorder.since(beforeRetry).some((r) => r.url === '/api/stations')).toBe(true);
    });
    expect(recorder.since(beforeRetry).every((r) => !r.background)).toBe(true);

    // SessionClosed -> refresh del resoconto e dettaglio del conto aperto in automatico, di background.
    const beforeClosed = recorder.requests.length;
    act(() => {
      realtime.emit('SessionClosed', makeBill({ sessionId: 'sess-1' }));
    });
    await waitFor(() => {
      const urls = recorder.since(beforeClosed).map((r) => r.url);
      expect(urls).toContain('/api/reports/daily');
      expect(urls).toContain('/api/sessions/sess-1');
    });
    expect(recorder.since(beforeClosed).every((r) => r.background)).toBe(true);

    // Riconnessione -> refreshAll di background.
    const beforeReconnect = recorder.requests.length;
    act(() => {
      realtime.triggerReconnected();
    });
    await waitFor(() => {
      expect(recorder.since(beforeReconnect).map((r) => r.url)).toEqual(
        expect.arrayContaining(['/api/stations', '/api/alerts?open=true', '/api/reports/daily']),
      );
    });
    expect(recorder.since(beforeReconnect).every((r) => r.background)).toBe(true);
  });

  test('CASSA: SessionClosed, StationChanged e riconnessione sono di background; caricamento iniziale e cambio data no', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const recorder = installFetchRecorder((url) => {
      if (url.startsWith('/api/reports/daily')) {
        return jsonResponse(makeDailyReport());
      }
      if (url === '/api/stations') {
        return jsonResponse([makeStation(1)]);
      }
      if (url.startsWith('/api/sessions')) {
        return jsonResponse({ items: [], totalCount: 0, page: 1, pageSize: 20 });
      }
      return new Response(null, { status: 404 });
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <CashPage />
      </RealtimeContext.Provider>,
    );

    await waitFor(() => {
      expect(recorder.requests.map((r) => r.url)).toEqual(
        expect.arrayContaining(['/api/stations']),
      );
    });
    await waitFor(() => {
      expect(recorder.requests.some((r) => r.url.startsWith('/api/sessions'))).toBe(true);
    });
    expect(recorder.requests.every((r) => !r.background)).toBe(true);

    // Azione dell'operatore: cambio data -> interattivo.
    const beforeDate = recorder.requests.length;
    await user.click(screen.getByRole('button', { name: it.cash.daily.yesterday }));
    await waitFor(() => {
      expect(recorder.since(beforeDate).some((r) => r.url.startsWith('/api/reports/daily'))).toBe(
        true,
      );
    });
    expect(recorder.since(beforeDate).every((r) => !r.background)).toBe(true);

    const beforeClosed = recorder.requests.length;
    act(() => {
      realtime.emit('SessionClosed', makeBill({ sessionId: 'sess-2' }));
    });
    await waitFor(() => {
      const urls = recorder.since(beforeClosed).map((r) => r.url);
      expect(urls.some((u) => u.startsWith('/api/reports/daily'))).toBe(true);
      expect(urls.some((u) => u.startsWith('/api/sessions'))).toBe(true);
    });
    expect(recorder.since(beforeClosed).every((r) => r.background)).toBe(true);

    const beforeStation = recorder.requests.length;
    act(() => {
      realtime.emit('StationChanged', makeStation(1));
    });
    await waitFor(() => {
      expect(
        recorder.since(beforeStation).some((r) => r.url.startsWith('/api/reports/daily')),
      ).toBe(true);
    });
    expect(recorder.since(beforeStation).every((r) => r.background)).toBe(true);

    const beforeReconnect = recorder.requests.length;
    act(() => {
      realtime.triggerReconnected();
    });
    await waitFor(() => {
      const urls = recorder.since(beforeReconnect).map((r) => r.url);
      expect(urls.some((u) => u.startsWith('/api/reports/daily'))).toBe(true);
      expect(urls.some((u) => u.startsWith('/api/sessions'))).toBe(true);
      expect(urls).toContain('/api/stations');
    });
    expect(recorder.since(beforeReconnect).every((r) => r.background)).toBe(true);
  });

  test('CATALOGO: CatalogUpdated e riconnessione sono di background; caricamento iniziale e Riprova no', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    let catalogCalls = 0;
    const recorder = installFetchRecorder((url) => {
      if (url === '/api/catalog') {
        catalogCalls += 1;
        return catalogCalls === 1
          ? jsonResponse({ error: 'boom' }, 500)
          : jsonResponse({ catalogVersion: 1, items: [] });
      }
      if (url === '/api/stations') {
        return jsonResponse([makeStation(1)]);
      }
      return new Response(null, { status: 404 });
    });

    render(
      <AuthContext.Provider value={makeAuthValue()}>
        <RealtimeContext.Provider value={realtime.value}>
          <CatalogPage />
        </RealtimeContext.Provider>
      </AuthContext.Provider>,
    );

    const retry = await screen.findByRole('button', { name: it.catalog.retry });
    expect(recorder.requests.some((r) => r.url === '/api/catalog')).toBe(true);
    expect(recorder.requests.every((r) => !r.background)).toBe(true);

    const beforeRetry = recorder.requests.length;
    await user.click(retry);
    await waitFor(() => {
      expect(recorder.since(beforeRetry).some((r) => r.url === '/api/catalog')).toBe(true);
    });
    expect(recorder.since(beforeRetry).every((r) => !r.background)).toBe(true);

    const beforeUpdated = recorder.requests.length;
    act(() => {
      realtime.emit('CatalogUpdated', 2);
    });
    await waitFor(() => {
      expect(recorder.since(beforeUpdated).map((r) => r.url)).toEqual(
        expect.arrayContaining(['/api/catalog', '/api/stations']),
      );
    });
    expect(recorder.since(beforeUpdated).every((r) => r.background)).toBe(true);

    const beforeReconnect = recorder.requests.length;
    act(() => {
      realtime.triggerReconnected();
    });
    await waitFor(() => {
      expect(recorder.since(beforeReconnect).map((r) => r.url)).toEqual(
        expect.arrayContaining(['/api/catalog', '/api/stations']),
      );
    });
    expect(recorder.since(beforeReconnect).every((r) => r.background)).toBe(true);
  });

  test('IMPOSTAZIONI: la riconnessione ricarica le postazioni di background; il caricamento iniziale no', async () => {
    const realtime = createFakeRealtime();
    const recorder = installFetchRecorder((url) => {
      if (url === '/api/stations') {
        return jsonResponse([makeStation(1)]);
      }
      return new Response(null, { status: 404 });
    });

    render(
      <AuthContext.Provider value={makeAuthValue()}>
        <RealtimeContext.Provider value={realtime.value}>
          <SettingsPage />
        </RealtimeContext.Provider>
      </AuthContext.Provider>,
    );

    await waitFor(() => {
      expect(recorder.requests.some((r) => r.url === '/api/stations')).toBe(true);
    });
    expect(recorder.requests.every((r) => !r.background)).toBe(true);

    const beforeReconnect = recorder.requests.length;
    act(() => {
      realtime.triggerReconnected();
    });
    await waitFor(() => {
      expect(recorder.since(beforeReconnect).some((r) => r.url === '/api/stations')).toBe(true);
    });
    expect(
      recorder
        .since(beforeReconnect)
        .filter((r) => r.url === '/api/stations')
        .every((r) => r.background),
    ).toBe(true);
  });
});
