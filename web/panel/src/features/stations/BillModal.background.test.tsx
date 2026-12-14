// Verifica qa-engineer del piano 032 (nota 1 dell'implementatore): il dettaglio del conto caricato da una
// modale aperta automaticamente da SessionClosed è di background; aperta dall'operatore resta interattiva;
// le azioni dell'operatore nella modale sono sempre interattive. [SC-14, PN-01]

import { render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { BACKGROUND_HEADER_NAME, apiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { BillModal } from './BillModal';
import { makeBill, makeSessionDetail } from './testFixtures';

interface RecordedRequest {
  url: string;
  method: string;
  background: boolean;
  csrf: string | null;
}

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function installRecorder(): RecordedRequest[] {
  const requests: RecordedRequest[] = [];
  const detail = makeSessionDetail({ bill: makeBill({ sessionId: 'sess-9', amountCents: 360 }) });
  vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
    const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
    const method = init?.method ?? 'GET';
    const headers = new Headers(init?.headers);
    requests.push({
      url,
      method,
      background: headers.get(BACKGROUND_HEADER_NAME) === '1',
      csrf: headers.get('X-CSRF-TOKEN'),
    });
    if (url === '/api/sessions/sess-9' && method === 'GET') {
      return Promise.resolve(jsonResponse(detail));
    }
    if (url === '/api/sessions/sess-9/settle' && method === 'POST') {
      return Promise.resolve(jsonResponse(detail.bill));
    }
    return Promise.resolve(new Response(null, { status: 404 }));
  });
  return requests;
}

describe('BillModal e richieste di background (piano 032; SC-14)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('aperta dall operatore: il caricamento del dettaglio è interattivo (nessun header di background)', async () => {
    const requests = installRecorder();

    render(<BillModal sessionId="sess-9" onClose={vi.fn()} onSettled={vi.fn()} />);

    expect(await screen.findByText('3,60 €')).toBeInTheDocument();
    const load = requests.filter((r) => r.url === '/api/sessions/sess-9' && r.method === 'GET');
    expect(load).toHaveLength(1);
    expect(load[0]?.background).toBe(false);
  });

  test('aperta da SessionClosed: caricamento di background, ma "Da pagare dopo" resta interattivo', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-qa');
    const requests = installRecorder();
    const onSettled = vi.fn();

    render(
      <BillModal sessionId="sess-9" onClose={vi.fn()} onSettled={onSettled} openedAutomatically />,
    );

    expect(await screen.findByText('3,60 €')).toBeInTheDocument();
    const load = requests.filter((r) => r.url === '/api/sessions/sess-9' && r.method === 'GET');
    expect(load).toHaveLength(1);
    expect(load[0]?.background).toBe(true);

    await user.click(screen.getByRole('button', { name: it.stations.billModal.settleUnpaid }));

    await waitFor(() => {
      expect(onSettled).toHaveBeenCalled();
    });
    const settle = requests.filter((r) => r.url === '/api/sessions/sess-9/settle');
    expect(settle).toHaveLength(1);
    expect(settle[0]?.background).toBe(false);
    expect(settle[0]?.csrf).toBe('csrf-qa');
  });
});
