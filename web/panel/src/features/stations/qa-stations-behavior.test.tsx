// Test QA indipendenti (Piano 024): criteri 1-7 casi di confine e allineamento 1:1 con CommandService.cs.

import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { AlertType, ConnectivityState, StationState } from '../../api/types';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import * as sound from '../../lib/sound';
import { RealtimeContext } from '../../state/useRealtime';
import { BillModal } from './BillModal';
import { StationActionsModal } from './StationActionsModal';
import { StationsPage } from './StationsPage';
import {
  createFakeRealtime,
  makeAccessRequest,
  makeBill,
  makeDailyReport,
  makeSession,
  makeSessionDetail,
  makeStation,
} from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('QA Piano 024 – Criterio 1 & 2: griglia dinamica (NF-09) e anello .ud-ring (PN-02)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('NF-09: con 3 postazioni restituite dal server mostra X IN USO SU 3 (mai 11 hardcoded)', async () => {
    const realtime = createFakeRealtime();
    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(
          jsonResponse([
            makeStation(1, { state: StationState.InGame, activeSession: makeSession() }),
            makeStation(2, { state: StationState.Ready }),
            makeStation(3, { state: StationState.Off, connectivity: ConnectivityState.Offline }),
          ]),
        );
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

    expect(
      await screen.findByRole('heading', { name: it.stations.heading(1, 3) }),
    ).toBeInTheDocument();
  });

  test('PN-02: AccessRequestBanner applica la classe .ud-ring pulsante', async () => {
    vi.spyOn(sound, 'playAccessRequest').mockImplementation(() => undefined);
    const realtime = createFakeRealtime();
    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(7)]));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    const { container } = render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('07')).toBeInTheDocument();

    act(() => {
      realtime.emit(
        'AccessRequestCreated',
        makeAccessRequest({ id: 'req-ring', stationNumber: 7 }),
      );
    });

    expect(container.querySelector('.stations-request-banner.ud-ring')).not.toBeNull();
  });
});

describe('QA Piano 024 – Criterio 3: allineamento comandi singoli con CommandService.cs (PN-03, D-22, D-28)', () => {
  const noop = vi.fn();

  function renderModalFor(station: ReturnType<typeof makeStation>) {
    return render(
      <StationActionsModal
        station={station}
        busy={false}
        error={null}
        onClose={noop}
        onOpenSession={noop}
        onPauseSession={noop}
        onResumeSession={noop}
        onEndSession={noop}
        onOpenBill={noop}
        onSendMessage={noop}
        onCloseApp={noop}
        onSingleCommand={noop}
        onWake={noop}
        onRequestEndAndShutdown={noop}
      />,
    );
  }

  test('Lock è abilitato SOLO in Ready e AccessRequested (online), disabilitato in InGame e SessionOpen (CommandService.cs:731)', () => {
    const { rerender } = renderModalFor(
      makeStation(1, {
        state: StationState.InGame,
        connectivity: ConnectivityState.Online,
        activeSession: makeSession(),
      }),
    );
    expect(screen.getByRole('button', { name: it.stations.actionsModal.lock })).toBeDisabled();

    rerender(
      <StationActionsModal
        station={makeStation(1, {
          state: StationState.AccessRequested,
          connectivity: ConnectivityState.Online,
        })}
        busy={false}
        error={null}
        onClose={noop}
        onOpenSession={noop}
        onPauseSession={noop}
        onResumeSession={noop}
        onEndSession={noop}
        onOpenBill={noop}
        onSendMessage={noop}
        onCloseApp={noop}
        onSingleCommand={noop}
        onWake={noop}
        onRequestEndAndShutdown={noop}
      />,
    );
    expect(screen.getByRole('button', { name: it.stations.actionsModal.lock })).toBeEnabled();
  });

  test('Restart è disabilitato in InGame, Closing e Cleaning; abilitato in Ready/Maintenance/Blocked (CommandService.cs:725)', () => {
    const { rerender } = renderModalFor(
      makeStation(1, {
        state: StationState.InGame,
        connectivity: ConnectivityState.Online,
        activeSession: makeSession(),
      }),
    );
    expect(screen.getByRole('button', { name: it.stations.actionsModal.restart })).toBeDisabled();

    rerender(
      <StationActionsModal
        station={makeStation(1, {
          state: StationState.Closing,
          connectivity: ConnectivityState.Online,
          activeSession: makeSession(),
        })}
        busy={false}
        error={null}
        onClose={noop}
        onOpenSession={noop}
        onPauseSession={noop}
        onResumeSession={noop}
        onEndSession={noop}
        onOpenBill={noop}
        onSendMessage={noop}
        onCloseApp={noop}
        onSingleCommand={noop}
        onWake={noop}
        onRequestEndAndShutdown={noop}
      />,
    );
    expect(screen.getByRole('button', { name: it.stations.actionsModal.restart })).toBeDisabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.shutdown })).toBeDisabled();

    rerender(
      <StationActionsModal
        station={makeStation(1, {
          state: StationState.Ready,
          connectivity: ConnectivityState.Online,
        })}
        busy={false}
        error={null}
        onClose={noop}
        onOpenSession={noop}
        onPauseSession={noop}
        onResumeSession={noop}
        onEndSession={noop}
        onOpenBill={noop}
        onSendMessage={noop}
        onCloseApp={noop}
        onSingleCommand={noop}
        onWake={noop}
        onRequestEndAndShutdown={noop}
      />,
    );
    expect(screen.getByRole('button', { name: it.stations.actionsModal.restart })).toBeEnabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.shutdown })).toBeEnabled();
  });

  test('Wake è disabilitato se la postazione offline non ha MAC configurato', () => {
    renderModalFor(
      makeStation(8, {
        state: StationState.Off,
        connectivity: ConnectivityState.Offline,
        macAddress: null,
      }),
    );
    expect(screen.getByRole('button', { name: it.stations.actionsModal.wake })).toBeDisabled();
  });

  test('ShowMessage rifiuta messaggio vuoto/spazi senza chiamare onSendMessage', async () => {
    const user = userEvent.setup();
    const onSendMessage = vi.fn();
    render(
      <StationActionsModal
        station={makeStation(1, {
          state: StationState.Ready,
          connectivity: ConnectivityState.Online,
        })}
        busy={false}
        error={null}
        onClose={noop}
        onOpenSession={noop}
        onPauseSession={noop}
        onResumeSession={noop}
        onEndSession={noop}
        onOpenBill={noop}
        onSendMessage={onSendMessage}
        onCloseApp={noop}
        onSingleCommand={noop}
        onWake={noop}
        onRequestEndAndShutdown={noop}
      />,
    );

    await user.click(screen.getByRole('button', { name: it.stations.actionsModal.sendMessage }));
    await user.type(screen.getByLabelText(/Messaggio da mostrare sullo schermo/), '   ');
    await user.click(
      screen.getByRole('button', { name: it.stations.actionsModal.sendMessageSubmit }),
    );

    expect(screen.getByText(it.stations.actionsModal.sendMessageRequired)).toBeInTheDocument();
    expect(onSendMessage).not.toHaveBeenCalled();
  });
});

