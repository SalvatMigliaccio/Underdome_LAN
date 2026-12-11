// Test criterio 6: BillModal — risoluzione buco (TR-06), validazione motivo obbligatorio rettifica (PN-09), chiusura Da pagare dopo (D-19).

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { BillModal } from './BillModal';
import { makeBill, makeSessionDetail } from './testFixtures';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('BillModal conto, buchi TR-06, rettifica PN-09 e chiusura D-19', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('risolve buco, blocca rettifica senza motivo, applica rettifica con motivo e chiude come Da pagare dopo e pulisci', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-test');
    const onSettled = vi.fn();

    let currentDetail = makeSessionDetail({
      bill: makeBill({ sessionId: 'sess-1', amountCents: 360, unresolvedGaps: 1 }),
      gaps: [
        {
          gapEventId: 'gap-ev-1',
          from: '2026-12-11T14:30:00Z',
          to: '2026-12-11T14:40:00Z',
          resolved: false,
          billable: true,
        },
      ],
    });

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/sessions/sess-1' && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(currentDetail));
      }
      if (url === '/api/sessions/sess-1/gaps/gap-ev-1/resolve' && init?.method === 'POST') {
        const updatedBill = makeBill({ sessionId: 'sess-1', amountCents: 310, unresolvedGaps: 0 });
        currentDetail = {
          ...currentDetail,
          bill: updatedBill,
          gaps: currentDetail.gaps.map((g) => ({ ...g, resolved: true, billable: false })),
        };
        return Promise.resolve(jsonResponse(updatedBill));
      }
      if (url === '/api/sessions/sess-1/adjust' && init?.method === 'POST') {
        const updatedBill = makeBill({
          sessionId: 'sess-1',
          amountCents: 250,
          unresolvedGaps: 0,
          isOverridden: true,
        });
        currentDetail = { ...currentDetail, bill: updatedBill };
        return Promise.resolve(jsonResponse(updatedBill));
      }
      if (url === '/api/sessions/sess-1/settle' && init?.method === 'POST') {
        return Promise.resolve(jsonResponse(currentDetail.bill));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<BillModal sessionId="sess-1" onClose={vi.fn()} onSettled={onSettled} />);

    // Carica dettaglio con 1 buco e importo 3,60 €
    expect(await screen.findByText('3,60 €')).toBeInTheDocument();
    expect(screen.getByText(it.stations.billModal.gapsHeading)).toBeInTheDocument();

    // Risolvi buco come Non fatturabile
    await user.click(screen.getByRole('button', { name: it.stations.billModal.gapNotBillableBtn }));

    await waitFor(() => {
      const gapCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-1/gaps/gap-ev-1/resolve' &&
          init?.body === JSON.stringify({ billable: false }),
      );
      expect(gapCall).toBeDefined();
    });
    expect(await screen.findByText('3,10 €')).toBeInTheDocument();

    // Apri rettifica e prova a inviare senza motivo -> errore validazione client
    await user.click(screen.getByRole('button', { name: it.stations.billModal.adjustToggle }));
    await user.click(screen.getByRole('button', { name: it.stations.billModal.adjustSubmit }));
    expect(screen.getByText(it.stations.billModal.adjustReasonRequired)).toBeInTheDocument();

    // Compila motivo e nuovo importo 2,50 -> chiama /adjust
    await user.type(
      screen.getByLabelText(/Motivo della rettifica/),
      'Crash gioco durante la partita',
    );
    await user.type(screen.getByLabelText(/Nuovo importo in €/), '2,50');
    await user.click(screen.getByRole('button', { name: it.stations.billModal.adjustSubmit }));

    await waitFor(() => {
      const adjustCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-1/adjust' &&
          init?.body ===
            JSON.stringify({
              reason: 'Crash gioco durante la partita',
              amountOverrideCents: 250,
            }),
      );
      expect(adjustCall).toBeDefined();
    });
    expect(await screen.findByText('2,50 €')).toBeInTheDocument();

    // Chiudi come Da pagare dopo e pulisci (D-19)
    await user.click(screen.getByRole('button', { name: it.stations.billModal.settleUnpaid }));

    await waitFor(() => {
      const settleCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-1/settle' && init?.body === JSON.stringify({ paid: false }),
      );
      expect(settleCall).toBeDefined();
    });
    expect(onSettled).toHaveBeenCalledWith(expect.objectContaining({ sessionId: 'sess-1' }), false);
  });
});
