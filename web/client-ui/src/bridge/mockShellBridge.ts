// Solo sviluppo (`vite dev` nel browser, fuori da WebView2): finta `window.chrome.webview` che simula l'agente.
// Caricato con import dinamico sotto `import.meta.env.DEV`: non finisce nel pacchetto di produzione (SC-12).
// Non calcola importi: i valori sono fissi, il frontend vero li riceve dall'agente (TR-07).
import type { WebViewPort } from './shellBridge';
import type {
  AccessRequestStatus,
  FrontendToAgentMessage,
  IncomingMessage,
  SessionTick,
  StationSnapshot,
  StationState,
} from './protocol';

const MOCK_SESSION_ID = '00000000-0000-4000-8000-000000000001';
const MOCK_AMOUNT_CENTS = 200;
const MOCK_DELAY_MS = 300;

export function createMockWebView(): WebViewPort {
  const listeners = new Set<(event: { data: unknown }) => void>();
  let state: StationState = 'Ready';
  let access: AccessRequestStatus = 'None';
  let tick: SessionTick | null = null;
  let ticker: ReturnType<typeof setInterval> | undefined;

  const emit = (data: IncomingMessage): void => {
    setTimeout(() => {
      for (const listener of listeners) {
        listener({ data });
      }
    }, MOCK_DELAY_MS);
  };

  const setState = (next: StationState): void => {
    state = next;
    emit({ type: 'stateChanged', state, sessionId: tick?.sessionId ?? null });
  };

  const setAccess = (next: AccessRequestStatus): void => {
    access = next;
    emit({ type: 'accessRequestChanged', status: access });
  };

  const snapshot = (): StationSnapshot => ({
    stationNumber: 1,
    displayName: 'Mock',
    state,
    serverOnline: true,
    session: tick,
    rateCentsPerHour: 400,
    minimumMinutes: 30,
    accessRequest: access,
    catalogVersion: 1,
    catalog: [
      {
        id: '00000000-0000-4000-8000-0000000000a1',
        name: 'Mock Game',
        kind: 'Game',
        launcher: 'Steam',
        description: '',
        coverFileName: null,
        logoFileName: null,
        row: 'Giochi',
        sortOrder: 1,
      },
    ],
    pendingMessage: null,
    excludedInputDevices: [],
  });

  const startTicking = (): void => {
    if (tick === null || ticker !== undefined) {
      return;
    }
    tick = { ...tick, timeStarted: true };
    ticker = setInterval(() => {
      if (tick === null) {
        return;
      }
      tick = {
        ...tick,
        effectiveSeconds: tick.effectiveSeconds + 1,
        asOf: new Date().toISOString(),
      };
      emit({ type: 'sessionTick', tick });
    }, 1_000);
  };

  const handle = (message: FrontendToAgentMessage): void => {
    const accepted = (): void => {
      emit({ type: 'result', requestId: message.requestId, outcome: 'Accepted', errorCode: null });
    };
    const rejected = (): void => {
      emit({
        type: 'result',
        requestId: message.requestId,
        outcome: 'Rejected',
        errorCode: 'not-allowed-in-state',
      });
    };
    switch (message.type) {
      case 'getSnapshot':
        emit({ type: 'snapshot', requestId: message.requestId, snapshot: snapshot() });
        return;
      case 'requestAccess':
        if (state !== 'Ready') {
          rejected();
          return;
        }
        accepted();
        setAccess('Pending');
        setState('AccessRequested');
        setTimeout(() => {
          tick = {
            sessionId: MOCK_SESSION_ID,
            timeStarted: false,
            isPaused: false,
            effectiveSeconds: 0,
            estimatedAmountCents: MOCK_AMOUNT_CENTS,
            isEstimate: true,
            asOf: new Date().toISOString(),
            isFinal: false,
          };
          setAccess('Accepted');
          setState('SessionOpen');
          emit({ type: 'sessionTick', tick });
        }, 1_500);
        return;
      case 'cancelAccessRequest':
        if (access !== 'Pending') {
          rejected();
          return;
        }
        accepted();
        setAccess('Cancelled');
        setState('Ready');
        return;
      case 'launchItem':
        if (state !== 'SessionOpen' && state !== 'InGame') {
          rejected();
          return;
        }
        accepted();
        emit({
          type: 'launchProgress',
          catalogItemId: message.catalogItemId,
          step: 'Requested',
          errorCode: null,
        });
        emit({
          type: 'launchProgress',
          catalogItemId: message.catalogItemId,
          step: 'GameDetected',
          errorCode: null,
        });
        startTicking();
        setState('InGame');
        return;
      case 'closeItem':
        accepted();
        if (state === 'InGame') {
          setState('SessionOpen');
        }
        return;
      case 'endSession':
        if (tick === null) {
          rejected();
          return;
        }
        accepted();
        clearInterval(ticker);
        ticker = undefined;
        setState('Closing');
        return;
      case 'callStaff':
        accepted();
        return;
    }
  };

  return {
    postMessage: (message) => {
      handle(message as FrontendToAgentMessage);
    },
    addEventListener: (_type, listener) => {
      listeners.add(listener);
      emit({ type: 'shellInfo', mediaBaseUrl: '/', protocolVersion: 1 });
      emit({ type: 'agentLinkChanged', connected: true });
    },
    removeEventListener: (_type, listener) => {
      listeners.delete(listener);
    },
  };
}
