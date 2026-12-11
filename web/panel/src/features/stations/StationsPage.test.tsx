// Test criterio 1: griglia dinamica delle postazioni, stati, etichette, importi, SignalR e onReconnected (PN-01, PN-16, NF-09).

import { act, render, screen, waitFor } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { ConnectivityState, StationState } from '../../api/types';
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
});
