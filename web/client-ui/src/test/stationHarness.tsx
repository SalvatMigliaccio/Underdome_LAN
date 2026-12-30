// Montaggio di StationApp con il ponte finto, per i test delle schermate (piani 061–064).
import { act, render } from '@testing-library/react';
import { StationApp } from '../app/StationApp';
import type { StationSnapshot } from '../bridge/protocol';
import { createShellBridge, type ShellBridge } from '../bridge/shellBridge';
import { createFakeWebView, type FakeWebView } from './fakeWebView';

export const MEDIA_BASE = 'https://media.underdome.example/';

export const flush = () =>
  act(async () => {
    for (let i = 0; i < 4; i++) {
      await Promise.resolve();
    }
  });

export interface Station {
  webview: FakeWebView;
  bridge: ShellBridge;
  receive: (message: unknown) => void;
  answerSnapshot: (snapshot: StationSnapshot) => Promise<void>;
  reply: (outcome: 'Accepted' | 'Rejected' | 'Failed', errorCode?: string | null) => Promise<void>;
  sentOf: (type: string) => unknown[];
}

export async function mountStation(snapshot: StationSnapshot): Promise<Station> {
  const webview = createFakeWebView();
  const bridge = createShellBridge(webview);
  render(<StationApp bridge={bridge} />);
  const receive = (message: unknown) => {
    act(() => {
      webview.receive(message);
    });
  };
  const answerSnapshot = async (next: StationSnapshot) => {
    const last = webview.lastSent();
    receive({ type: 'snapshot', requestId: last.requestId, snapshot: next });
    await flush();
  };
  receive({ type: 'shellInfo', mediaBaseUrl: MEDIA_BASE, protocolVersion: 1 });
  await answerSnapshot(snapshot);
  return {
    webview,
    bridge,
    receive,
    answerSnapshot,
    reply: async (outcome, errorCode = null) => {
      const last = webview.lastSent();
      receive({ type: 'result', requestId: last.requestId, outcome, errorCode });
      await flush();
    },
    sentOf: (type) => webview.sent.filter((m) => m.type === type),
  };
}
