// Stato della postazione visto dal frontend (piano 043, par. 5.3): fotografia all'avvio e a ogni
// `connectivityChanged`, notifiche applicate in ordine, nuova fotografia su `catalogChanged`.
// Tempo e importo arrivano solo dall'agente: qui non si calcola nulla (TR-07).
// Req: TR-07, FE-09, FE-11, CV-03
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
}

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

  const refresh = useCallback(async (): Promise<void> => {
    snapshotSeq.current += 1;
    const seq = snapshotSeq.current;
    const reply = await bridge.getSnapshot();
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
    });
    void refresh();
    return unsubscribe;
  }, [bridge, refresh]);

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
