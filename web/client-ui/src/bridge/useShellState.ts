// Stato della postazione visto dal frontend (piano 043, par. 5.3): fotografia all'avvio e a ogni
// `connectivityChanged`, notifiche applicate in ordine, nuova fotografia su `catalogChanged`.
// Tempo e importo arrivano solo dall'agente: qui non si calcola nulla (TR-07).
// Avvisi della shell sulla pipe verso l'agente: `agentLink` e `resyncPending` (piano 067).
// Req: TR-07, FE-09, FE-11, CV-03, NF-04
import { useCallback, useEffect, useMemo, useReducer, useRef } from 'react';
import type {
  AccessRequestStatus,
  ForegroundChangedMessage,
  Guid,
  IncomingMessage,
  LaunchProgressMessage,
  PendingMessage,
  SessionTick,
  StationSnapshot,
} from './protocol';
import { SNAPSHOT_RETRY_MS } from '../config';
import { usePause } from '../input/usePause';
import type { RequestOutcome, ShellBridge } from './shellBridge';

export interface ShellState {
  snapshot: StationSnapshot | null;
  /** Codice dell'ultimo errore nel chiedere la fotografia (es. `agent-unavailable`), null se riuscita. */
  snapshotError: string | null;
  tick: SessionTick | null;
  accessStatus: AccessRequestStatus;
  message: PendingMessage | null;
  launch: LaunchProgressMessage | null;
  foreground: ForegroundChangedMessage | null;
  mediaBaseUrl: string | null;
  /** Pipe shell↔agente secondo la shell: 'unknown' finché non arriva un avviso (shell vecchia o pagina appena aperta). */
  agentLink: AgentLinkState;
  /** Vero dalla caduta della pipe fino alla prima fotografia ricevuta dopo: lo stato in memoria potrebbe essere vecchio. */
  resyncPending: boolean;
}

export type AgentLinkState = 'unknown' | 'up' | 'down';

export interface ShellActions {
  refresh: () => Promise<void>;
  requestAccess: () => Promise<RequestOutcome>;
  cancelAccessRequest: () => Promise<RequestOutcome>;
  launchItem: (catalogItemId: Guid) => Promise<RequestOutcome>;
  closeItem: (catalogItemId: Guid) => Promise<RequestOutcome>;
  endSession: () => Promise<RequestOutcome>;
  callStaff: () => Promise<RequestOutcome>;
}

type Action =
  | { kind: 'snapshot'; snapshot: StationSnapshot }
  | { kind: 'snapshotFailed'; errorCode: string | null }
  | { kind: 'message'; message: IncomingMessage };

const initialState: ShellState = {
  snapshot: null,
  snapshotError: null,
  tick: null,
  accessStatus: 'None',
  message: null,
  launch: null,
  foreground: null,
  mediaBaseUrl: null,
  agentLink: 'unknown',
  resyncPending: false,
};

export function shellStateReducer(state: ShellState, action: Action): ShellState {
  switch (action.kind) {
    case 'snapshot':
      return {
        ...state,
        snapshot: action.snapshot,
        snapshotError: null,
        tick: action.snapshot.session,
        accessStatus: action.snapshot.accessRequest,
        message: action.snapshot.pendingMessage ?? state.message,
        resyncPending: false,
      };
    case 'snapshotFailed':
      return { ...state, snapshotError: action.errorCode ?? 'unknown' };
    case 'message':
      return applyMessage(state, action.message);
  }
}

