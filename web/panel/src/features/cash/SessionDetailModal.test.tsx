// Test criteri 4 e 5: SessionDetailModal — rettifica manuale con motivo obbligatorio (>= 3 char) e centesimi interi (PN-09), risoluzione buchi (TR-06), Segna pagato.

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { PaymentStatus } from '../../api/types';
import { it } from '../../i18n/it';
import { makeBill, makeSessionDetail } from '../stations/testFixtures';
import { SessionDetailModal } from './SessionDetailModal';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('SessionDetailModal rettifiche PN-09, buchi TR-06 e pagamento PN-06', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('blocca rettifica senza motivo, applica rettifica "6,67" -> 667 centesimi, risolve buco come Escludi dal conto e segna pagato', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const onSessionUpdated = vi.fn();

    let currentDetail = makeSessionDetail({
      bill: makeBill({
        sessionId: 'sess-detail-1',
        amountCents: 360,
        unresolvedGaps: 1,
        paymentStatus: PaymentStatus.Unpaid,
      }),
      gaps: [
        {
          gapEventId: 'gap-ev-99',
          from: '2026-12-11T14:20:00Z',
          to: '2026-12-11T14:30:00Z',
          resolved: false,
          billable: true,
        },
      ],
      adjustments: [],
    });

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/sessions/sess-detail-1' && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(currentDetail));
      }
      if (url === '/api/sessions/sess-detail-1/gaps/gap-ev-99/resolve' && init?.method === 'POST') {
        const updatedBill = makeBill({
          sessionId: 'sess-detail-1',
          amountCents: 310,
          unresolvedGaps: 0,
        });
        currentDetail = {
          ...currentDetail,
          bill: updatedBill,
          gaps: currentDetail.gaps.map((g) => ({ ...g, resolved: true, billable: false })),
        };
        return Promise.resolve(jsonResponse(updatedBill));
      }
      if (url === '/api/sessions/sess-detail-1/adjust' && init?.method === 'POST') {
        const updatedBill = makeBill({
          sessionId: 'sess-detail-1',
          amountCents: 667,
          unresolvedGaps: 0,
          isOverridden: true,
        });
        currentDetail = {
          ...currentDetail,
          bill: updatedBill,
          adjustments: [
            {
              eventId: 'adj-1',
              occurredAt: '2026-12-11T15:30:00Z',
              actorId: 'op-max',
              actorName: 'Max',
              reason: 'Sconto',
              newStart: null,
              newEnd: null,
              amountOverrideCents: 667,
            },
          ],
        };
        return Promise.resolve(jsonResponse(updatedBill));
      }
      if (url === '/api/sessions/sess-detail-1/pay' && init?.method === 'POST') {
        const updatedBill = { ...currentDetail.bill, paymentStatus: PaymentStatus.Paid };
        currentDetail = {
          ...currentDetail,
          bill: updatedBill,
          paidAt: '2026-12-11T15:35:00Z',
          paidBy: 'op-max',
          paidByName: 'Max',
        };
        return Promise.resolve(jsonResponse(updatedBill));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <SessionDetailModal
        sessionId="sess-detail-1"
        onClose={vi.fn()}
        onSessionUpdated={onSessionUpdated}
      />,
    );

    // Dettaglio caricato con importo 3,60 € e 1 buco non risolto
    expect(await screen.findByText('3,60 €')).toBeInTheDocument();
    expect(screen.getByText(it.cash.detailModal.gapsHeading)).toBeInTheDocument();

    // Criterio 5: click "Escludi dal conto" -> POST .../gaps/gap-ev-99/resolve { billable: false }
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.gapExcludeBtn }));
    await waitFor(() => {
      const gapCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-detail-1/gaps/gap-ev-99/resolve' &&
          init?.body === JSON.stringify({ billable: false }),
      );
      expect(gapCall).toBeDefined();
    });
    expect(await screen.findByText('3,10 €')).toBeInTheDocument();

    // Criterio 4: apri form rettifica e tenta invio senza motivo -> bloccato client-side
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.adjustToggle }));
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.adjustSubmit }));
    expect(screen.getByText(it.cash.detailModal.adjustReasonTooShort)).toBeInTheDocument();
    expect(fetchSpy.mock.calls.some(([u]) => u === '/api/sessions/sess-detail-1/adjust')).toBe(
      false,
    );

    // Compila motivo "Sconto" e importo "6,67" -> invia amountOverrideCents: 667
    await user.type(screen.getByLabelText(/Motivo della rettifica/), 'Sconto');
    await user.type(screen.getByLabelText(/Importo rettificato/), '6,67');
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.adjustSubmit }));

    await waitFor(() => {
      const adjustCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-detail-1/adjust' &&
          init?.body === JSON.stringify({ reason: 'Sconto', amountOverrideCents: 667 }),
      );
      expect(adjustCall).toBeDefined();
    });

    // Importo aggiornato e rettifica visibile nello storico rettifiche
    expect(await screen.findByText('6,67 €')).toBeInTheDocument();
    expect(screen.getByText('Sconto')).toBeInTheDocument();

    // Segna pagato dalla modale
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.markPaid }));
    await waitFor(() => {
      const payCall = fetchSpy.mock.calls.find(
        ([u, init]) => u === '/api/sessions/sess-detail-1/pay' && init?.method === 'POST',
      );
      expect(payCall).toBeDefined();
    });
    expect(await screen.findByText(it.cash.detailModal.paymentPaid)).toBeInTheDocument();
    expect(onSessionUpdated).toHaveBeenCalledTimes(3);
  });
});
