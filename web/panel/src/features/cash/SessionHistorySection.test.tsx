// Test criterio 3: storico sessioni filtrabile (from, to, stationId, paymentStatus), paginazione e href Esporta CSV (PN-08).

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { PaymentStatus, SessionStatus } from '../../api/types';
import type { PagedSessionsView, SessionSummaryView } from '../../api/types';
import { it } from '../../i18n/it';
import { RealtimeContext } from '../../state/useRealtime';
import { createFakeRealtime, makeDailyReport, makeStation } from '../stations/testFixtures';
import { CashPage } from './CashPage';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function makeSummary(overrides: Partial<SessionSummaryView> = {}): SessionSummaryView {
  return {
    sessionId: 'sess-h-1',
    stationId: 'st-1',
    stationNumber: 1,
    stationDisplayName: 'PC 01',
    status: SessionStatus.Closed,
    openedAt: '2026-12-11T14:00:00Z',
    timeStartedAt: '2026-12-11T14:05:00Z',
    closedAt: '2026-12-11T15:17:00Z',
    effectiveSeconds: 4320,
    billedSeconds: 4320,
    minimumApplied: false,
    pausedSeconds: 0,
    rateCentsPerHour: 300,
    minimumMinutes: 30,
    amountCents: 360,
    paymentStatus: PaymentStatus.Unpaid,
    paidAt: null,
    unresolvedGaps: 0,
    isOverridden: false,
    hasAdjustments: false,
    ...overrides,
  };
}

describe('SessionHistorySection filtri, paginazione ed export CSV (PN-08)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('applica filtri from, to, paymentStatus=Unpaid, pagina e aggiorna href Esporta CSV', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const sessionRequests: string[] = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.startsWith('/api/reports/daily')) {
        return Promise.resolve(jsonResponse(makeDailyReport({ unpaidSessions: [] })));
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(1), makeStation(2)]));
      }
      if (url.startsWith('/api/sessions')) {
        sessionRequests.push(url);
        const parsed = new URL(url, 'http://localhost');
        const page = Number.parseInt(parsed.searchParams.get('page') ?? '1', 10);
        const pageData: PagedSessionsView = {
          items: [
            makeSummary({
              sessionId: `sess-page-${String(page)}`,
              amountCents: page === 1 ? 360 : 625,
            }),
          ],
          totalCount: 45,
          page,
          pageSize: 20,
        };
        return Promise.resolve(jsonResponse(pageData));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <CashPage />
      </RealtimeContext.Provider>,
    );

    // Attende il primo caricamento dello storico
    expect(await screen.findByText('Pagina 1 di 3 · 45 sessioni')).toBeInTheDocument();

    // Imposta filtri from, to e paymentStatus=Unpaid
    const fromInput = screen.getByLabelText(it.cash.history.filterFrom);
    const toInput = screen.getByLabelText(it.cash.history.filterTo);
    const paymentSelect = screen.getByLabelText(it.cash.history.filterPayment);

    fireEvent.change(fromInput, { target: { value: '2026-12-01' } });
    fireEvent.change(toInput, { target: { value: '2026-12-11' } });
    await user.selectOptions(paymentSelect, 'Unpaid');

    await waitFor(() => {
      const last = sessionRequests[sessionRequests.length - 1] ?? '';
      expect(last).toContain('from=2026-12-01');
      expect(last).toContain('to=2026-12-11');
      expect(last).toContain('paymentStatus=Unpaid');
      expect(last).toContain('page=1');
    });

    // Verifica href del link Esporta CSV con gli stessi filtri attivi
    const exportLink = screen.getByRole('link', { name: it.cash.history.exportCsv });
    expect(exportLink).toHaveAttribute(
      'href',
      '/api/sessions/export.csv?from=2026-12-01&to=2026-12-11&paymentStatus=Unpaid',
    );
    expect(exportLink).toHaveAttribute('download');

    // Paginazione: click "Successiva"
    await user.click(screen.getByRole('button', { name: it.cash.history.nextPage }));

    await waitFor(() => {
      const last = sessionRequests[sessionRequests.length - 1] ?? '';
      expect(last).toContain('page=2');
      expect(last).toContain('paymentStatus=Unpaid');
    });
    expect(await screen.findByText('Pagina 2 di 3 · 45 sessioni')).toBeInTheDocument();
    expect(screen.getByText('6,25 €')).toBeInTheDocument();
  });
});
