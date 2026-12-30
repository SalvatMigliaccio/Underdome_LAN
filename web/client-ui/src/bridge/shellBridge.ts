// Ponte tipizzato verso la shell WebView2 (piano 043, par. 5.2). Il frontend parla solo con la shell, mai col server;
// invia solo i 7 tipi ammessi, con requestId, e accetta solo i messaggi agente -> frontend validi (AG-07, SC-01).
// Req: AG-07, SC-01, CV-03
import { REQUEST_TIMEOUT_MS } from '../config';
import {
  ERROR_CODES,
  type AgentLinkChangedMessage,
  type FrontendToAgentMessage,
  type Guid,
  type IncomingMessage,
  type ShellInfoMessage,
  type ShellRequestOutcome,
  type StationSnapshot,
} from './protocol';
import { parseIncomingMessage } from './validators';

/** Interfaccia minima di `window.chrome.webview` usata dal ponte. */
export interface WebViewPort {
  postMessage: (message: unknown) => void;
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
  removeEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
}

declare global {
  interface Window {
    chrome?: { webview?: WebViewPort };
  }
}

export interface RequestOutcome {
  outcome: ShellRequestOutcome;
  errorCode: string | null;
}

export type SnapshotOutcome =
  | { outcome: 'Accepted'; snapshot: StationSnapshot }
  | { outcome: 'Rejected' | 'Failed'; errorCode: string | null };

export type ShellListener = (message: IncomingMessage) => void;

export interface ShellBridge {
  getSnapshot: () => Promise<SnapshotOutcome>;
  requestAccess: () => Promise<RequestOutcome>;
  cancelAccessRequest: () => Promise<RequestOutcome>;
  launchItem: (catalogItemId: Guid) => Promise<RequestOutcome>;
  closeItem: (catalogItemId: Guid) => Promise<RequestOutcome>;
  endSession: () => Promise<RequestOutcome>;
  callStaff: () => Promise<RequestOutcome>;
  /**
   * Notifiche valide in arrivo; l'ultimo `shellInfo` e poi l'ultimo `agentLinkChanged` ricevuti vengono riproposti
   * subito al nuovo ascoltatore.
   */
  subscribe: (listener: ShellListener) => () => void;
  dispose: () => void;
}

type Pending = (message: IncomingMessage | null) => void;

const newRequestId = (): Guid => crypto.randomUUID();

function warnInvalid(data: unknown): void {
  if (import.meta.env.DEV) {
    console.warn('Messaggio della shell scartato', data);
  }
}

/** Ponte quando la shell non c'è (produzione fuori da WebView2): ogni richiesta fallisce con `agent-unavailable`. */
export function createUnavailableBridge(): ShellBridge {
  const failed = (): Promise<RequestOutcome> =>
    Promise.resolve({ outcome: 'Failed', errorCode: ERROR_CODES.agentUnavailable });
  return {
    getSnapshot: () =>
      Promise.resolve({ outcome: 'Failed', errorCode: ERROR_CODES.agentUnavailable }),
    requestAccess: failed,
    cancelAccessRequest: failed,
    launchItem: failed,
    closeItem: failed,
    endSession: failed,
    callStaff: failed,
    subscribe: () => () => undefined,
    dispose: () => undefined,
  };
}

export function createShellBridge(
  webview: WebViewPort | undefined = window.chrome?.webview,
): ShellBridge {
  if (webview === undefined) {
    return createUnavailableBridge();
  }
  const port = webview;
  const pending = new Map<Guid, Pending>();
  const listeners = new Set<ShellListener>();
  let shellInfo: ShellInfoMessage | null = null;
  let agentLink: AgentLinkChangedMessage | null = null;

  const onMessage = (event: { data: unknown }): void => {
    const data = parseIncomingMessage(event.data);
    if (data === null) {
      warnInvalid(event.data);
      return;
    }
    if (data.type === 'shellInfo') {
      shellInfo = data;
    }
    if (data.type === 'agentLinkChanged') {
      agentLink = data;
    }
    if (data.type === 'result' || data.type === 'snapshot') {
      pending.get(data.requestId)?.(data);
    }
    for (const listener of listeners) {
      listener(data);
    }
  };
  port.addEventListener('message', onMessage);

  /** Invia la richiesta e attende `result`/`snapshot` con lo stesso id, o `null` alla scadenza. */
  const send = (message: FrontendToAgentMessage): Promise<IncomingMessage | null> =>
    new Promise((resolve) => {
      const timer = setTimeout(() => {
        pending.delete(message.requestId);
        resolve(null);
      }, REQUEST_TIMEOUT_MS);
      pending.set(message.requestId, (reply) => {
        clearTimeout(timer);
        pending.delete(message.requestId);
        resolve(reply);
      });
      port.postMessage(message);
    });

  const timeout = { outcome: 'Failed', errorCode: ERROR_CODES.timeout } as const;

  const request = async (message: FrontendToAgentMessage): Promise<RequestOutcome> => {
    const reply = await send(message);
    if (reply === null) {
      return timeout;
    }
    if (reply.type === 'result') {
      return { outcome: reply.outcome, errorCode: reply.errorCode };
    }
    // Una fotografia in risposta a un comando non è prevista dal protocollo: la si tratta come esito positivo.
    return { outcome: 'Accepted', errorCode: null };
  };

  return {
    getSnapshot: async () => {
      const reply = await send({ type: 'getSnapshot', requestId: newRequestId() });
      if (reply === null) {
        return timeout;
      }
      if (reply.type === 'snapshot') {
        return { outcome: 'Accepted', snapshot: reply.snapshot };
      }
      if (reply.type === 'result' && reply.outcome !== 'Accepted') {
        return { outcome: reply.outcome, errorCode: reply.errorCode };
      }
      return { outcome: 'Failed', errorCode: null };
    },
    requestAccess: () => request({ type: 'requestAccess', requestId: newRequestId() }),
    cancelAccessRequest: () => request({ type: 'cancelAccessRequest', requestId: newRequestId() }),
    launchItem: (catalogItemId) =>
      request({ type: 'launchItem', requestId: newRequestId(), catalogItemId }),
    closeItem: (catalogItemId) =>
      request({ type: 'closeItem', requestId: newRequestId(), catalogItemId }),
    endSession: () => request({ type: 'endSession', requestId: newRequestId() }),
    callStaff: () => request({ type: 'callStaff', requestId: newRequestId() }),
    subscribe: (listener) => {
      listeners.add(listener);
      if (shellInfo !== null) {
        listener(shellInfo);
      }
      // Ultimo stato della pipe secondo la shell, mandato appena la pagina è pronta (piano 067, par. 5.3).
      if (agentLink !== null) {
        listener(agentLink);
      }
      return () => {
        listeners.delete(listener);
      };
    },
    dispose: () => {
      port.removeEventListener('message', onMessage);
      listeners.clear();
      for (const resolve of pending.values()) {
        resolve(null);
      }
      pending.clear();
    },
  };
}

/**
 * Ponte dell'applicazione: WebView2 se c'è; altrimenti in sviluppo il ponte finto (import dinamico, escluso dal
 * pacchetto di produzione), in produzione il ponte "non disponibile" (piano 043, par. 5.2; SC-12).
 */
export async function loadShellBridge(): Promise<ShellBridge> {
  const webview = window.chrome?.webview;
  if (webview !== undefined) {
    return createShellBridge(webview);
  }
  if (import.meta.env.DEV) {
    const { createMockWebView } = await import('./mockShellBridge');
    return createShellBridge(createMockWebView());
  }
  return createUnavailableBridge();
}
