import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import type { StationSnapshot } from '../bridge/protocol';
import { createShellBridge, type ShellBridge } from '../bridge/shellBridge';
import { AGENT_LINK_DOWN_GRACE_MS } from '../config';
import { it } from '../i18n/it';
import { createFakeWebView, type FakeWebView } from '../test/fakeWebView';
import { fakePad } from '../test/fakeGamepad';
import { sampleSnapshot } from '../test/sampleSnapshot';
import { StationApp } from './StationApp';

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
  });

function setup(): FakeWebView {
  const webview = createFakeWebView();
  bridge = createShellBridge(webview);
  render(<StationApp bridge={bridge} />);
  return webview;
}

async function answerSnapshot(webview: FakeWebView, snapshot: StationSnapshot): Promise<void> {
  const last = webview.lastSent();
  expect(last.type).toBe('getSnapshot');
  act(() => {
    webview.receive({ type: 'snapshot', requestId: last.requestId, snapshot });
  });
  await flush();
}

async function failSnapshot(webview: FakeWebView): Promise<void> {
  const last = webview.lastSent();
  expect(last.type).toBe('getSnapshot');
  act(() => {
    webview.receive({
      type: 'result',
      requestId: last.requestId,
      outcome: 'Failed',
      errorCode: 'agent-unavailable',
    });
  });
  await flush();
}

const snapshotRequests = (webview: FakeWebView) =>
  webview.sent.filter((m) => m.type === 'getSnapshot').length;

describe('FE-02 schermate di stato', () => {
  test('senza fotografia "Collegamento in corso" senza numero; poi lo stato della postazione', async () => {
    const webview = setup();
    expect(screen.getByRole('heading', { name: it.status.connectingTitle })).toBeInTheDocument();
    expect(screen.getByText(it.status.connectingText)).toBeInTheDocument();
    expect(screen.queryByText(/POSTAZIONE \d/)).toBeNull();
    await answerSnapshot(webview, sampleSnapshot({ state: 'Booting', stationNumber: 4 }));
    expect(screen.getByRole('heading', { name: it.status.bootingTitle })).toBeInTheDocument();
    expect(screen.getByText('POSTAZIONE 04')).toBeInTheDocument();
  });

  test('Bloccata -> "Postazione non disponibile"; Pulizia -> "Pulizia in corso" (piano 064)', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'Blocked' }));
    expect(screen.getByRole('heading', { name: it.status.unavailableTitle })).toBeInTheDocument();
    act(() => {
      webview.receive({ type: 'stateChanged', state: 'Cleaning', sessionId: null });
    });
    expect(screen.getByRole('heading', { name: it.sessionEnd.cleaningTitle })).toBeInTheDocument();
    act(() => {
      webview.receive({ type: 'stateChanged', state: 'Ready', sessionId: null });
    });
    expect(
      screen.getByRole('button', { name: new RegExp(it.lock.requestAccess) }),
    ).toBeInTheDocument();
  });
});

describe('FE-09 senza fotografia si ritenta ogni 3 s', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  test('due fallimenti, poi la risposta valida sblocca la schermata', async () => {
    const webview = setup();
    expect(snapshotRequests(webview)).toBe(1);
    await failSnapshot(webview);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_999);
    });
    expect(snapshotRequests(webview)).toBe(1);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(1);
    });
    expect(snapshotRequests(webview)).toBe(2);
    await failSnapshot(webview);
    await act(async () => {
      await vi.advanceTimersByTimeAsync(3_000);
    });
    expect(snapshotRequests(webview)).toBe(3);
    await answerSnapshot(webview, sampleSnapshot({ state: 'Blocked' }));
    expect(screen.getByRole('heading', { name: it.status.unavailableTitle })).toBeInTheDocument();
    await act(async () => {
      await vi.advanceTimersByTimeAsync(9_000);
    });
    expect(snapshotRequests(webview)).toBe(3);
  });

  test('in pausa (gioco in primo piano) i tentativi si fermano', async () => {
    const webview = setup();
    await failSnapshot(webview);
    act(() => {
      webview.receive({
        type: 'foregroundChanged',
        shellInForeground: false,
        gameInForeground: true,
        catalogItemId: null,
      });
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(9_000);
    });
    expect(snapshotRequests(webview)).toBe(1);
    act(() => {
      webview.receive({
        type: 'foregroundChanged',
        shellInForeground: true,
        gameInForeground: false,
        catalogItemId: null,
      });
    });
    await act(async () => {
      await vi.advanceTimersByTimeAsync(3_000);
    });
    expect(snapshotRequests(webview)).toBe(2);
  });
});

