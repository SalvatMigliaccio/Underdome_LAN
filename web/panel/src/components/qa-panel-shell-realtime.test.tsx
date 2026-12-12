import { act, fireEvent, render, screen } from '@testing-library/react';
import { useEffect } from 'react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import { App } from '../App';
import { apiClient } from '../api/client';
import type { PanelHubConnection } from '../api/panelHub';
import { it } from '../i18n/it';
import { SOUND_MUTED_STORAGE_KEY, isSoundMuted, resetSoundStateForTests } from '../lib/sound';
import { AuthProvider } from '../state/AuthContext';
import { RealtimeProvider } from '../state/RealtimeContext';
import { useRealtime } from '../state/useRealtime';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

interface ControllableHub {
  hub: PanelHubConnection;
  emit: (eventName: string, ...args: unknown[]) => void;
  triggerReconnecting: () => void;
  triggerReconnected: () => void;
  triggerClose: () => void;
}

function createControllableHub(): ControllableHub {
  const handlers = new Map<string, Set<(...args: unknown[]) => void>>();
  let onReconnectingCb: ((err?: Error) => void) | null = null;
  let onReconnectedCb: ((connectionId?: string) => void) | null = null;
  let onCloseCb: ((err?: Error) => void) | null = null;

  const hub: PanelHubConnection = {
    start: vi.fn<PanelHubConnection['start']>(() => Promise.resolve()),
    stop: vi.fn<PanelHubConnection['stop']>(() => Promise.resolve()),
    on: vi.fn<PanelHubConnection['on']>((name, fn) => {
      let set = handlers.get(name);
      if (set === undefined) {
        set = new Set();
        handlers.set(name, set);
      }
      set.add(fn);
    }),
    off: vi.fn<PanelHubConnection['off']>((name, fn) => {
      handlers.get(name)?.delete(fn);
    }),
    onreconnecting: vi.fn<PanelHubConnection['onreconnecting']>((cb) => {
      onReconnectingCb = cb;
    }),
    onreconnected: vi.fn<PanelHubConnection['onreconnected']>((cb) => {
      onReconnectedCb = cb;
    }),
    onclose: vi.fn<PanelHubConnection['onclose']>((cb) => {
      onCloseCb = cb;
    }),
  };

  return {
    hub,
    emit: (eventName, ...args) => {
      const set = handlers.get(eventName);
      if (set !== undefined) {
        for (const fn of set) {
          fn(...args);
        }
      }
    },
    triggerReconnecting: () => {
      onReconnectingCb?.();
    },
    triggerReconnected: () => {
      onReconnectedCb?.('conn-2');
    },
    triggerClose: () => {
      onCloseCb?.();
    },
  };
}

function mockAuthenticatedFetch(inactivityMinutes = 1) {
  let logoutCount = 0;
  vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    if (url === '/api/auth/me') {
      return Promise.resolve(
        jsonResponse({
          operator: { id: 'op-max', name: 'Max', role: 'Admin' },
          inactivityMinutes,
          csrfToken: 'csrf-secret-token',
        }),
      );
    }
    if (url === '/api/auth/logout') {
      logoutCount += 1;
      return Promise.resolve(new Response(null, { status: 204 }));
    }
    if (url === '/api/auth/operators') {
      return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
    }
    return Promise.resolve(new Response(null, { status: 404 }));
  });
  return { getLogoutCount: () => logoutCount };
}

