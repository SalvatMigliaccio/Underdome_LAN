// Verifica QA indipendente Piano 025: contratto cashApi, casi limite KPI/date/real-time, Unpaid, filtri/CSV, rettifiche PN-09, buchi TR-06 e invarianti statici (PN-06..09, TR-02, TR-06, D-19, PN-15, PN-16, NF-10).

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { PaymentStatus, SessionStatus } from '../../api/types';
import type { PagedSessionsView, SessionSummaryView } from '../../api/types';
import { it } from '../../i18n/it';
import { getTodayDateRome, shiftIsoDate } from '../../lib/format';
import { RealtimeContext } from '../../state/useRealtime';
import {
  createFakeRealtime,
  makeBill,
  makeDailyReport,
  makeSessionDetail,
  makeStation,
} from '../stations/testFixtures';
import { adjustSession, buildExportCsvUrl, getDailyReport, querySessions } from './cashApi';
import { CashPage } from './CashPage';
import { parseEuroToCents } from './parseEuroToCents';
import { SessionDetailModal } from './SessionDetailModal';

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function makeSummary(overrides: Partial<SessionSummaryView> = {}): SessionSummaryView {
  return {
    sessionId: 'sess-qa-1',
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
    paymentStatus: PaymentStatus.Paid,
    paidAt: '2026-12-11T15:20:00Z',
    unresolvedGaps: 0,
    isOverridden: false,
    hasAdjustments: false,
    ...overrides,
  };
}

describe('QA Piano 025 – cashApi contratto REST 1:1 con server (PN-06, PN-07, PN-08, PN-09)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('buildExportCsvUrl costruisce URL coerente con tutti i filtri ed esclude paginazione', () => {
    expect(buildExportCsvUrl()).toBe('/api/sessions/export.csv');
    expect(
      buildExportCsvUrl({
        from: '2026-12-01',
        to: '2026-12-12',
        stationId: 'st-11',
        paymentStatus: 'Unpaid',
      }),
    ).toBe(
      '/api/sessions/export.csv?from=2026-12-01&to=2026-12-12&stationId=st-11&paymentStatus=Unpaid',
    );
  });

  test('getDailyReport, querySessions e adjustSession (incluso clearAmountOverride) inviano parametri esatti', async () => {
    apiClient.setCsrfToken('csrf-qa');
    const calls: { url: string; method: string; body: string | null }[] = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      calls.push({
        url,
        method: init?.method ?? 'GET',
        body: typeof init?.body === 'string' ? init.body : null,
      });
      if (url.startsWith('/api/reports/daily')) {
        return Promise.resolve(jsonResponse(makeDailyReport()));
      }
      if (url.startsWith('/api/sessions/sess-1/adjust')) {
        return Promise.resolve(jsonResponse(makeBill({ sessionId: 'sess-1' })));
      }
      if (url.startsWith('/api/sessions')) {
        return Promise.resolve(jsonResponse({ items: [], totalCount: 0, page: 2, pageSize: 25 }));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    await getDailyReport();
    await getDailyReport('2026-12-10');
    await querySessions({
      from: '2026-12-01',
      to: '2026-12-10',
      stationId: 'st-2',
      paymentStatus: 'Paid',
      page: 2,
      pageSize: 25,
    });
    await adjustSession('sess-1', {
      reason: 'Ripristino calcolo automatico',
      clearAmountOverride: true,
    });

    expect(calls[0]?.url).toBe('/api/reports/daily');
    expect(calls[1]?.url).toBe('/api/reports/daily?date=2026-12-10');
    expect(calls[2]?.url).toBe(
      '/api/sessions?from=2026-12-01&to=2026-12-10&stationId=st-2&paymentStatus=Paid&page=2&pageSize=25',
    );
    expect(calls[3]).toEqual({
      url: '/api/sessions/sess-1/adjust',
      method: 'POST',
      body: JSON.stringify({
        reason: 'Ripristino calcolo automatico',
        clearAmountOverride: true,
      }),
    });
  });
});

