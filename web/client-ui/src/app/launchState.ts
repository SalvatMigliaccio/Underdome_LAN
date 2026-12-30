// Stato dell'avvio aperto dal cliente (piano 062, par. 5.5; dettagli e chiusure nel piano 063, par. 5.1).
// Aperto dopo `launchItem` accettato per una voce `Game`; aggiornato solo dai `launchProgress` della stessa voce.
// Chiusura al ritorno dal gioco (piano 063, par. 5.1): dopo `GameDetected` la shell perde e poi riprende il primo piano.
// Req: AG-07, FE-02, TR-03, FE-04
import { useCallback, useEffect, useReducer } from 'react';
import type { LaunchStep, ShellCatalogItem, StationState } from '../bridge/protocol';
import type { ShellBridge } from '../bridge/shellBridge';

export interface LaunchState {
  item: ShellCatalogItem;
  /** `Date.now()` all'apertura (per i tempi di attesa del 063). */
  startedAt: number;
  lastStep: LaunchStep;
  errorCode: string | null;
  /** Passi ricevuti per questa voce, in ordine (per i passaggi della schermata, piano 063 par. 5.2). */
  seen: readonly LaunchStep[];
  /** La shell è in secondo piano (ultimo `foregroundChanged`). */
  shellAway: boolean;
  /** Il gioco è stato riconosciuto con la shell in secondo piano: al ritorno della shell l'avvio si chiude. */
  awayAfterGame: boolean;
}

export type LaunchAction =
  | { kind: 'start'; item: ShellCatalogItem; now: number }
  | { kind: 'progress'; catalogItemId: string; step: LaunchStep; errorCode: string | null }
  | { kind: 'foreground'; shellInForeground: boolean }
  | { kind: 'clear' };

export function launchReducer(state: LaunchState | null, action: LaunchAction): LaunchState | null {
  switch (action.kind) {
    case 'start':
      // Un nuovo avvio sostituisce il precedente.
      return {
        item: action.item,
        startedAt: action.now,
        lastStep: 'Requested',
        errorCode: null,
        seen: ['Requested'],
        shellAway: false,
        awayAfterGame: false,
      };
    case 'progress':
      if (state?.item.id !== action.catalogItemId) {
        return state;
      }
      return {
        ...state,
        lastStep: action.step,
        errorCode: action.errorCode,
        seen: state.seen.includes(action.step) ? state.seen : [...state.seen, action.step],
        awayAfterGame: state.awayAfterGame || (action.step === 'GameDetected' && state.shellAway),
      };
    case 'foreground':
      if (state === null) {
        return null;
      }
      if (action.shellInForeground) {
        // Il cliente torna dal gioco: si vede la Home.
        return state.awayAfterGame ? null : { ...state, shellAway: false };
      }
      return {
        ...state,
        shellAway: true,
        awayAfterGame: state.awayAfterGame || state.seen.includes('GameDetected'),
      };
    case 'clear':
      return null;
  }
}

/** Stati in cui l'avvio ha senso: uscendo da questi lo stato dell'avvio si chiude. */
export function isSessionState(state: StationState | undefined): boolean {
  return state === 'SessionOpen' || state === 'InGame';
}

export interface LaunchControls {
  launch: LaunchState | null;
  start: (item: ShellCatalogItem) => void;
  clear: () => void;
}

export function useLaunchState(
  bridge: ShellBridge,
  stationState: StationState | undefined,
): LaunchControls {
  const [launch, dispatch] = useReducer(launchReducer, null);

  useEffect(
    () =>
      bridge.subscribe((message) => {
        // Pipe verso l'agente caduta: l'avvio in corso è perso (piano 067, par. 5.4).
        if (message.type === 'agentLinkChanged' && !message.connected) {
          dispatch({ kind: 'clear' });
        }
        if (message.type === 'foregroundChanged') {
          dispatch({ kind: 'foreground', shellInForeground: message.shellInForeground });
        }
        if (message.type === 'launchProgress') {
          dispatch({
            kind: 'progress',
            catalogItemId: message.catalogItemId,
            step: message.step,
            errorCode: message.errorCode,
          });
        }
      }),
    [bridge],
  );

  // Fuori da SessionOpen/InGame l'avvio non vale più: si chiude subito (aggiustamento durante il rendering).
  if (launch !== null && !isSessionState(stationState)) {
    dispatch({ kind: 'clear' });
  }

  const start = useCallback((item: ShellCatalogItem) => {
    dispatch({ kind: 'start', item, now: Date.now() });
  }, []);
  const clear = useCallback(() => {
    dispatch({ kind: 'clear' });
  }, []);

  return { launch: isSessionState(stationState) ? launch : null, start, clear };
}
