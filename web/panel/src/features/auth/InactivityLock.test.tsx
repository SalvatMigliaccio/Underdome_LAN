import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import { App } from '../../App';
import { BACKGROUND_HEADER_NAME, apiClient, backgroundApiClient } from '../../api/client';
import type { PanelHubConnection } from '../../api/panelHub';
import { it } from '../../i18n/it';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function createFakeHub() {
  const start = vi.fn(() => Promise.resolve());
  const stop = vi.fn(() => Promise.resolve());
  const hub: PanelHubConnection = {
    start,
    stop,
    on: vi.fn(),
    off: vi.fn(),
    onreconnecting: vi.fn(),
    onreconnected: vi.fn(),
    onclose: vi.fn(),
  };
  return { hub, start, stop };
}

describe('InactivityLock e scadenza sessione (SC-14)', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('dopo inactivityMinutes senza interazioni chiama logout, disconnette hub e mostra avviso inattività', async () => {
    const { hub, stop } = createFakeHub();
    let logoutCalled = false;

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(
          jsonResponse({
            operator: { id: 'op-max', name: 'Max', role: 'Admin' },
            inactivityMinutes: 1,
            csrfToken: 'csrf-1',
          }),
        );
      }
      if (url === '/api/auth/logout') {
        logoutCalled = true;
        return Promise.resolve(new Response(null, { status: 204 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={() => hub} />);

    await act(async () => {
      await Promise.resolve();
    });
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();

    // Avanza 60 secondi senza interazioni.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(60_000);
    });

    expect(logoutCalled).toBe(true);
    expect(stop).toHaveBeenCalled();
    expect(screen.getByText(it.login.inactivityBanner)).toBeInTheDocument();
  });

  test('una interazione utente al secondo 40 azzera il timer di inattività', async () => {
    const { hub } = createFakeHub();
    let logoutCalled = false;

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(
          jsonResponse({
            operator: { id: 'op-max', name: 'Max', role: 'Admin' },
            inactivityMinutes: 1,
            csrfToken: 'csrf-2',
          }),
        );
      }
      if (url === '/api/auth/logout') {
        logoutCalled = true;
        return Promise.resolve(new Response(null, { status: 204 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={() => hub} />);
    await act(async () => {
      await Promise.resolve();
    });
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();

    // Avanza 40 s, poi evento pointerdown -> reset timer.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(40_000);
    });
    act(() => {
      fireEvent.pointerDown(window);
    });

    // Al secondo 60 totale (solo 20 s dall'ultima interazione) resta autenticato.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20_000);
    });
    expect(logoutCalled).toBe(false);
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();

    // Altri 40 s (60 s dall'interazione) -> blocco.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(40_000);
    });
    expect(logoutCalled).toBe(true);
    expect(screen.getByText(it.login.inactivityBanner)).toBeInTheDocument();
  });

  test('un 401 da qualunque API riporta immediatamente al login e disconnette l hub', async () => {
    const { hub, stop } = createFakeHub();

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(
          jsonResponse({
            operator: { id: 'op-max', name: 'Max', role: 'Admin' },
            inactivityMinutes: 15,
            csrfToken: 'csrf-3',
          }),
        );
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/sessions') {
        return Promise.resolve(new Response(null, { status: 401 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={() => hub} />);
    await act(async () => {
      await Promise.resolve();
    });
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();

    await act(async () => {
      await expect(apiClient.get('/api/sessions')).rejects.toMatchObject({ status: 401 });
    });

    expect(stop).toHaveBeenCalled();
    expect(screen.getByText(it.login.sessionExpiredBanner)).toBeInTheDocument();
  });

  test('il click su Blocca chiama POST /api/auth/logout, disconnette hub e torna al login', async () => {
    const { hub, stop } = createFakeHub();
    let logoutCalled = false;

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(
          jsonResponse({
            operator: { id: 'op-max', name: 'Max', role: 'Admin' },
            inactivityMinutes: 15,
            csrfToken: 'csrf-4',
          }),
        );
      }
      if (url === '/api/auth/logout') {
        logoutCalled = true;
        return Promise.resolve(new Response(null, { status: 204 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={() => hub} />);
    await act(async () => {
      await Promise.resolve();
    });

    const lockButton = screen.getByRole('button', { name: it.header.lockButtonAria });
    await act(async () => {
      fireEvent.click(lockButton);
      await Promise.resolve();
    });

    expect(logoutCalled).toBe(true);
    expect(stop).toHaveBeenCalled();
    // Piano 032 (m6, Q59): il blocco manuale ha un banner proprio, non quello di inattività.
    expect(screen.getByText(it.login.manualLockBanner)).toBeInTheDocument();
    expect(screen.queryByText(it.login.inactivityBanner)).not.toBeInTheDocument();
  });
});

interface MeCall {
  background: boolean;
}

function installSessionFetch(options: { inactivityMinutes: number; meStatusAfterFirst?: number }) {
  const meCalls: MeCall[] = [];
  vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    const headers = new Headers(init?.headers);
    if (url === '/api/auth/me') {
      meCalls.push({ background: headers.get(BACKGROUND_HEADER_NAME) === '1' });
      if (meCalls.length > 1 && options.meStatusAfterFirst === 0) {
        return Promise.reject(new TypeError('Failed to fetch'));
      }
      if (meCalls.length > 1 && options.meStatusAfterFirst !== undefined) {
        return Promise.resolve(new Response(null, { status: options.meStatusAfterFirst }));
      }
      return Promise.resolve(
        jsonResponse({
          operator: { id: 'op-max', name: 'Max', role: 'Admin' },
          inactivityMinutes: options.inactivityMinutes,
          csrfToken: 'csrf-touch',
        }),
      );
    }
    if (url === '/api/auth/logout') {
      return Promise.resolve(new Response(null, { status: 204 }));
    }
    if (url === '/api/auth/operators') {
      return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
    }
    if (url === '/api/stations' || url.startsWith('/api/alerts')) {
      return Promise.resolve(jsonResponse([]));
    }
    if (url === '/api/background-401') {
      return Promise.resolve(new Response(null, { status: 401 }));
    }
    return Promise.resolve(new Response(null, { status: 404 }));
  });
  return meCalls;
}

