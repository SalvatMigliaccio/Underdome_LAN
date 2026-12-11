// Test criterio 4: GroupCommandBar (PN-04, WL-02, Q41).

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { RealtimeContext } from '../../state/useRealtime';
import { StationsPage } from './StationsPage';
import { createFakeRealtime, makeDailyReport, makeStation } from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('GroupCommandBar (PN-04, WL-02, Q41)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('Accendi tutte invia WakeAll e Spegni libere chiede conferma prima di inviare ShutdownIdle', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const realtime = createFakeRealtime();

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(1), makeStation(2)]));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url === '/api/stations/commands' && init?.method === 'POST') {
        const rawBody = typeof init.body === 'string' ? init.body : '{}';
        const parsed = JSON.parse(rawBody) as { action: string };
        if (parsed.action === 'WakeAll') {
          return Promise.resolve(
            jsonResponse({
              action: 'WakeAll',
              results: [
                {
                  stationId: 'st-1',
                  stationNumber: 1,
                  outcome: 'Sent',
                  commandId: null,
                  reason: null,
                },
              ],
            }),
          );
        }
        return Promise.resolve(
          jsonResponse({
            action: 'ShutdownIdle',
            results: [
              {
                stationId: 'st-2',
                stationNumber: 2,
                outcome: 'Issued',
                commandId: 'cmd-2',
                reason: null,
              },
            ],
          }),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('01')).toBeInTheDocument();

    // Q41: nessuna voce Fase 2 "Aggiorna giochi".
    expect(screen.queryByText(/Aggiorna giochi/i)).not.toBeInTheDocument();

    // Click Accendi tutte -> chiamata immediata
    await user.click(screen.getByRole('button', { name: it.stations.groupCommands.wakeAll }));
    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/stations/commands' && init?.body === JSON.stringify({ action: 'WakeAll' }),
      );
      expect(call).toBeDefined();
    });
    expect(
      await screen.findByText(it.stations.groupCommands.summaryWakeAll(1, 1)),
    ).toBeInTheDocument();

    // Click Spegni libere -> apre modale di conferma
    await user.click(screen.getByRole('button', { name: it.stations.groupCommands.shutdownIdle }));
    expect(
      screen.getByRole('heading', { name: it.stations.groupCommands.confirmShutdownTitle }),
    ).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: it.stations.confirm }));
    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/stations/commands' &&
          init?.body === JSON.stringify({ action: 'ShutdownIdle' }),
      );
      expect(call).toBeDefined();
    });
    expect(
      await screen.findByText(it.stations.groupCommands.summaryShutdownIdle(1)),
    ).toBeInTheDocument();
  });
});
