// Test criterio 2: AccessRequestBanner + suono Web Audio + Accetta/Rifiuta + rimozione su AccessRequestResolved (PN-02).

import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { AccessRequestStatus, StationState } from '../../api/types';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import * as sound from '../../lib/sound';
import { RealtimeContext } from '../../state/useRealtime';
import { StationsPage } from './StationsPage';
import {
  createFakeRealtime,
  makeAccessRequest,
  makeDailyReport,
  makeStation,
} from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('AccessRequestBanner + SignalR + Web Audio (PN-02)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('AccessRequestCreated suona playAccessRequest, mostra banner, Accetta chiama API e AccessRequestResolved lo rimuove', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const playSpy = vi.spyOn(sound, 'playAccessRequest').mockImplementation(() => undefined);
    const realtime = createFakeRealtime();

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(7, { state: StationState.Ready })]));
      }
      if (url === '/api/alerts?open=true') {
        return Promise.resolve(jsonResponse([]));
      }
      if (url === '/api/reports/daily') {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url === '/api/access-requests/req-7/accept') {
        return Promise.resolve(jsonResponse({ sessionId: 'sess-7', commandId: 'cmd-7' }));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('07')).toBeInTheDocument();

    const req = makeAccessRequest({ id: 'req-7', stationNumber: 7 });
    act(() => {
      realtime.emit('AccessRequestCreated', req);
    });

    expect(playSpy).toHaveBeenCalledTimes(1);
    expect(screen.getByText(/POSTAZIONE 07 CHIEDE L'ACCESSO/)).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: it.stations.accessRequests.accept }));

    await waitFor(() => {
      const acceptCall = fetchSpy.mock.calls.find(
        ([u, init]) => u === '/api/access-requests/req-7/accept' && init?.method === 'POST',
      );
      expect(acceptCall).toBeDefined();
    });

    act(() => {
      realtime.emit('AccessRequestResolved', {
        id: 'req-7',
        stationId: 'st-7',
        stationNumber: 7,
        status: AccessRequestStatus.Accepted,
        handledBy: 'op-max',
        handledAt: '2026-12-11T15:21:00Z',
        sessionId: 'sess-7',
      });
    });

    expect(screen.queryByText(/POSTAZIONE 07 CHIEDE L'ACCESSO/)).not.toBeInTheDocument();
  });

  test('Rifiuta chiama POST /api/access-requests/{id}/reject', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    vi.spyOn(sound, 'playAccessRequest').mockImplementation(() => undefined);
    const realtime = createFakeRealtime();

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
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
      if (url === '/api/access-requests/req-7/reject') {
        return Promise.resolve(jsonResponse({ accessRequestId: 'req-7', commandId: 'cmd-8' }));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <StationsPage onNavigateTab={vi.fn()} />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('07')).toBeInTheDocument();

    act(() => {
      realtime.emit('AccessRequestCreated', makeAccessRequest({ id: 'req-7', stationNumber: 7 }));
    });

    await user.click(screen.getByRole('button', { name: it.stations.accessRequests.reject }));

    await waitFor(() => {
      const rejectCall = fetchSpy.mock.calls.find(
        ([u, init]) => u === '/api/access-requests/req-7/reject' && init?.method === 'POST',
      );
      expect(rejectCall).toBeDefined();
    });
  });
});