describe('Rinnovo della sessione su attività locale e richieste di background (piano 032; SC-14)', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
    apiClient.resetSessionTracking();
  });

  async function renderAuthenticated() {
    const { hub } = createFakeHub();
    render(<App connectionFactory={() => hub} />);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();
  }

  test('pointerdown dopo 61 s senza richieste interattive chiama una sola GET /api/auth/me interattiva per intervallo', async () => {
    const meCalls = installSessionFetch({ inactivityMinutes: 15 });
    await renderAuthenticated();
    expect(meCalls).toHaveLength(1); // verifica iniziale della sessione

    // 61 s senza richieste interattive -> il primo tocco rinnova la sessione.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(61_000);
    });
    await act(async () => {
      fireEvent.pointerDown(window);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(meCalls).toHaveLength(2);
    expect(meCalls[1]?.background).toBe(false);

    // Secondo tocco dopo 10 s: entro l'intervallo, nessun rinnovo.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(10_000);
    });
    await act(async () => {
      fireEvent.pointerDown(window);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(meCalls).toHaveLength(2);

    // Altri 61 s, poi una richiesta interattiva e un tocco dopo 30 s: nessun rinnovo.
    await act(async () => {
      await vi.advanceTimersByTimeAsync(61_000);
    });
    await act(async () => {
      await apiClient.get('/api/stations');
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(30_000);
    });
    await act(async () => {
      fireEvent.pointerDown(window);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(meCalls).toHaveLength(2);
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();
  });

  test('le richieste di background non contano come attività: il tocco successivo rinnova la sessione', async () => {
    const meCalls = installSessionFetch({ inactivityMinutes: 15 });
    await renderAuthenticated();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(61_000);
    });
    await act(async () => {
      await backgroundApiClient.get('/api/stations');
    });
    await act(async () => {
      fireEvent.keyDown(window, { key: 'ArrowRight' });
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(meCalls).toHaveLength(2);
    expect(meCalls[1]?.background).toBe(false);
  });

  test('un 401 sul rinnovo riporta al login con "Sessione scaduta"', async () => {
    installSessionFetch({ inactivityMinutes: 15, meStatusAfterFirst: 401 });
    await renderAuthenticated();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(61_000);
    });
    await act(async () => {
      fireEvent.pointerDown(window);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(screen.getByText(it.login.sessionExpiredBanner)).toBeInTheDocument();
  });

  test('un errore di rete sul rinnovo viene ignorato e non ritenta prima dell intervallo', async () => {
    const meCalls = installSessionFetch({ inactivityMinutes: 15, meStatusAfterFirst: 0 });
    await renderAuthenticated();

    await act(async () => {
      await vi.advanceTimersByTimeAsync(61_000);
    });
    await act(async () => {
      fireEvent.pointerDown(window);
      await vi.advanceTimersByTimeAsync(0);
    });
    await act(async () => {
      fireEvent.pointerDown(window);
      await vi.advanceTimersByTimeAsync(0);
    });
    expect(meCalls).toHaveLength(2);
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();
  });

  test('un 401 su una richiesta di background riporta al login con "Sessione scaduta"', async () => {
    installSessionFetch({ inactivityMinutes: 15 });
    await renderAuthenticated();

    await act(async () => {
      await expect(backgroundApiClient.get('/api/background-401')).rejects.toMatchObject({
        status: 401,
      });
    });
    expect(screen.getByText(it.login.sessionExpiredBanner)).toBeInTheDocument();
  });
});
