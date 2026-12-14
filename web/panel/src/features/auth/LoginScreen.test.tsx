import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { App } from '../../App';
import { apiClient } from '../../api/client';
import type { PanelHubConnection } from '../../api/panelHub';
import { it } from '../../i18n/it';
import { AuthContext } from '../../state/useAuth';
import type { AuthContextValue, LockReason } from '../../state/useAuth';
import { LoginScreen } from './LoginScreen';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function createFakeHub(): PanelHubConnection {
  return {
    start: vi.fn(() => Promise.resolve()),
    stop: vi.fn(() => Promise.resolve()),
    on: vi.fn(),
    off: vi.fn(),
    onreconnecting: vi.fn(),
    onreconnected: vi.fn(),
    onclose: vi.fn(),
  };
}

describe('LoginScreen (PN-14, SC-14)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('renderizza gli operatori abilitati e il PinPad quando /api/auth/me risponde 401', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(new Response(null, { status: 401 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(
          jsonResponse([
            { id: 'op-max', name: 'Max' },
            { id: 'op-anna', name: 'Anna' },
          ]),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={createFakeHub} />);

    expect(await screen.findByRole('button', { name: 'Max' })).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Anna' })).toBeInTheDocument();
    expect(screen.getByRole('group', { name: it.login.pinPad.groupLabel })).toBeInTheDocument();
  });

  test('mostra la guida CLI admin create-operator quando non ci sono operatori', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(new Response(null, { status: 401 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(jsonResponse([]));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={createFakeHub} />);

    expect(await screen.findByText(it.login.emptyTitle)).toBeInTheDocument();
    expect(screen.getByText(/admin create-operator/i)).toBeInTheDocument();
  });

  test('mostra errori localizzati su 401, 423 (con attesa) e 429 e azzera il PIN dopo errore', async () => {
    const user = userEvent.setup();
    let loginAttempt = 0;

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(new Response(null, { status: 401 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(
          jsonResponse([
            { id: 'op-max', name: 'Max' },
            { id: 'op-anna', name: 'Anna' },
          ]),
        );
      }
      if (url === '/api/auth/login') {
        loginAttempt += 1;
        if (loginAttempt === 1) {
          return Promise.resolve(jsonResponse({ error: 'Credenziali non valide.' }, 401));
        }
        if (loginAttempt === 2) {
          return Promise.resolve(jsonResponse({ error: 'Bloccato', retryAfterSeconds: 60 }, 423));
        }
        return Promise.resolve(jsonResponse({ error: 'Troppi tentativi' }, 429));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={createFakeHub} />);

    await user.click(await screen.findByRole('button', { name: 'Max' }));

    // 1) Tentativo 401
    for (const digit of ['1', '2', '3', '4']) {
      await user.click(screen.getByRole('button', { name: digit }));
    }
    expect(screen.getByText(it.login.pinPad.statusLabel(4, 8))).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: it.login.pinPad.submit }));

    expect(await screen.findByRole('alert')).toHaveTextContent(it.errors.invalidPin);
    await waitFor(() => {
      expect(screen.getByText(it.login.pinPad.statusLabel(0, 8))).toBeInTheDocument();
    });

    // 2) Tentativo 423 Locked
    for (const digit of ['1', '2', '3', '4']) {
      await user.click(screen.getByRole('button', { name: digit }));
    }
    await user.click(screen.getByRole('button', { name: it.login.pinPad.submit }));

    expect(await screen.findByRole('alert')).toHaveTextContent(it.errors.lockedOut(60));
    expect(screen.getByText(it.login.pinPad.statusLabel(0, 8))).toBeInTheDocument();

    // Cambio operatore per testare 429
    await user.click(screen.getByRole('button', { name: 'Anna' }));
    for (const digit of ['9', '9', '9', '9']) {
      await user.click(screen.getByRole('button', { name: digit }));
    }
    await user.click(screen.getByRole('button', { name: it.login.pinPad.submit }));

    expect(await screen.findByRole('alert')).toHaveTextContent(it.errors.rateLimited);
    expect(screen.getByText(it.login.pinPad.statusLabel(0, 8))).toBeInTheDocument();
  });
});

describe('LoginScreen banner per motivo del blocco (piano 032; SC-14, NF-10)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  function renderWithReason(lockReason: LockReason) {
    vi.spyOn(globalThis, 'fetch').mockImplementation(() =>
      Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }])),
    );
    const value: AuthContextValue = {
      status: 'unauthenticated',
      operator: null,
      inactivityMinutes: 15,
      lockReason,
      login: vi.fn(),
      lock: vi.fn(),
      clearLockReason: vi.fn(),
    };
    return render(
      <AuthContext.Provider value={value}>
        <LoginScreen />
      </AuthContext.Provider>,
    );
  }

  test.each([
    ['manual', it.login.manualLockBanner],
    ['inactivity', it.login.inactivityBanner],
    ['expired', it.login.sessionExpiredBanner],
  ] as const)('lockReason %s mostra il banner corretto', async (reason, text) => {
    renderWithReason(reason);
    expect(await screen.findByRole('button', { name: 'Max' })).toBeInTheDocument();
    const banners = [
      it.login.manualLockBanner,
      it.login.inactivityBanner,
      it.login.sessionExpiredBanner,
    ];
    for (const banner of banners) {
      if (banner === text) {
        expect(screen.getByText(banner)).toBeInTheDocument();
      } else {
        expect(screen.queryByText(banner)).not.toBeInTheDocument();
      }
    }
  });

  test('senza motivo non mostra alcun banner di blocco', async () => {
    renderWithReason(null);
    expect(await screen.findByRole('button', { name: 'Max' })).toBeInTheDocument();
    expect(screen.queryByText(it.login.manualLockBanner)).not.toBeInTheDocument();
    expect(screen.queryByText(it.login.inactivityBanner)).not.toBeInTheDocument();
    expect(screen.queryByText(it.login.sessionExpiredBanner)).not.toBeInTheDocument();
  });
});