describe('QA Piano 025 – Criterio 1 e 2: navigazione date, StationChanged, insoluti precedenti e gestione errori (PN-06, PN-07, D-19)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('naviga giorni con prev/next/Oggi, reagisce a StationChanged e mostra stato vuoto byStation', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const today = getTodayDateRome();
    const prevDay = shiftIsoDate(today, -1);
    const requestedDates: string[] = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.startsWith('/api/reports/daily')) {
        const parsed = new URL(url, 'http://localhost');
        requestedDates.push(parsed.searchParams.get('date') ?? '');
        return Promise.resolve(
          jsonResponse(
            makeDailyReport({
              date: parsed.searchParams.get('date') ?? today,
              byStation: [],
              unpaidSessions: [],
            }),
          ),
        );
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(1)]));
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

    expect(await screen.findByText(it.cash.daily.byStationEmpty)).toBeInTheDocument();
    // UnpaidSessionsCard non deve essere visibile quando unpaidSessions è vuoto
    expect(screen.queryByRole('heading', { name: /CONTI DA INCASSARE/i })).not.toBeInTheDocument();

    // Pulsante giorno precedente
    await user.click(screen.getByRole('button', { name: it.cash.daily.prevDay }));
    await waitFor(() => {
      expect(requestedDates).toContain(prevDay);
    });

    // Pulsante Oggi riporta alla data odierna
    const countBeforeToday = requestedDates.length;
    await user.click(screen.getByRole('button', { name: it.cash.daily.today }));
    await waitFor(() => {
      expect(requestedDates.length).toBeGreaterThan(countBeforeToday);
      expect(requestedDates[requestedDates.length - 1]).toBe(today);
    });

    // Evento real-time StationChanged aggiorna il resoconto
    const countBeforeStationEvent = requestedDates.length;
    act(() => {
      realtime.emit('StationChanged', makeStation(1));
    });
    await waitFor(() => {
      expect(requestedDates.length).toBeGreaterThan(countBeforeStationEvent);
    });
  });

  test('mostra insoluto di giorno precedente con badge e apre dettaglio su click Dettagli', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();

    const oldUnpaid = makeBill({
      sessionId: 'sess-old-unpaid',
      stationNumber: 7,
      openedAt: '2026-12-01T15:00:00Z',
      closedAt: '2026-12-01T15:20:00Z',
      billedSeconds: 1800,
      minimumApplied: true,
      isOverridden: true,
      unresolvedGaps: 2,
      amountCents: 150,
      paymentStatus: PaymentStatus.Unpaid,
    });

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.startsWith('/api/reports/daily')) {
        return Promise.resolve(
          jsonResponse(
            makeDailyReport({
              unpaidSessions: [oldUnpaid],
              unpaidTotalCents: 150,
              unpaidSessionsCount: 1,
            }),
          ),
        );
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([makeStation(7)]));
      }
      if (url === '/api/sessions/sess-old-unpaid') {
        return Promise.resolve(jsonResponse(makeSessionDetail({ bill: oldUnpaid })));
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

    expect(await screen.findByText(it.cash.unpaid.heading(1))).toBeInTheDocument();
    expect(screen.getByText(it.cash.history.badgeMinimum)).toBeInTheDocument();
    expect(screen.getByText(it.cash.history.badgeAdjusted)).toBeInTheDocument();
    expect(screen.getByText(it.cash.history.badgeGaps(2))).toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: it.cash.unpaid.details }));
    expect(await screen.findByRole('dialog')).toBeInTheDocument();
    expect(screen.getByText(it.cash.detailModal.title('07'))).toBeInTheDocument();
  });
});