function applyMessage(state: ShellState, message: IncomingMessage): ShellState {
  switch (message.type) {
    case 'stateChanged':
      return {
        ...state,
        snapshot: state.snapshot && { ...state.snapshot, state: message.state },
        tick: message.sessionId === null ? null : state.tick,
      };
    case 'sessionTick':
      return { ...state, tick: message.tick };
    case 'accessRequestChanged':
      return { ...state, accessStatus: message.status };
    case 'showMessage':
      return { ...state, message: { text: message.text, receivedAt: message.receivedAt } };
    case 'launchProgress':
      return { ...state, launch: message };
    case 'foregroundChanged':
      return { ...state, foreground: message };
    case 'connectivityChanged':
      return {
        ...state,
        snapshot: state.snapshot && { ...state.snapshot, serverOnline: message.serverOnline },
      };
    case 'shellInfo':
      return { ...state, mediaBaseUrl: message.mediaBaseUrl };
    case 'agentLinkChanged':
      // Caduta: niente pausa (con l'agente giù non arrivano `foregroundChanged`) e niente avvio in corso; fotografia
      // e tick restano, ma valgono come vecchi finché non arriva una fotografia nuova (piano 067, par. 5.4).
      return message.connected
        ? { ...state, agentLink: 'up' }
        : { ...state, agentLink: 'down', resyncPending: true, foreground: null, launch: null };
    case 'catalogChanged':
    case 'result':
    case 'snapshot':
      return state;
  }
}

export function useShellState(bridge: ShellBridge): ShellState & { actions: ShellActions } {
  const [state, dispatch] = useReducer(shellStateReducer, initialState);
  // Solo l'ultima fotografia chiesta viene applicata: risposte arrivate fuori ordine sono scartate.
  const snapshotSeq = useRef(0);
  const inFlight = useRef(0);
  // Ultimo stato della pipe visto dal gestore di `subscribe`, dove lo stato di React non è aggiornato.
  const agentLinkRef = useRef<AgentLinkState>('unknown');

  const refresh = useCallback(async (): Promise<void> => {
    snapshotSeq.current += 1;
    const seq = snapshotSeq.current;
    inFlight.current += 1;
    const reply = await bridge.getSnapshot().finally(() => {
      inFlight.current -= 1;
    });
    if (seq !== snapshotSeq.current) {
      return;
    }
    if (reply.outcome === 'Accepted') {
      dispatch({ kind: 'snapshot', snapshot: reply.snapshot });
    } else {
      dispatch({ kind: 'snapshotFailed', errorCode: reply.errorCode });
    }
  }, [bridge]);

  useEffect(() => {
    const unsubscribe = bridge.subscribe((message) => {
      dispatch({ kind: 'message', message });
      if (message.type === 'connectivityChanged' || message.type === 'catalogChanged') {
        void refresh();
      }
      if (message.type === 'agentLinkChanged') {
        const previous = agentLinkRef.current;
        agentLinkRef.current = message.connected ? 'up' : 'down';
        if (!message.connected) {
          // Una fotografia chiesta prima della caduta non si applica più.
          snapshotSeq.current += 1;
        } else if (previous !== 'up') {
          // Ricollegamento (o primo avviso): la shell non chiede più la fotografia, la chiede il frontend (066).
          void refresh();
        }
      }
    });
    void refresh();
    return unsubscribe;
  }, [bridge, refresh]);

  // Fotografia fallita: nuovo tentativo ogni SNAPSHOT_RETRY_MS finché non riesce; fermo in pausa (piano 060, par. 5.1).
  const paused = usePause(state.foreground);
  const failed = state.snapshotError !== null;
  useEffect(() => {
    if (!failed || paused) {
      return;
    }
    const timer = setInterval(() => {
      if (inFlight.current === 0) {
        void refresh();
      }
    }, SNAPSHOT_RETRY_MS);
    return () => {
      clearInterval(timer);
    };
  }, [failed, paused, refresh]);

  const actions = useMemo<ShellActions>(
    () => ({
      refresh,
      requestAccess: () => bridge.requestAccess(),
      cancelAccessRequest: () => bridge.cancelAccessRequest(),
      launchItem: (id) => bridge.launchItem(id),
      closeItem: (id) => bridge.closeItem(id),
      endSession: () => bridge.endSession(),
      callStaff: () => bridge.callStaff(),
    }),
    [bridge, refresh],
  );

  return { ...state, actions };
}
