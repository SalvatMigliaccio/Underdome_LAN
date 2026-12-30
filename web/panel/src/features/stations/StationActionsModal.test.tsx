// Test criterio 3: StationActionsModal su InGame (online), Blocked (online), Ready (offline) + ShowMessage payload (PN-03, TR-05, D-22, D-28).

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { RealtimeContext } from '../../state/useRealtime';
import { StationActionsModal } from './StationActionsModal';
import { StationsPage } from './StationsPage';
import { createFakeRealtime, makeDailyReport, makeSession, makeStation } from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('StationActionsModal comandi coerenti con stato/connettività (PN-03, TR-05, D-22, D-28)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('postazione InGame online: abilita Pausa, Termina, Chiudi app, Invia messaggio (disabilita Blocca D-28) e invia ShowMessage con payload { kind: "showMessage", text }', async () => {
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
              connectivity: ConnectivityState.Online,
              runningCatalogItemId: 'game-fn',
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
      if (url === '/api/stations/st-1/commands' && init?.method === 'POST') {
        return Promise.resolve(jsonResponse({ commandId: 'cmd-msg' }, 202));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('01')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: it.stations.moreActionsAria('01') }));

    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.openSession }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.pauseSession }),
    ).toBeEnabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.closeApp })).toBeEnabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.lock })).toBeDisabled();

    // Invio messaggio ShowMessage
    await user.click(screen.getByRole('button', { name: it.stations.actionsModal.sendMessage }));
    await user.type(
      screen.getByLabelText(/Messaggio da mostrare sullo schermo/),
      'Chiudiamo tra 10 minuti',
    );
    await user.click(
      screen.getByRole('button', { name: it.stations.actionsModal.sendMessageSubmit }),
    );

    await waitFor(() => {
      const call = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/stations/st-1/commands' &&
          init?.method === 'POST' &&
          init.body ===
            JSON.stringify({
              type: 'ShowMessage',
              payload: { kind: 'showMessage', text: 'Chiudiamo tra 10 minuti' },
            }),
      );
      expect(call).toBeDefined();
    });
  });

  test('postazione Blocked online abilita Riprova pulizia e Manutenzione; Ready offline disabilita comandi agente ma abilita Accendi WoL', () => {
    const noop = vi.fn();
    const blockedStation = makeStation(9, {
      state: StationState.Blocked,
      connectivity: ConnectivityState.Online,
    });

    const { rerender } = render(
      <StationActionsModal
        station={blockedStation}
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

    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.retryCleanup }),
    ).toBeEnabled();
    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.enterMaintenance }),
    ).toBeEnabled();
    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.openSession }),
    ).toBeDisabled();

    const readyOffline = makeStation(5, {
      state: StationState.Ready,
      connectivity: ConnectivityState.Offline,
    });

    rerender(
      <StationActionsModal
        station={readyOffline}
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

    expect(screen.getByText(it.stations.actionsModal.offlineNotice)).toBeInTheDocument();
    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.openSession }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: it.stations.actionsModal.sendMessage }),
    ).toBeDisabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.lock })).toBeDisabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.restart })).toBeDisabled();
    expect(screen.getByRole('button', { name: it.stations.actionsModal.wake })).toBeEnabled();
  });

  test('postazione Bloccata con motivo: lo mostra; senza motivo o in altro stato non mostra nulla (piano 075 criterio 4, SC-10, D-22)', () => {
    const noop = vi.fn();
    const handlers = {
      busy: false,
      error: null,
      onClose: noop,
      onOpenSession: noop,
      onPauseSession: noop,
      onResumeSession: noop,
      onEndSession: noop,
      onOpenBill: noop,
      onSendMessage: noop,
      onCloseApp: noop,
      onSingleCommand: noop,
      onWake: noop,
      onRequestEndAndShutdown: noop,
    };
    const reason = 'Restano file del profilo del cliente';
    const expected = it.stations.details.blockedCleanupReason(reason);
    const blocked = makeStation(9, { state: StationState.Blocked });

    const { rerender } = render(
      <StationActionsModal station={blocked} blockedReason={reason} {...handlers} />,
    );
    expect(screen.getByText(expected)).toBeInTheDocument();

    rerender(<StationActionsModal station={blocked} blockedReason={null} {...handlers} />);
    expect(screen.queryByText(expected)).not.toBeInTheDocument();

    rerender(
      <StationActionsModal
        station={makeStation(9, { state: StationState.Ready })}
        blockedReason={reason}
        {...handlers}
      />,
    );
    expect(screen.queryByText(expected)).not.toBeInTheDocument();
  });
});
