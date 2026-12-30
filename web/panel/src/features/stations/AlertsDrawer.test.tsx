// Test criterio 7: AlertsDrawer con StaffCall e SessionHourly, Segna visto -> POST /api/alerts/{id}/ack e rimozione su AlertAcknowledged (PN-05).

import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { AlertType } from '../../api/types';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import * as sound from '../../lib/sound';
import { RealtimeContext } from '../../state/useRealtime';
import { AlertsDrawer } from './AlertsDrawer';
import { StationsPage } from './StationsPage';
import { createFakeRealtime, makeDailyReport, makeStation } from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('AlertsDrawer + KPI AVVISI APERTI + AlertAcknowledged (PN-05, Q41)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('mostra avvisi aperti, chiama POST /api/alerts/{id}/ack su Segna visto e aggiorna su AlertRaised/AlertAcknowledged', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const playAlertSpy = vi.spyOn(sound, 'playCriticalAlert').mockImplementation(() => undefined);
    const realtime = createFakeRealtime();

    const initialAlerts = [
      {
        id: 'al-1',
        type: AlertType.StaffCall,
        stationId: 'st-3',
        stationNumber: 3,
        sessionId: 'sess-3',
        createdAt: '2026-12-11T15:10:00Z',
        acknowledgedBy: null,
        acknowledgedAt: null,
        detailsJson: null,
      },
      {
        id: 'al-2',
        type: AlertType.SessionHourly,
        stationId: 'st-1',
        stationNumber: 1,
        sessionId: 'sess-1',
        createdAt: '2026-12-11T15:00:00Z',
        acknowledgedBy: null,
        acknowledgedAt: null,
        detailsJson: null,
      },
    ];

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(1), makeStation(3)]));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse(initialAlerts));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url === '/api/alerts/al-1/ack' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({
            id: 'al-1',
            acknowledgedBy: 'op-max',
            acknowledgedAt: '2026-12-11T15:22:00Z',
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

    // Apri AlertsDrawer cliccando il 4° KPI AVVISI APERTI
    await user.click(screen.getByRole('button', { name: it.stations.kpi.openAlertsAria }));

    expect(screen.getByText(it.stations.alerts.types.staffCall)).toBeInTheDocument();
    expect(screen.getByText(it.stations.alerts.types.sessionHourly)).toBeInTheDocument();

    // Click Segna visto sul primo avviso (StaffCall)
    const ackButtons = screen.getAllByRole('button', { name: it.stations.alerts.ackButton });
    const firstAckButton = ackButtons[0];
    expect(firstAckButton).toBeDefined();
    if (firstAckButton !== undefined) {
      await user.click(firstAckButton);
    }

    await waitFor(() => {
      const ackCall = fetchSpy.mock.calls.find(
        ([u, init]) => u === '/api/alerts/al-1/ack' && init?.method === 'POST',
      );
      expect(ackCall).toBeDefined();
    });

    expect(screen.queryByText(it.stations.alerts.types.staffCall)).not.toBeInTheDocument();

    // Evento hub AlertAcknowledged rimuove anche il secondo
    act(() => {
      realtime.emit('AlertAcknowledged', {
        alertId: 'al-2',
        acknowledgedBy: 'op-max',
        acknowledgedAt: '2026-12-11T15:23:00Z',
      });
    });

    expect(screen.getByText(it.stations.alerts.empty)).toBeInTheDocument();

    // Evento hub AlertRaised (CleanupFailed) suona playCriticalAlert e compare subito
    act(() => {
      realtime.emit('AlertRaised', {
        id: 'al-3',
        type: AlertType.CleanupFailed,
        stationId: 'st-9',
        stationNumber: 9,
        sessionId: null,
        createdAt: '2026-12-11T15:24:00Z',
        acknowledgedBy: null,
        acknowledgedAt: null,
        detailsJson: null,
      });
    });

    expect(playAlertSpy).toHaveBeenCalledTimes(1);
    expect(screen.getByText(it.stations.alerts.types.cleanupFailed)).toBeInTheDocument();
  });

  test('mostra il motivo sotto il tipo e mai il message dell\u2019agente (piano 075 criteri 3 e 5, PN-05, SC-10, NF-10)', () => {
    render(
      <AlertsDrawer
        open
        busyAlertId={null}
        onClose={vi.fn()}
        onAcknowledge={vi.fn()}
        alerts={[
          {
            id: 'al-cf',
            type: AlertType.CleanupFailed,
            stationId: 'st-9',
            stationNumber: 9,
            sessionId: null,
            createdAt: '2026-12-30T10:00:00Z',
            acknowledgedBy: null,
            acknowledgedAt: null,
            detailsJson: '{"errorCode":"profile-delete-failed"}',
          },
          {
            id: 'al-ag',
            type: AlertType.AgentError,
            stationId: 'st-2',
            stationNumber: 2,
            sessionId: null,
            createdAt: '2026-12-30T10:01:00Z',
            acknowledgedBy: null,
            acknowledgedAt: null,
            detailsJson: '{"code":"nuovo-codice","message":"testo agente"}',
          },
          {
            id: 'al-nc',
            type: AlertType.StaffCall,
            stationId: 'st-4',
            stationNumber: 4,
            sessionId: null,
            createdAt: '2026-12-30T10:02:00Z',
            acknowledgedBy: null,
            acknowledgedAt: null,
            detailsJson: '{"message":"testo agente"}',
          },
        ]}
      />,
    );

    const reason = screen.getByText('Profilo del cliente non eliminato');
    expect(reason).toHaveClass('stations-alerts__reason');
    expect(screen.getByText(it.stations.alerts.types.cleanupFailed)).toBeInTheDocument();
    expect(
      screen.getByText(`${it.stations.alerts.types.agentError} (codice: nuovo-codice)`),
    ).toBeInTheDocument();
    expect(screen.getByText(it.stations.alerts.types.staffCall)).toBeInTheDocument();
    // Un solo motivo per gli avvisi con codice; nessuno per quello senza codice.
    expect(document.querySelectorAll('.stations-alerts__reason')).toHaveLength(2);
    expect(screen.queryByText(/testo agente/)).not.toBeInTheDocument();
  });
});
