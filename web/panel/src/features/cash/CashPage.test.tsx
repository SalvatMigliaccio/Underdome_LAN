// Test criterio 1 e real-time: CashPage carica resoconto del giorno, 3 postazioni, cambia data e si aggiorna live (PN-07, PN-06).

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { getTodayDateRome, shiftIsoDate } from '../../lib/format';
import { RealtimeContext } from '../../state/useRealtime';
import {
  createFakeRealtime,
  makeBill,
  makeDailyReport,
  makeStation,
} from '../stations/testFixtures';
import { CashPage } from './CashPage';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('CashPage resoconto giornaliero, cambio data e aggiornamenti real-time (PN-07)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('carica resoconto del giorno con 3 postazioni, mostra KPI/tabella, cambia data e reagisce a SessionClosed/onReconnected', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const today = getTodayDateRome();
    const yesterday = shiftIsoDate(today, -1);

    const todayReport = makeDailyReport({
      date: today,
      totalClosedSessions: 5,
      paidSessionsCount: 4,
      unpaidSessionsCount: 1,
      openSessionsCount: 2,
      paidTotalCents: 1850,
      unpaidTotalCents: 360,
      grandTotalCents: 2210,
      byStation: [
        {
          stationId: 'st-1',
          stationNumber: 1,
          displayName: 'PC 01',
          sessionsCount: 2,
          effectiveSeconds: 5400,
          billedSeconds: 5400,
          totalCents: 450,
        },
        {
          stationId: 'st-2',
          stationNumber: 2,
          displayName: 'PC 02',
          sessionsCount: 2,
          effectiveSeconds: 7200,
          billedSeconds: 7200,
          totalCents: 600,
        },
        {
          stationId: 'st-11',
          stationNumber: 11,
          displayName: 'Simulatore',
          sessionsCount: 1,
          effectiveSeconds: 3600,
          billedSeconds: 3600,
          totalCents: 1160,
        },
      ],
      unpaidSessions: [],
    });

    const yesterdayReport = makeDailyReport({
      date: yesterday,
      totalClosedSessions: 2,
      paidSessionsCount: 2,
      unpaidSessionsCount: 0,
      openSessionsCount: 0,
      paidTotalCents: 900,
      unpaidTotalCents: 0,
      grandTotalCents: 900,
      byStation: [
        {
          stationId: 'st-1',
          stationNumber: 1,
          displayName: 'PC 01',
          sessionsCount: 2,
          effectiveSeconds: 10800,
          billedSeconds: 10800,
          totalCents: 900,
        },
      ],
      unpaidSessions: [],
    });

    let reportFetchCount = 0;
    const requestedReportDates: string[] = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.startsWith('/api/reports/daily')) {
        reportFetchCount += 1;
        const parsed = new URL(url, 'http://localhost');
        const dateParam = parsed.searchParams.get('date') ?? '';
        requestedReportDates.push(dateParam);
        if (dateParam === yesterday) {
          return Promise.resolve(jsonResponse(yesterdayReport));
        }
        return Promise.resolve(jsonResponse(todayReport));
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(1), makeStation(2), makeStation(11)]));
      }
      if (url.startsWith('/api/sessions')) {
        return Promise.resolve(jsonResponse({ items: [], totalCount: 0, page: 1, pageSize: 20 }));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <CashPage />
      </RealtimeContext.Provider>,
    );

    // KPI giornalieri (todayReport)
    expect(await screen.findByText('18,50 €')).toBeInTheDocument();
    expect(screen.getByText('3,60 €')).toBeInTheDocument();
    expect(screen.getByText('22,10 €')).toBeInTheDocument();
    expect(screen.getByText('5')).toBeInTheDocument();

    // Tabella 3 postazioni
    expect(screen.getByRole('cell', { name: '01 · PC 01' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '02 · PC 02' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '11 · Simulatore' })).toBeInTheDocument();
    expect(screen.getByRole('cell', { name: '11,60 €' })).toBeInTheDocument();
    expect(requestedReportDates).toContain(today);

    // Cambio data cliccando "Ieri"
    await user.click(screen.getByRole('button', { name: it.cash.daily.yesterday }));
    expect(await screen.findByRole('cell', { name: '9,00 €' })).toBeInTheDocument();
    expect(requestedReportDates).toContain(yesterday);

    // Cambio data via input date
    const dateInput = screen.getByLabelText(it.cash.daily.dateLabel);
    fireEvent.change(dateInput, { target: { value: '2026-11-15' } });
    await waitFor(() => {
      expect(requestedReportDates).toContain('2026-11-15');
    });

    // Aggiornamento automatico su SessionClosed e onReconnected
    const countBeforeEvents = reportFetchCount;
    act(() => {
      realtime.emit('SessionClosed', makeBill({ sessionId: 'sess-new' }));
    });
    await waitFor(() => {
      expect(reportFetchCount).toBeGreaterThan(countBeforeEvents);
    });

    const countBeforeReconnect = reportFetchCount;
    act(() => {
      realtime.triggerReconnected();
    });
    await waitFor(() => {
      expect(reportFetchCount).toBeGreaterThan(countBeforeReconnect);
    });
  });
});