describe('QA Piano 024 – Criteri 4, 5, 6, 7: MaintenanceIdle, D-20 Pagato, BillModal Pagato e SessionGap link', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('Criterio 4: MaintenanceIdle chiede conferma, Annulla non invia, Conferma invia POST /api/stations/commands', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const realtime = createFakeRealtime();

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(1)]));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url === '/api/stations/commands' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({
            action: 'MaintenanceIdle',
            results: [
              {
                stationId: 'st-1',
                stationNumber: 1,
                outcome: 'Issued',
                commandId: 'cmd-m1',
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

    // Prima prova: annulla
    await user.click(
      screen.getByRole('button', { name: it.stations.groupCommands.maintenanceIdle }),
    );
    expect(
      screen.getByRole('heading', { name: it.stations.groupCommands.confirmMaintenanceTitle }),
    ).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: it.stations.cancel }));
    expect(fetchSpy.mock.calls.find(([u]) => u === '/api/stations/commands')).toBeUndefined();

    // Seconda prova: conferma
    await user.click(
      screen.getByRole('button', { name: it.stations.groupCommands.maintenanceIdle }),
    );
    await user.click(screen.getByRole('button', { name: it.stations.confirm }));

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/stations/commands' &&
          init?.body === JSON.stringify({ action: 'MaintenanceIdle' }),
      );
      expect(call).toBeDefined();
    });
  });

  test('Criterio 6: BillModal blocca importo non valido e su Segna pagato e pulisci invia { paid: true }', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const onSettled = vi.fn();

    const detail = makeSessionDetail({
      bill: makeBill({ sessionId: 'sess-paid', amountCents: 500 }),
    });
    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/sessions/sess-paid' && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(detail));
      }
      if (url === '/api/sessions/sess-paid/settle' && init?.method === 'POST') {
        return Promise.resolve(jsonResponse(detail.bill));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<BillModal sessionId="sess-paid" onClose={vi.fn()} onSettled={onSettled} />);

    expect(await screen.findByText('5,00 €')).toBeInTheDocument();

    // Prova importo non valido
    await user.click(screen.getByRole('button', { name: it.stations.billModal.adjustToggle }));
    await user.type(screen.getByLabelText(/Motivo della rettifica/), 'Sconto');
    await user.type(screen.getByLabelText(/Nuovo importo in €/), 'abc');
    await user.click(screen.getByRole('button', { name: it.stations.billModal.adjustSubmit }));

    expect(screen.getByText(it.stations.billModal.adjustAmountInvalid)).toBeInTheDocument();
    expect(
      fetchSpy.mock.calls.find(([u]) => u === '/api/sessions/sess-paid/adjust'),
    ).toBeUndefined();

    // Chiusura Pagato
    await user.click(screen.getByRole('button', { name: it.stations.billModal.settlePaid }));
    await waitFor(() => {
      const settleCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-paid/settle' && init?.body === JSON.stringify({ paid: true }),
      );
      expect(settleCall).toBeDefined();
    });
    expect(onSettled).toHaveBeenCalledWith(
      expect.objectContaining({ sessionId: 'sess-paid' }),
      true,
    );
  });

  test('Criterio 7: avviso SessionGap in AlertsDrawer apre BillModal al click su Risolvi buco', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const realtime = createFakeRealtime();

    const detail = makeSessionDetail({
      bill: makeBill({ sessionId: 'sess-gap', stationNumber: 4, amountCents: 300 }),
    });

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(4)]));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(
          jsonResponse([
            {
              id: 'al-gap',
              type: AlertType.SessionGap,
              stationId: 'st-4',
              stationNumber: 4,
              sessionId: 'sess-gap',
              createdAt: '2026-12-11T15:15:00Z',
              acknowledgedBy: null,
              acknowledgedAt: null,
              detailsJson: null,
            },
          ]),
        );
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url === '/api/sessions/sess-gap') {
        return Promise.resolve(jsonResponse(detail));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('04')).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: it.stations.kpi.openAlertsAria }));
    await user.click(screen.getByRole('button', { name: it.stations.alerts.resolveGapButton }));

    expect(
      await screen.findByRole('heading', { name: it.stations.billModal.title('04') }),
    ).toBeInTheDocument();
  });
});
