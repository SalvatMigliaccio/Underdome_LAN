import { act, fireEvent, render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { StationApp } from '../app/StationApp';
import type { StationSnapshot } from '../bridge/protocol';
import { createShellBridge, type ShellBridge } from '../bridge/shellBridge';
import { ACCESS_OUTCOME_VISIBLE_MS } from '../config';
import { it } from '../i18n/it';
import { createFakeWebView, type FakeWebView } from '../test/fakeWebView';
import { sampleSnapshot } from '../test/sampleSnapshot';

const t = it.lock;
let bridge: ShellBridge | undefined;

afterEach(() => {
  bridge?.dispose();
  bridge = undefined;
  vi.useRealTimers();
});

const flush = () =>
  act(async () => {
    await Promise.resolve();
    await Promise.resolve();
    await Promise.resolve();
  });

const ready = (overrides: Partial<StationSnapshot> = {}) =>
  sampleSnapshot({
    state: 'Ready',
    stationNumber: 4,
    session: null,
    accessRequest: 'None',
    rateCentsPerHour: 300,
    minimumMinutes: 30,
    ...overrides,
  });

async function setup(snapshot: StationSnapshot = ready()): Promise<FakeWebView> {
  const webview = createFakeWebView();
  bridge = createShellBridge(webview);
  render(<StationApp bridge={bridge} />);
  const last = webview.lastSent();
  act(() => {
    webview.receive({ type: 'snapshot', requestId: last.requestId, snapshot });
  });
  await flush();
  return webview;
}

const sentOf = (webview: FakeWebView, type: string) => webview.sent.filter((m) => m.type === type);

const key = (k: string) => {
  act(() => {
    fireEvent.keyDown(window, { key: k });
  });
};

function reply(
  webview: FakeWebView,
  outcome: 'Accepted' | 'Rejected' | 'Failed',
  errorCode: string | null,
) {
  const last = webview.lastSent();
  act(() => {
    webview.receive({ type: 'result', requestId: last.requestId, outcome, errorCode });
  });
}

const receive = (webview: FakeWebView, message: unknown) => {
  act(() => {
    webview.receive(message);
  });
};

const normalize = (text: string | null | undefined) => (text ?? '').replace(/\s/g, ' ');

describe('TR-07 / TR-01 schermata Blocco con la postazione Pronta', () => {
  test('logo, numero, "RICHIEDI ACCESSO" con il focus, tariffa e minimo dalla fotografia', async () => {
    await setup();
    expect(screen.getByRole('img', { name: "Underdome Gamer's Vault" })).toBeInTheDocument();
    expect(screen.getByText('POSTAZIONE 04')).toBeInTheDocument();
    const button = screen.getByRole('button', { name: new RegExp(t.requestAccess) });
    expect(document.activeElement).toBe(button);
    expect(button).toHaveAttribute('data-focused', 'true');
    expect(
      screen.getByText(
        (_, el) => el?.tagName === 'SPAN' && normalize(el.textContent) === '3,00 €/h',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Minimo 30 minuti')).toBeInTheDocument();
    expect(screen.getByText(t.timeStartsWithFirstGame)).toBeInTheDocument();
    expect(screen.getByText(t.hint)).toBeInTheDocument();
  });

  test('tariffa 400 e minimo 45', async () => {
    await setup(ready({ rateCentsPerHour: 400, minimumMinutes: 45 }));
    expect(
      screen.getByText(
        (_, el) => el?.tagName === 'SPAN' && normalize(el.textContent) === '4,00 €/h',
      ),
    ).toBeInTheDocument();
    expect(screen.getByText('Minimo 45 minuti')).toBeInTheDocument();
  });
});

describe('CV-03 / D-08 richiesta di accesso', () => {
  test('tre conferme di fila durante l’attesa inviano una sola requestAccess', async () => {
    const webview = await setup();
    key('Enter');
    key('Enter');
    key('Enter');
    expect(sentOf(webview, 'requestAccess')).toHaveLength(1);
    expect(screen.getByRole('button', { name: new RegExp(t.requestAccess) })).toHaveAttribute(
      'aria-busy',
      'true',
    );
    reply(webview, 'Accepted', null);
    await flush();
    receive(webview, { type: 'accessRequestChanged', status: 'Pending' });
    expect(screen.getByText(t.requestSentTitle)).toBeInTheDocument();
  });

  test('anche il clic invia la richiesta', async () => {
    const webview = await setup();
    fireEvent.click(screen.getByRole('button', { name: new RegExp(t.requestAccess) }));
    expect(sentOf(webview, 'requestAccess')).toHaveLength(1);
  });

  test('richiesta in corso: "RICHIESTA INVIATA"; Esc invia cancelAccessRequest', async () => {
    const webview = await setup();
    receive(webview, { type: 'accessRequestChanged', status: 'Pending' });
    await flush();
    expect(screen.getByText(t.requestSentTitle)).toBeInTheDocument();
    expect(screen.getByText(t.requestSentText)).toBeInTheDocument();
    expect(document.activeElement).toHaveTextContent(t.cancelRequest);
    key('Escape');
    expect(sentOf(webview, 'cancelAccessRequest')).toHaveLength(1);
  });

  test('clic su "(B) Annulla richiesta" invia cancelAccessRequest', async () => {
    const webview = await setup(ready({ state: 'AccessRequested', accessRequest: 'Pending' }));
    fireEvent.click(screen.getByRole('button', { name: t.cancelRequest }));
    expect(sentOf(webview, 'cancelAccessRequest')).toHaveLength(1);
  });

  test('fotografia AccessRequested con accessRequest None: "RICHIESTA INVIATA"', async () => {
    await setup(ready({ state: 'AccessRequested', accessRequest: 'None' }));
    expect(screen.getByText(t.requestSentTitle)).toBeInTheDocument();
  });

  test('Rifiutata: testo proprio e "Richiedi di nuovo" con il focus invia una nuova requestAccess', async () => {
    const webview = await setup();
    receive(webview, { type: 'accessRequestChanged', status: 'Rejected' });
    await flush();
    expect(screen.getByText(t.rejectedTitle)).toBeInTheDocument();
    expect(screen.getByText(t.rejectedText)).toBeInTheDocument();
    expect(document.activeElement).toHaveTextContent(t.retry);
    key('Enter');
    expect(sentOf(webview, 'requestAccess')).toHaveLength(1);
    expect(screen.queryByText(t.rejectedTitle)).toBeNull();
  });

  test('Scaduta: testo proprio senza minuti, poi dopo 10 s torna "RICHIEDI ACCESSO"', async () => {
    vi.useFakeTimers();
    const webview = await setup();
    receive(webview, { type: 'accessRequestChanged', status: 'Expired' });
    expect(screen.getByText(t.expiredTitle)).toBeInTheDocument();
    expect(t.expiredText).not.toMatch(/\d/);
    act(() => {
      vi.advanceTimersByTime(ACCESS_OUTCOME_VISIBLE_MS - 1);
    });
    expect(screen.getByText(t.expiredTitle)).toBeInTheDocument();
    act(() => {
      vi.advanceTimersByTime(1);
    });
    expect(screen.queryByText(t.expiredTitle)).toBeNull();
    expect(screen.getByRole('button', { name: new RegExp(t.requestAccess) })).toBeInTheDocument();
  });

  test('una seconda richiesta rifiutata mostra di nuovo l’esito', async () => {
    vi.useFakeTimers();
    const webview = await setup();
    receive(webview, { type: 'accessRequestChanged', status: 'Rejected' });
    act(() => {
      vi.advanceTimersByTime(ACCESS_OUTCOME_VISIBLE_MS);
    });
    expect(screen.queryByText(t.rejectedTitle)).toBeNull();
    receive(webview, { type: 'accessRequestChanged', status: 'Pending' });
    receive(webview, { type: 'accessRequestChanged', status: 'Rejected' });
    expect(screen.getByText(t.rejectedTitle)).toBeInTheDocument();
  });
});

describe('AG-02 server non raggiungibile', () => {
  test('avviso visibile, il pulsante resta focalizzabile ma non invia nulla', async () => {
    const webview = await setup();
    receive(webview, { type: 'connectivityChanged', serverOnline: false });
    await flush();
    expect(screen.getByRole('alert')).toHaveTextContent(t.serverOffline);
    const button = screen.getByRole('button', { name: new RegExp(t.requestAccess) });
    expect(button).toHaveAttribute('aria-disabled', 'true');
    expect(document.activeElement).toBe(button);
    key('Enter');
    fireEvent.click(button);
    expect(sentOf(webview, 'requestAccess')).toHaveLength(0);
  });
});

describe('NF-10 esito negativo tradotto', () => {
  test('Rejected / rate-limited: testo italiano, mai il codice', async () => {
    const webview = await setup();
    key('Enter');
    reply(webview, 'Rejected', 'rate-limited');
    await flush();
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Troppe richieste: attendi qualche secondo',
    );
    expect(document.body.textContent).not.toContain('rate-limited');
    // Dopo l'esito si può richiedere di nuovo.
    key('Enter');
    expect(sentOf(webview, 'requestAccess')).toHaveLength(2);
  });
});