describe('QA Piano 025 – Criterio 3: filtro stationId, intervallo date invalido, reset filtri e pagina precedente (PN-08)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('filtra per stationId, gestisce intervallo from > to bloccando fetch/CSV e azzera filtri', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const sessionRequests: string[] = [];

    const st1 = makeStation(1, { id: 'station-guid-1', displayName: 'PC 01' });
    const st11 = makeStation(11, { id: 'station-guid-11', displayName: 'Simulatore' });

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url.startsWith('/api/reports/daily')) {
        return Promise.resolve(jsonResponse(makeDailyReport({ unpaidSessions: [] })));
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([st1, st11]));
      }
      if (url.startsWith('/api/sessions')) {
        sessionRequests.push(url);
        const parsed = new URL(url, 'http://localhost');
        const page = Number.parseInt(parsed.searchParams.get('page') ?? '1', 10);
        const data: PagedSessionsView = {
          items: [makeSummary({ sessionId: `sess-p-${String(page)}` })],
          totalCount: 40,
          page,
          pageSize: 20,
        };
        return Promise.resolve(jsonResponse(data));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <RealtimeContext.Provider value={realtime.value}>
        <CashPage />
      </RealtimeContext.Provider>,
    );

    expect(await screen.findByText('Pagina 1 di 2 · 40 sessioni')).toBeInTheDocument();

    // Filtra per postazione 11
    const stationSelect = screen.getByLabelText(it.cash.history.filterStation);
    await user.selectOptions(stationSelect, 'station-guid-11');

    await waitFor(() => {
      const last = sessionRequests[sessionRequests.length - 1] ?? '';
      expect(last).toContain('stationId=station-guid-11');
      expect(last).toContain('page=1');
    });

    const exportLink = screen.getByRole('link', { name: it.cash.history.exportCsv });
    expect(exportLink).toHaveAttribute(
      'href',
      '/api/sessions/export.csv?stationId=station-guid-11',
    );

    // Vai a pagina 2 e poi torna a pagina 1 con Precedente
    await user.click(screen.getByRole('button', { name: it.cash.history.nextPage }));
    expect(await screen.findByText('Pagina 2 di 2 · 40 sessioni')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: it.cash.history.prevPage }));
    expect(await screen.findByText('Pagina 1 di 2 · 40 sessioni')).toBeInTheDocument();

    // Intervallo date non valido (from > to): errore inline, export disabilitato, nessun fetch invalido
    const countBeforeInvalid = sessionRequests.length;
    fireEvent.change(screen.getByLabelText(it.cash.history.filterFrom), {
      target: { value: '2026-12-20' },
    });
    fireEvent.change(screen.getByLabelText(it.cash.history.filterTo), {
      target: { value: '2026-12-10' },
    });

    expect(await screen.findByText(it.cash.history.invalidDateRange)).toBeInTheDocument();
    expect(exportLink).toHaveAttribute('aria-disabled', 'true');
    const invalidCalls = sessionRequests
      .slice(countBeforeInvalid)
      .filter((u) => u.includes('from=2026-12-20') && u.includes('to=2026-12-10'));
    expect(invalidCalls).toHaveLength(0);

    // Azzera filtri ripristina tutto
    await user.click(screen.getByRole('button', { name: it.cash.history.resetFilters }));
    expect(exportLink).toHaveAttribute('href', '/api/sessions/export.csv');
    expect(screen.queryByText(it.cash.history.invalidDateRange)).not.toBeInTheDocument();
  });
});

