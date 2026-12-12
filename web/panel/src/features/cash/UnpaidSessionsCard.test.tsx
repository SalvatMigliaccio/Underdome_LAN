// Test criterio 2: sessioni Unpaid in evidenza + click "Segna pagato" -> POST /pay e ricarica KPI/elenchi (PN-06, PN-07, D-19).

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { PaymentStatus } from '../../api/types';
import { it } from '../../i18n/it';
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

describe('UnpaidSessionsCard e flusso Segna pagato (PN-06, PN-07, D-19)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('mostra 2 sessioni non pagate, segna pagata la prima con POST /pay e aggiorna KPI ed elenco', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const realtime = createFakeRealtime();

    const unpaid1 = makeBill({
      sessionId: 'sess-unpaid-1',
      stationNumber: 3,
      closedAt: '2026-12-10T20:15:00Z',
      billedSeconds: 3600,
      amountCents: 300,
      paymentStatus: PaymentStatus.Unpaid,
    });
    const unpaid2 = makeBill({
      sessionId: 'sess-unpaid-2',
      stationNumber: 11,
      closedAt: '2026-12-11T16:30:00Z',
      billedSeconds: 5400,
      amountCents: 600,
      paymentStatus: PaymentStatus.Unpaid,
    });

    let paidFirst = false;

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.startsWith('/api/reports/daily')) {
        return Promise.resolve(
          jsonResponse(
            makeDailyReport({
              paidTotalCents: paidFirst ? 1300 : 1000,
              unpaidTotalCents: paidFirst ? 600 : 900,
              grandTotalCents: 1900,
              paidSessionsCount: paidFirst ? 3 : 2,
              unpaidSessionsCount: paidFirst ? 1 : 2,
              totalClosedSessions: 4,
              unpaidSessions: paidFirst ? [unpaid2] : [unpaid1, unpaid2],
            }),
          ),
        );
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(3), makeStation(11)]));
      }
      if (url.startsWith('/api/sessions/sess-unpaid-1/pay') && init?.method === 'POST') {
        paidFirst = true;
        return Promise.resolve(jsonResponse({ ...unpaid1, paymentStatus: PaymentStatus.Paid }));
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

    // Mostra entrambe le sessioni non pagate e i KPI iniziali
    expect(await screen.findByText(it.cash.unpaid.heading(2))).toBeInTheDocument();
    expect(screen.getByText('Postazione 03')).toBeInTheDocument();
    expect(screen.getByText('Postazione 11')).toBeInTheDocument();
    expect(screen.getByText('10,00 €')).toBeInTheDocument();

    // Click "Segna pagato" sulla prima sessione
    const payButtons = screen.getAllByRole('button', { name: it.cash.unpaid.markPaid });
    expect(payButtons).toHaveLength(2);
    const firstPayButton = payButtons[0];
    if (firstPayButton === undefined) {
      throw new Error('Pulsante Segna pagato non trovato');
    }
    await user.click(firstPayButton);

    await waitFor(() => {
      const payCall = fetchSpy.mock.calls.find(
        ([u, init]) => u === '/api/sessions/sess-unpaid-1/pay' && init?.method === 'POST',
      );
      expect(payCall).toBeDefined();
    });

    // Elenco e KPI ricaricati: resta 1 solo insoluto e l'incasso pagato sale a 13,00 €
    expect(await screen.findByText(it.cash.unpaid.heading(1))).toBeInTheDocument();
    expect(screen.getByText('13,00 €')).toBeInTheDocument();
    expect(screen.queryByText('Postazione 03')).not.toBeInTheDocument();
    expect(screen.getByText('Postazione 11')).toBeInTheDocument();
  });
});
