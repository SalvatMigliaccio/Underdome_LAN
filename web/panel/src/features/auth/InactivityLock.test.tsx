import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import { App } from '../../App';
import { apiClient } from '../../api/client';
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
    expect(screen.getByText(it.login.inactivityBanner)).toBeInTheDocument();
  });
});