describe('QA PanelShell, RealtimeContext, InactivityLock e sicurezza storage', () => {
  beforeEach(() => {
    vi.useFakeTimers();
    resetSoundStateForTests();
    window.localStorage.clear();
    window.sessionStorage.clear();
    window.location.hash = '';
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
    window.location.hash = '';
  });

  test('resetta il timer di inattività anche su keydown e touchstart (SC-14)', async () => {
    const { hub } = createControllableHub();
    const { getLogoutCount } = mockAuthenticatedFetch(1);

    render(<App connectionFactory={() => hub} />);
    await act(async () => {
      await Promise.resolve();
    });
    expect(screen.getByText(/Operatore: Max/)).toBeInTheDocument();

    // 40 s -> keydown resetta il timer
    await act(async () => {
      await vi.advanceTimersByTimeAsync(40_000);
    });
    act(() => {
      fireEvent.keyDown(window, { key: 'Enter' });
    });

    // +40 s (80 s totali, 40 s dal keydown) -> ancora autenticato, poi touchstart resetta
    await act(async () => {
      await vi.advanceTimersByTimeAsync(40_000);
    });
    expect(getLogoutCount()).toBe(0);
    act(() => {
      fireEvent.touchStart(window);
    });

    // +40 s dal touchstart -> ancora autenticato
    await act(async () => {
      await vi.advanceTimersByTimeAsync(40_000);
    });
    expect(getLogoutCount()).toBe(0);

    // +20 s (60 s dal touchstart) -> blocco inattività
    await act(async () => {
      await vi.advanceTimersByTimeAsync(20_000);
    });
    expect(getLogoutCount()).toBe(1);
    expect(screen.getByText(it.login.inactivityBanner)).toBeInTheDocument();
  });

  test('toggle audio aggiorna aria-pressed e localStorage; banner SignalR riflette lo stato hub (PN-02, PN-16)', async () => {
    const controllable = createControllableHub();
    mockAuthenticatedFetch(15);

    render(<App connectionFactory={() => controllable.hub} />);
    await act(async () => {
      await Promise.resolve();
    });

    // Stato connesso: nessun banner SignalR
    expect(screen.queryByText(it.header.realtimeReconnecting)).not.toBeInTheDocument();
    expect(screen.queryByText(it.header.realtimeDisconnected)).not.toBeInTheDocument();

    // Reconnecting -> banner dedicato
    act(() => {
      controllable.triggerReconnecting();
    });
    expect(screen.getByText(it.header.realtimeReconnecting)).toBeInTheDocument();

    // Disconnected (onclose) -> banner dedicato
    act(() => {
      controllable.triggerClose();
    });
    expect(screen.getByText(it.header.realtimeDisconnected)).toBeInTheDocument();

    // Reconnected -> banner nascosto
    act(() => {
      controllable.triggerReconnected();
    });
    expect(screen.queryByText(it.header.realtimeReconnecting)).not.toBeInTheDocument();
    expect(screen.queryByText(it.header.realtimeDisconnected)).not.toBeInTheDocument();

    // Toggle audio mute/unmute
    const muteBtn = screen.getByRole('button', { name: it.header.muteAudio });
    expect(muteBtn).toHaveAttribute('aria-pressed', 'false');
    fireEvent.click(muteBtn);

    const unmuteBtn = screen.getByRole('button', { name: it.header.unmuteAudio });
    expect(unmuteBtn).toHaveAttribute('aria-pressed', 'true');
    expect(isSoundMuted()).toBe(true);
    expect(window.localStorage.getItem(SOUND_MUTED_STORAGE_KEY)).toBe('true');

    // Verifica sicurezza storage: nessuna chiave sensibile (solo underdome.panel.muted)
    expect(Object.keys(window.localStorage)).toEqual([SOUND_MUTED_STORAGE_KEY]);
    expect(window.sessionStorage.length).toBe(0);
  });

  test('sincronizza le tab con hash URL e ignora #/aggiornamenti in M3 (Q41)', async () => {
    const { hub } = createControllableHub();
    mockAuthenticatedFetch(15);
    window.location.hash = '#/catalogo';

    render(<App connectionFactory={() => hub} />);
    await act(async () => {
      await Promise.resolve();
    });

    expect(
      screen.getByRole('heading', { name: new RegExp(it.placeholders.catalogo.title) }),
    ).toBeInTheDocument();

    act(() => {
      window.location.hash = '#/impostazioni';
      window.dispatchEvent(new HashChangeEvent('hashchange'));
    });
    expect(
      screen.getByRole('heading', { name: it.placeholders.impostazioni.title }),
    ).toBeInTheDocument();

    // #/aggiornamenti nascosta in M3 -> ricade su POSTAZIONI
    act(() => {
      window.location.hash = '#/aggiornamenti';
      window.dispatchEvent(new HashChangeEvent('hashchange'));
    });
    expect(
      screen.getByRole('heading', { name: new RegExp(it.placeholders.postazioni.title) }),
    ).toBeInTheDocument();
  });

  test('RealtimeContext inoltra eventi single-arg, AlertAcknowledged (3 arg) e onReconnected', async () => {
    const controllable = createControllableHub();
    mockAuthenticatedFetch(15);

    const catalogSpy = vi.fn();
    const alertAckSpy = vi.fn();
    const reconnectedSpy = vi.fn();

    function SubscriberProbe() {
      const { subscribe, onReconnected } = useRealtime();
      useEffect(() => {
        const offCatalog = subscribe('CatalogUpdated', catalogSpy);
        const offAlertAck = subscribe('AlertAcknowledged', alertAckSpy);
        const offReconnected = onReconnected(reconnectedSpy);
        return () => {
          offCatalog();
          offAlertAck();
          offReconnected();
        };
      }, [subscribe, onReconnected]);
      return null;
    }

    render(
      <AuthProvider>
        <RealtimeProvider connectionFactory={() => controllable.hub}>
          <SubscriberProbe />
        </RealtimeProvider>
      </AuthProvider>,
    );

    await act(async () => {
      await Promise.resolve();
    });

    act(() => {
      controllable.emit('CatalogUpdated', 42);
      controllable.emit('AlertAcknowledged', 'alert-1', 'op-max', '2026-12-11T15:00:00Z');
      controllable.triggerReconnected();
    });

    expect(catalogSpy).toHaveBeenCalledWith(42);
    expect(alertAckSpy).toHaveBeenCalledWith({
      alertId: 'alert-1',
      acknowledgedBy: 'op-max',
      acknowledgedAt: '2026-12-11T15:00:00Z',
    });
    expect(reconnectedSpy).toHaveBeenCalledTimes(1);
  });
});