describe('QA Piano 025 – Criteri 4 e 5: casi negativi rettifiche PN-09, 19,99/0,05/0 e gap billable=true TR-06', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('parseEuroToCents copre tutti gli importi billing-rules, 0, decimali e rifiuta negativi/overflow', () => {
    expect(parseEuroToCents('1,50')).toBe(150);
    expect(parseEuroToCents('2,00')).toBe(200);
    expect(parseEuroToCents('5,00')).toBe(500);
    expect(parseEuroToCents('6,67')).toBe(667);
    expect(parseEuroToCents('3,33')).toBe(333);
    expect(parseEuroToCents('3,60')).toBe(360);
    expect(parseEuroToCents('6,25')).toBe(625);
    expect(parseEuroToCents('19,99')).toBe(1999);
    expect(parseEuroToCents('0,05')).toBe(5);
    expect(parseEuroToCents('0')).toBe(0);
    expect(parseEuroToCents('-0,01')).toBeNull();
    expect(parseEuroToCents('-5')).toBeNull();
    expect(parseEuroToCents('NaN')).toBeNull();
    expect(parseEuroToCents('Infinity')).toBeNull();
    expect(parseEuroToCents('99999999999999999999')).toBeNull();
  });

  test('SessionDetailModal valida motivo < 3 char, nessun campo compilato, importo invalido, invia 19,99 -> 1999 e risolve buco come fatturabile', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-qa');
    const onSessionUpdated = vi.fn();

    const detail = makeSessionDetail({
      bill: makeBill({
        sessionId: 'sess-qa-modal',
        amountCents: 360,
        unresolvedGaps: 1,
        paymentStatus: PaymentStatus.Unpaid,
      }),
      gaps: [
        {
          gapEventId: 'gap-qa-1',
          from: '2026-12-11T14:20:00Z',
          to: '2026-12-11T14:30:00Z',
          resolved: false,
          billable: true,
        },
      ],
    });

    const fetchSpy = vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/sessions/sess-qa-modal' && (!init?.method || init.method === 'GET')) {
        return Promise.resolve(jsonResponse(detail));
      }
      if (url === '/api/sessions/sess-qa-modal/gaps/gap-qa-1/resolve' && init?.method === 'POST') {
        return Promise.resolve(jsonResponse(detail.bill));
      }
      if (url === '/api/sessions/sess-qa-modal/adjust' && init?.method === 'POST') {
        return Promise.resolve(
          jsonResponse({ ...detail.bill, amountCents: 1999, isOverridden: true }),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <SessionDetailModal
        sessionId="sess-qa-modal"
        onClose={vi.fn()}
        onSessionUpdated={onSessionUpdated}
      />,
    );

    expect(await screen.findByText('3,60 €')).toBeInTheDocument();

    // TR-06: click "Includi nel conto" -> { billable: true }
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.gapIncludeBtn }));
    await waitFor(() => {
      const gapCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-qa-modal/gaps/gap-qa-1/resolve' &&
          init?.body === JSON.stringify({ billable: true }),
      );
      expect(gapCall).toBeDefined();
    });

    // Apri form rettifica
    await user.click(screen.getByRole('button', { name: it.cash.detailModal.adjustToggle }));
    const reasonInput = screen.getByLabelText(/Motivo della rettifica/);
    const amountInput = screen.getByLabelText(/Importo rettificato/);
    const submitBtn = screen.getByRole('button', { name: it.cash.detailModal.adjustSubmit });

    // Motivo di 2 caratteri -> bloccato
    await user.type(reasonInput, 'ok');
    await user.click(submitBtn);
    expect(screen.getByText(it.cash.detailModal.adjustReasonTooShort)).toBeInTheDocument();

    // Motivo valido ma nessun campo modificato -> bloccato
    await user.clear(reasonInput);
    await user.type(reasonInput, 'Sconto fedeltà');
    await user.click(submitBtn);
    expect(screen.getByText(it.cash.detailModal.adjustNothingChanged)).toBeInTheDocument();

    // Importo negativo -> bloccato
    await user.type(amountInput, '-2,00');
    await user.click(submitBtn);
    expect(screen.getByText(it.cash.detailModal.adjustAmountInvalid)).toBeInTheDocument();

    // Nessuna chiamata /adjust partita finora
    expect(fetchSpy.mock.calls.some(([u]) => u === '/api/sessions/sess-qa-modal/adjust')).toBe(
      false,
    );

    // Importo "19,99" -> invia esattamente 1999 centesimi (no float drift 1998.9999999999998)
    await user.clear(amountInput);
    await user.type(amountInput, '19,99');
    await user.click(submitBtn);

    await waitFor(() => {
      const adjustCall = fetchSpy.mock.calls.find(
        ([u, init]) =>
          u === '/api/sessions/sess-qa-modal/adjust' &&
          init?.body === JSON.stringify({ reason: 'Sconto fedeltà', amountOverrideCents: 1999 }),
      );
      expect(adjustCall).toBeDefined();
    });
  });
});
