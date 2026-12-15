// Finta `window.chrome.webview` per i test: registra i messaggi inviati e permette di simulare quelli in arrivo.
import { vi } from 'vitest';
import type { FrontendToAgentMessage } from '../bridge/protocol';
import type { WebViewPort } from '../bridge/shellBridge';

export interface FakeWebView extends WebViewPort {
  sent: FrontendToAgentMessage[];
  postMessage: ReturnType<typeof vi.fn<(message: unknown) => void>>;
  receive(data: unknown): void;
  lastSent(): FrontendToAgentMessage;
}

export function createFakeWebView(): FakeWebView {
  const listeners = new Set<(event: { data: unknown }) => void>();
  const sent: FrontendToAgentMessage[] = [];
  const fake: FakeWebView = {
    sent,
    postMessage: vi.fn((message: unknown) => {
      sent.push(message as FrontendToAgentMessage);
    }),
    addEventListener: (_type, listener) => {
      listeners.add(listener);
    },
    removeEventListener: (_type, listener) => {
      listeners.delete(listener);
    },
    receive: (data) => {
      for (const listener of listeners) {
        listener({ data });
      }
    },
    lastSent: () => {
      const last = sent.at(-1);
      if (last === undefined) {
        throw new Error('Nessun messaggio inviato');
      }
      return last;
    },
  };
  return fake;
}