describe('AG-03 messaggio del gestore', () => {
  const messageA = {
    type: 'showMessage',
    text: 'Chiudiamo tra 10 minuti',
    receivedAt: '2026-12-14T15:00:00Z',
  };
  const messageB = {
    type: 'showMessage',
    text: 'Pizza arrivata',
    receivedAt: '2026-12-14T15:05:00Z',
  };

  test('si apre, A lo chiude, non si riapre per lo stesso receivedAt, uno nuovo si apre e B lo chiude', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'SessionOpen' }));
    act(() => {
      webview.receive(messageA);
    });
    await flush();
    expect(screen.getByRole('dialog', { name: it.dialog.staffMessageTitle })).toBeInTheDocument();
    expect(screen.getByText(messageA.text)).toBeInTheDocument();
    expect(document.activeElement).toHaveTextContent(it.dialog.ok);

    act(() => {
      fireEvent.keyDown(window, { key: 'Enter' });
    });
    expect(screen.queryByRole('dialog')).toBeNull();

    // Stesso messaggio in una fotografia successiva: non si riapre.
    act(() => {
      webview.receive({ type: 'catalogChanged', catalogVersion: 8 });
    });
    await answerSnapshot(
      webview,
      sampleSnapshot({
        state: 'SessionOpen',
        pendingMessage: { text: messageA.text, receivedAt: messageA.receivedAt },
      }),
    );
    expect(screen.queryByRole('dialog')).toBeNull();

    act(() => {
      webview.receive(messageB);
    });
    await flush();
    expect(screen.getByText(messageB.text)).toBeInTheDocument();
    act(() => {
      fireEvent.keyDown(window, { key: 'Escape' });
    });
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  test('non si mostra su "Collegamento in corso"', async () => {
    const webview = setup();
    act(() => {
      webview.receive(messageA);
    });
    await flush();
    expect(screen.queryByRole('dialog')).toBeNull();
    await answerSnapshot(webview, sampleSnapshot({ state: 'Ready' }));
    expect(screen.getByRole('dialog', { name: it.dialog.staffMessageTitle })).toBeInTheDocument();
  });
});

describe('FE-04 pausa collegata a foregroundChanged', () => {
  test('gioco in primo piano: classe ud-paused sulla radice', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'InGame' }));
    act(() => {
      webview.receive({
        type: 'foregroundChanged',
        shellInForeground: false,
        gameInForeground: true,
        catalogItemId: null,
      });
    });
    expect(document.documentElement).toHaveClass('ud-paused');
    act(() => {
      webview.receive({
        type: 'foregroundChanged',
        shellInForeground: true,
        gameInForeground: false,
        catalogItemId: null,
      });
    });
    expect(document.documentElement).not.toHaveClass('ud-paused');
  });
});

describe('FE-07 elenco dei dispositivi esclusi dalla fotografia', () => {
  test('il volante escluso non chiude il messaggio, un controller Xbox sì', async () => {
    let pads: Gamepad[] = [];
    Object.defineProperty(navigator, 'getGamepads', {
      value: () => pads,
      configurable: true,
    });
    try {
      const webview = setup();
      await answerSnapshot(
        webview,
        sampleSnapshot({
          state: 'SessionOpen',
          excludedInputDevices: ['fanatec'],
          pendingMessage: { text: 'Ciao', receivedAt: '2026-12-14T15:00:00Z' },
        }),
      );
      expect(screen.getByRole('dialog')).toBeInTheDocument();
      await new Promise((r) => setTimeout(r, 50));
      pads = [fakePad({ id: 'Fanatec ClubSport (Vendor: 0eb7)', pressed: [0] })];
      await new Promise((r) => setTimeout(r, 100));
      expect(screen.getByRole('dialog')).toBeInTheDocument();
      pads = [];
      await new Promise((r) => setTimeout(r, 50));
      pads = [fakePad({ pressed: [0] })];
      await waitFor(() => {
        expect(screen.queryByRole('dialog')).toBeNull();
      });
    } finally {
      Reflect.deleteProperty(navigator, 'getGamepads');
    }
  });
});

