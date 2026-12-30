// Schermata provvisoria M4 (piano 043, criteri 4, 5, 9).
import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it } from 'vitest';
import { createShellBridge, type ShellBridge } from '../bridge/shellBridge';
import { diagnostics } from '../i18n/diagnostics';
import { it as text } from '../i18n/it';
import { createFakeWebView, type FakeWebView } from '../test/fakeWebView';
import { ITEM_ID, sampleSnapshot, sampleTick } from '../test/sampleSnapshot';
import { DiagnosticsScreen } from './DiagnosticsScreen';

const t = diagnostics;
let bridge: ShellBridge | undefined;

afterEach(() => {
  bridge?.dispose();
});

async function setup(snapshot = sampleSnapshot()): Promise<FakeWebView> {
  const webview = createFakeWebView();
  bridge = createShellBridge(webview);
  render(<DiagnosticsScreen bridge={bridge} />);
  const last = webview.lastSent();
  act(() => {
    webview.receive({
      type: 'shellInfo',
      mediaBaseUrl: 'https://media.underdome.example/',
      protocolVersion: 1,
    });
    webview.receive({ type: 'snapshot', requestId: last.requestId, snapshot });
  });
  await screen.findByText('Fortnite');
  return webview;
}

const reply = (
  webview: FakeWebView,
  outcome: 'Accepted' | 'Rejected' | 'Failed',
  errorCode: string | null,
) => {
  act(() => {
    webview.receive({
      type: 'result',
      requestId: webview.lastSent().requestId,
      outcome,
      errorCode,
    });
  });
};

describe('TR-07 / CV-03 schermata provvisoria di diagnostica', () => {
  it('mostra intestazione provvisoria, postazione, stato e "Il tempo parte con il primo gioco"', async () => {
    await setup();
    expect(screen.getByRole('heading', { level: 1, name: t.title })).toBeInTheDocument();
    expect(screen.getByText('3 · PC 3')).toBeInTheDocument();
    expect(screen.getByText(text.stationStates.SessionOpen)).toBeInTheDocument();
    expect(screen.getByText(t.serverOnline)).toBeInTheDocument();
    expect(screen.getByText(t.timeNotStarted)).toBeInTheDocument();
    expect(screen.getByRole('img', { name: t.coverAlt('Fortnite') })).toHaveAttribute(
      'src',
      'https://media.underdome.example/abc.png',
    );
  });

  it('mostra tempo e importo dai valori dell’agente (667 -> 6,67 €)', async () => {
    const webview = await setup();
    act(() => {
      webview.receive({
        type: 'sessionTick',
        tick: sampleTick({ timeStarted: true, effectiveSeconds: 3725, estimatedAmountCents: 667 }),
      });
    });
    expect(screen.getByTestId('elapsed')).toHaveTextContent('01:02:05');
    expect(screen.getByTestId('amount').textContent.replace(/\s/g, ' ')).toBe('6,67 €');
    expect(screen.queryByText(t.timeNotStarted)).not.toBeInTheDocument();
  });

  it('"Richiedi accesso" invia requestAccess e mostra l’esito Rejected con il codice', async () => {
    const user = userEvent.setup();
    const webview = await setup();
    await user.click(screen.getByRole('button', { name: t.requestAccess }));
    expect(webview.lastSent().type).toBe('requestAccess');
    reply(webview, 'Rejected', 'not-allowed-in-state');
    await waitFor(() => {
      expect(screen.getByTestId('last-outcome')).toHaveTextContent(t.outcomeRejected);
    });
    expect(screen.getByTestId('last-outcome')).toHaveTextContent('not-allowed-in-state');
  });

  it('"Avvia" e "Chiudi" inviano launchItem/closeItem con l’id della voce', async () => {
    const user = userEvent.setup();
    const webview = await setup();
    await user.click(screen.getByRole('button', { name: `${t.launch} Fortnite` }));
    expect(webview.lastSent()).toMatchObject({ type: 'launchItem', catalogItemId: ITEM_ID });
    reply(webview, 'Accepted', null);
    await waitFor(() => {
      expect(screen.getByTestId('last-outcome')).toHaveTextContent(t.outcomeAccepted);
    });
    await user.click(screen.getByRole('button', { name: `${t.close} Fortnite` }));
    expect(webview.lastSent()).toMatchObject({ type: 'closeItem', catalogItemId: ITEM_ID });
  });

  it('"Annulla richiesta", "Termina sessione" e "Chiama lo staff" inviano i messaggi giusti', async () => {
    const user = userEvent.setup();
    const webview = await setup();
    await user.click(screen.getByRole('button', { name: t.cancelAccessRequest }));
    expect(webview.lastSent().type).toBe('cancelAccessRequest');
    await user.click(screen.getByRole('button', { name: t.endSession }));
    expect(webview.lastSent().type).toBe('endSession');
    reply(webview, 'Failed', 'server-offline');
    await waitFor(() => {
      expect(screen.getByTestId('last-outcome')).toHaveTextContent('server-offline');
    });
    await user.click(screen.getByRole('button', { name: t.callStaff }));
    expect(webview.lastSent().type).toBe('callStaff');
  });

  it('mostra messaggio del gestore, avanzamento dell’avvio e server non collegato', async () => {
    const webview = await setup();
    act(() => {
      webview.receive({
        type: 'showMessage',
        text: 'Chiudiamo tra 10 minuti',
        receivedAt: '2026-12-14T15:00:00+00:00',
      });
      webview.receive({
        type: 'launchProgress',
        catalogItemId: ITEM_ID,
        step: 'Failed',
        errorCode: 'launch-failed',
      });
      webview.receive({ type: 'connectivityChanged', serverOnline: false });
    });
    expect(screen.getByText('Chiudiamo tra 10 minuti')).toBeInTheDocument();
    expect(screen.getByText(/Fortnite: Avvio non riuscito/)).toHaveTextContent('launch-failed');
    expect(screen.getByText(t.serverOffline)).toBeInTheDocument();
  });
});
