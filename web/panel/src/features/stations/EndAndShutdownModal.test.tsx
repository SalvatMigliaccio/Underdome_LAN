// Test criterio 5: EndAndShutdownModal D-20 (conferma spegnimento su sessione aperta con scelta Pagato / Da pagare dopo).

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { StationState } from '../../api/types';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { RealtimeContext } from '../../state/useRealtime';
import { StationsPage } from './StationsPage';
import {
  createFakeRealtime,
  makeBill,
  makeDailyReport,
  makeSession,
  makeStation,
} from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('EndAndShutdownModal D-20 / D-19', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('Spegni su postazione InGame apre D-20, scelta Da pagare dopo e conferma invia POST /api/stations/{id}/end-and-shutdown { paid: false }', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const realtime = createFakeRealtime();

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(
          jsonResponse([
            makeStation(1, {
              state: StationState.InGame,
              runningCatalogItemName: 'Fortnite',
              activeSession: makeSession({ sessionId: 'sess-1' }),
            }),
          ]),
        );
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url === '/api/stations/st-1/end-and-shutdown' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({ bill: makeBill({ sessionId: 'sess-1' }), cleanupCommandId: 'cmd-clean' }),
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

    // Apri menu azioni postazione 01 e clicca Spegni
    await user.click(screen.getByRole('button', { name: it.stations.moreActionsAria('01') }));
    await user.click(screen.getByRole('button', { name: it.stations.actionsModal.shutdown }));

    // Compare modale D-20
    expect(
      screen.getByRole('heading', { name: it.stations.endAndShutdownModal.title('01') }),
    ).toBeInTheDocument();

    await user.click(
      screen.getByRole('radio', { name: it.stations.endAndShutdownModal.unpaidOption }),
    );
    await user.click(
      screen.getByRole('button', { name: it.stations.endAndShutdownModal.confirmButton }),
    );

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/stations/st-1/end-and-shutdown' &&
          init?.method === 'POST' &&
          init.body === JSON.stringify({ paid: false }),
      );
      expect(call).toBeDefined();
    });
  });
});