describe('NF-04 avviso della shell sulla pipe verso l’agente (piano 067)', () => {
  beforeEach(() => {
    vi.useFakeTimers();
  });

  const screenKind = () => document.querySelector('[data-screen]')?.getAttribute('data-screen');
  const down = (webview: FakeWebView) => {
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: false });
    });
  };
  const up = (webview: FakeWebView) => {
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: true });
    });
  };
  const advance = async (ms: number) => {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(ms);
    });
  };

  test('caduta: "Collegamento in corso" con il numero della postazione dopo AGENT_LINK_DOWN_GRACE_MS, senza richieste', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'SessionOpen', stationNumber: 7 }));
    const requests = snapshotRequests(webview);
    down(webview);
    // Durante il ritardo resta la schermata di prima, con la navigazione in pausa (azioni bloccate).
    expect(screenKind()).toBe('home');
    expect(document.documentElement).toHaveClass('ud-paused');
    await advance(AGENT_LINK_DOWN_GRACE_MS - 1);
    expect(screenKind()).toBe('home');
    await advance(1);
    expect(screenKind()).toBe('connecting');
    expect(screen.getByRole('heading', { name: it.status.connectingTitle })).toBeInTheDocument();
    expect(screen.getByText('POSTAZIONE 07')).toBeInTheDocument();
    expect(document.documentElement).not.toHaveClass('ud-paused');
    expect(snapshotRequests(webview)).toBe(requests);
  });

  test('durante il ritardo le azioni del cliente sono bloccate', async () => {
    const webview = setup();
    await answerSnapshot(
      webview,
      sampleSnapshot({ state: 'Ready', session: null, accessRequest: 'None' }),
    );
    down(webview);
    act(() => {
      fireEvent.keyDown(window, { key: 'Enter' });
    });
    expect(webview.sent.filter((m) => m.type === 'requestAccess')).toHaveLength(0);
  });

  test('ricollegamento entro il ritardo: nessun "Collegamento in corso"; fotografia chiesta subito', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'SessionOpen' }));
    down(webview);
    await advance(400);
    const requests = snapshotRequests(webview);
    up(webview);
    expect(snapshotRequests(webview)).toBe(requests + 1);
    await answerSnapshot(webview, sampleSnapshot({ state: 'SessionOpen' }));
    await advance(2_000);
    expect(screenKind()).toBe('home');
    expect(document.documentElement).not.toHaveClass('ud-paused');
  });

  test('ritorno: fotografia chiesta subito, schermata ancora di collegamento, poi quella del nuovo stato', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'SessionOpen' }));
    down(webview);
    await advance(AGENT_LINK_DOWN_GRACE_MS);
    const requests = snapshotRequests(webview);
    up(webview);
    expect(snapshotRequests(webview)).toBe(requests + 1);
    await advance(AGENT_LINK_DOWN_GRACE_MS);
    expect(screenKind()).toBe('connecting');
    await answerSnapshot(webview, sampleSnapshot({ state: 'Ready', session: null }));
    expect(screenKind()).toBe('lock');
  });

  test('fotografia dopo il ritorno fallita: resta il collegamento e si ritenta ogni 3 s', async () => {
    const webview = setup();
    await answerSnapshot(webview, sampleSnapshot({ state: 'SessionOpen' }));
    down(webview);
    await advance(AGENT_LINK_DOWN_GRACE_MS);
    up(webview);
    await failSnapshot(webview);
    const requests = snapshotRequests(webview);
    expect(screenKind()).toBe('connecting');
    await advance(3_000);
    expect(snapshotRequests(webview)).toBe(requests + 1);
    await answerSnapshot(webview, sampleSnapshot({ state: 'Blocked' }));
    expect(screenKind()).toBe('unavailable');
  });

  test('all’avvio senza fotografia il numero non c’è', () => {
    const webview = setup();
    down(webview);
    expect(screenKind()).toBe('connecting');
    expect(screen.queryByText(/POSTAZIONE \d/)).toBeNull();
  });
});
