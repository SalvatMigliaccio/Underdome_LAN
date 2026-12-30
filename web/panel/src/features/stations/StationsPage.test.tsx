// Test criterio 1: griglia dinamica delle postazioni, stati, etichette, importi, SignalR e onReconnected (PN-01, PN-16, NF-09).

import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { AlertType, ConnectivityState, StationState } from '../../api/types';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { RealtimeContext } from '../../state/useRealtime';
import { StationsPage } from './StationsPage';
import { createFakeRealtime, makeDailyReport, makeSession, makeStation } from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('StationsPage griglia dinamica, SignalR e onReconnected (PN-01, PN-16, NF-09)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('renderizza 11 postazioni in stati diversi con conteggio X IN USO SU 11 e si aggiorna via SignalR e onReconnected', async () => {
    const realtime = createFakeRealtime();

    const elevenStations = [
      makeStation(1, {
        state: StationState.InGame,
        runningCatalogItemName: 'Fortnite',
        activeSession: makeSession({
          sessionId: 's-1',
          effectiveSeconds: 4320,
          billedSeconds: 4320,
          amountCents: 360,
        }),
      }),
      makeStation(2, {
        state: StationState.InGame,
        runningCatalogItemName: 'League of Legends',
        activeSession: makeSession({
          sessionId: 's-2',
          effectiveSeconds: 2700,
          billedSeconds: 2700,
          amountCents: 225,
        }),
      }),
      makeStation(3, {
        state: StationState.SessionOpen,
        activeSession: makeSession({
          sessionId: 's-3',
          timeStartedAt: null,
          effectiveSeconds: 0,
          billedSeconds: 1800,
          amountCents: 150,
          minimumApplied: true,
        }),
      }),
      makeStation(4, { state: StationState.Ready }),
      makeStation(5, { state: StationState.Ready }),
      makeStation(6, { state: StationState.Ready }),
      makeStation(7, {
        state: StationState.AccessRequested,
        pendingAccessRequest: {
          id: 'req-7',
          requestedAt: '2026-12-11T15:20:00Z',
          expiresAt: '2026-12-11T15:25:00Z',
        },
      }),
      makeStation(8, { state: StationState.Off, connectivity: ConnectivityState.Offline }),
      makeStation(9, { state: StationState.Blocked }),
      makeStation(10, { state: StationState.Maintenance }),
      makeStation(11, {
        displayName: 'Simulatore',
        profileName: 'Simulatore',
        rateCentsPerHour: 400,
        state: StationState.InGame,
        activeSession: makeSession({
          sessionId: 's-11',
          effectiveSeconds: 3000,
          billedSeconds: 3000,
          amountCents: 333,
          rateCentsPerHour: 400,
        }),
      }),
    ];

    let stationsFetchCount = 0;
    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        stationsFetchCount += 1;
        return Promise.resolve(jsonResponse(elevenStations));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    // 4 in uso (3 InGame + 1 SessionOpen) su 11
    expect(
      await screen.findByRole('heading', { name: it.stations.heading(4, 11) }),
    ).toBeInTheDocument();

    for (let i = 1; i <= 11; i += 1) {
      expect(screen.getByText(String(i).padStart(2, '0'))).toBeInTheDocument();
    }

    expect(screen.getByText('Fortnite')).toBeInTheDocument();
    expect(screen.getByText('3,60 €')).toBeInTheDocument();
    expect(screen.getByText('min. 1,50 €')).toBeInTheDocument();
    expect(screen.getByText(it.stations.states.blocked)).toBeInTheDocument();
    expect(screen.getByText(it.stations.states.off)).toBeInTheDocument();
    expect(screen.getByText(it.stations.states.accessRequested)).toBeInTheDocument();

    // Aggiornamento real-time via StationChanged
    act(() => {
      realtime.emit(
        'StationChanged',
        makeStation(4, {
          state: StationState.InGame,
          runningCatalogItemName: 'Rocket League',
          activeSession: makeSession({
            sessionId: 's-4',
            effectiveSeconds: 1920,
            billedSeconds: 1920,
            amountCents: 160,
          }),
        }),
      );
    });

    expect(screen.getByRole('heading', { name: it.stations.heading(5, 11) })).toBeInTheDocument();
    expect(screen.getByText('Rocket League')).toBeInTheDocument();

    // Risincronizzazione automatica su onReconnected
    const beforeReconnect = stationsFetchCount;
    act(() => {
      realtime.triggerReconnected();
    });

    await waitFor(() => {
      expect(stationsFetchCount).toBeGreaterThan(beforeReconnect);
    });
  });

  test('postazione Bloccata: motivo del più recente CleanupFailed aperto su card e finestra azioni, poi testo generico dopo il riconoscimento (piano 075 criteri 4 e 5, SC-10, PN-01, D-22)', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const baseAlert = {
      type: AlertType.CleanupFailed,
      stationId: 'st-9',
      stationNumber: 9,
      sessionId: null,
      acknowledgedBy: null,
      acknowledgedAt: null,
    };
    const alerts = [
      {
        ...baseAlert,
        id: 'al-old',
        createdAt: '2026-12-30T10:00:00Z',
        detailsJson: '{"errorCode":"step-timeout","message":"testo agente"}',
      },
      {
        ...baseAlert,
        id: 'al-new',
        createdAt: '2026-12-30T10:05:00Z',
        detailsJson: '{"errorCode":"profile-redirected","message":"testo agente"}',
      },
    ];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(
          jsonResponse([
            makeStation(9, { state: StationState.Blocked, openAlertsCount: 2 }),
            makeStation(4, { state: StationState.Ready }),
          ]),
        );
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse(alerts));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    const redirectedText = it.stations.details.blockedCleanupReason(
      'Cartelle del cliente spostate fuori dal profilo: controllare la postazione',
    );
    const timeoutText = it.stations.details.blockedCleanupReason(
      'Un passo della pulizia non è terminato in tempo',
    );

    const cardDetail = await screen.findByText(redirectedText);
    expect(cardDetail).toHaveClass('station-card__detail');
    expect(cardDetail).toHaveAttribute('title', redirectedText);
    expect(screen.queryByText(/testo agente/)).not.toBeInTheDocument();

    // Finestra delle azioni: motivo completo.
    await user.click(screen.getByRole('button', { name: it.stations.moreActionsAria('09') }));
    const dialog = screen.getByRole('dialog');
    expect(within(dialog).getByText(redirectedText)).toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: it.stations.closeModal }));

    // Riconosciuto il più recente: torna il motivo del vecchio.
    act(() => {
      realtime.emit('AlertAcknowledged', {
        alertId: 'al-new',
        acknowledgedBy: 'op-max',
        acknowledgedAt: '2026-12-30T10:10:00Z',
      });
    });
    expect(screen.getByText(timeoutText)).toBeInTheDocument();
    expect(screen.queryByText(redirectedText)).not.toBeInTheDocument();

    // Riconosciuto anche il vecchio: testo generico.
    act(() => {
      realtime.emit('AlertAcknowledged', {
        alertId: 'al-old',
        acknowledgedBy: 'op-max',
        acknowledgedAt: '2026-12-30T10:11:00Z',
      });
    });
    expect(screen.getByText(it.stations.details.blockedCleanup)).toBeInTheDocument();
    expect(screen.queryByText(timeoutText)).not.toBeInTheDocument();
    expect(screen.queryByText(/testo agente/)).not.toBeInTheDocument();
  });

  describe('Riprova senza controllo cartelle (piano 081 criteri 3 e 4, SC-06, D-22, NF-10)', () => {
    const redirectedAlert = {
      id: 'al-redirected',
      type: AlertType.CleanupFailed,
      stationId: 'st-9',
      stationNumber: 9,
      sessionId: null,
      createdAt: '2026-12-30T10:05:00Z',
      acknowledgedBy: null,
      acknowledgedAt: null,
      detailsJson: '{"errorCode":"profile-redirected"}',
    };

    function mockApi(commandResponse: () => Response) {
      apiClient.setCsrfToken('csrf-test');
      return vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
        const url =
          typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
        if (url === '/api/stations') {
          return Promise.resolve(
            jsonResponse([makeStation(9, { state: StationState.Blocked, openAlertsCount: 1 })]),
          );
        }
        if (url === '/api/alerts?open=true') {
          return Promise.resolve(jsonResponse([redirectedAlert]));
        }
        if (url === '/api/reports/daily') {
          return Promise.resolve(jsonResponse(makeDailyReport()));
        }
        if (url === '/api/stations/st-9/commands' && init?.method === 'POST') {
          return Promise.resolve(commandResponse());
        }
        return Promise.resolve(new Response(null, { status: 404 }));
      });
    }

    function commandBodies(fetchSpy: ReturnType<typeof mockApi>): unknown[] {
      return fetchSpy.mock.calls
        .filter(([u, init]) => u === '/api/stations/st-9/commands' && init?.method === 'POST')
        .map(
          ([, init]) => JSON.parse(typeof init?.body === 'string' ? init.body : 'null') as unknown,
        );
    }

    async function openActions(user: ReturnType<typeof userEvent.setup>) {
      render(
        <RealtimeContext.Provider value={createFakeRealtime().value}>
          <StationsPage onNavigateTab={vi.fn()} />
        </RealtimeContext.Provider>,
      );
      expect(await screen.findByText('09')).toBeInTheDocument();
      await user.click(screen.getByRole('button', { name: it.stations.moreActionsAria('09') }));
      return screen.getByRole('dialog');
    }

    test('la conferma invia RetryCleanup con { skipRedirectionCheck: true }; Riprova pulizia normale senza payload', async () => {
      const user = userEvent.setup();
      const fetchSpy = mockApi(() => jsonResponse({ commandId: 'cmd-1' }, 202));

      let dialog = await openActions(user);
      await user.click(
        within(dialog).getByRole('button', { name: it.stations.actionsModal.retryCleanupSkip }),
      );
      await user.click(
        within(dialog).getByRole('button', {
          name: it.stations.actionsModal.confirmRetryCleanupSkipSubmit,
        }),
      );

      await waitFor(() => {
        expect(commandBodies(fetchSpy)).toEqual([
          { type: 'RetryCleanup', payload: { skipRedirectionCheck: true } },
        ]);
      });
      expect(
        await screen.findByText(it.stations.actionsModal.retryCleanupSkipSent('09')),
      ).toBeInTheDocument();

      await user.click(screen.getByRole('button', { name: it.stations.moreActionsAria('09') }));
      dialog = screen.getByRole('dialog');
      await user.click(
        within(dialog).getByRole('button', { name: it.stations.actionsModal.retryCleanup }),
      );

      await waitFor(() => {
        expect(commandBodies(fetchSpy)).toHaveLength(2);
      });
      expect(commandBodies(fetchSpy)[1]).toEqual({ type: 'RetryCleanup' });
    });

    test('409 skip_not_applicable: messaggio dalle risorse nella finestra, non quello del server', async () => {
      const user = userEvent.setup();
      mockApi(() => jsonResponse({ error: 'testo del server', code: 'skip_not_applicable' }, 409));

      const dialog = await openActions(user);
      await user.click(
        within(dialog).getByRole('button', { name: it.stations.actionsModal.retryCleanupSkip }),
      );
      await user.click(
        within(dialog).getByRole('button', {
          name: it.stations.actionsModal.confirmRetryCleanupSkipSubmit,
        }),
      );

      const alert = await within(screen.getByRole('dialog')).findByRole('alert');
      expect(alert).toHaveTextContent(it.stations.actionsModal.retryCleanupSkipNotApplicable);
      expect(screen.queryByText('testo del server')).not.toBeInTheDocument();
    });
  });
});
