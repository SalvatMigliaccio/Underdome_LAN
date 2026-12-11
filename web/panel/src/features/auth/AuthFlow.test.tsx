import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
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

describe('AuthFlow login -> PanelShell + SignalR (PN-14, PN-16, Q41)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
    window.location.hash = '';
  });

  test('selezionando Max e inserendo il PIN apre PanelShell con 4 schede M3 e avvia /hubs/panel', async () => {
    const user = userEvent.setup();
    const startMock = vi.fn(() => Promise.resolve());
    const stopMock = vi.fn(() => Promise.resolve());
    const fakeHub: PanelHubConnection = {
      start: startMock,
      stop: stopMock,
      on: vi.fn(),
      off: vi.fn(),
      onreconnecting: vi.fn(),
      onreconnected: vi.fn(),
      onclose: vi.fn(),
    };

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(new Response(null, { status: 401 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(jsonResponse([{ id: 'op-max', name: 'Max' }]));
      }
      if (url === '/api/auth/login') {
        return Promise.resolve(
          jsonResponse({
            operator: { id: 'op-max', name: 'Max', role: 'Admin' },
            inactivityMinutes: 15,
            csrfToken: 'csrf-max',
          }),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App connectionFactory={() => fakeHub} />);

    await user.click(await screen.findByRole('button', { name: 'Max' }));
    for (const digit of ['1', '2', '3', '4', '5', '6']) {
      await user.click(screen.getByRole('button', { name: digit }));
    }
    await user.click(screen.getByRole('button', { name: it.login.pinPad.submit }));

    expect(await screen.findByText(/Operatore: Max/)).toBeInTheDocument();

    // Le 4 schede M3 presenti; AGGIORNAMENTI nascosta (Q41).
    expect(screen.getByRole('link', { name: it.tabs.postazioni })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: it.tabs.catalogo })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: it.tabs.cassa })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: it.tabs.impostazioni })).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: /AGGIORNAMENTI/i })).not.toBeInTheDocument();

    await waitFor(() => {
      expect(startMock).toHaveBeenCalledTimes(1);
    });

    // Navigazione tra schede sincronizzata con hash URL.
    await user.click(screen.getByRole('link', { name: it.tabs.cassa }));
    expect(window.location.hash).toBe('#/cassa');
    expect(screen.getByRole('heading', { name: /CASSA/ })).toBeInTheDocument();

    // Verifica payload inviato al login.
    const loginCall = fetchSpy.mock.calls.find(([req]) => req === '/api/auth/login');
    expect(loginCall).toBeDefined();
    expect(loginCall?.[1]?.body).toBe(JSON.stringify({ operatorId: 'op-max', pin: '123456' }));
  });
});
