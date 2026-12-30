// Scelta della schermata dallo stato della postazione (piano 060, par. 5.3): funzione pura.
// Req: FE-02, CV-03
import type { StationSnapshot } from '../bridge/protocol';

export type ScreenKind =
  | 'connecting'
  | 'booting'
  | 'maintenance'
  | 'lock'
  | 'home'
  | 'launch'
  | 'sessionEnd'
  | 'unavailable';

/**
 * `launchOpen`: stato dell'avvio aperto dal cliente (`launchState`, piano 062 par. 5.5 e 063 par. 5.1).
 * `agentReachable`: falso con la pipe verso l'agente giù o in attesa della fotografia dopo il ricollegamento
 * (piano 067, par. 5.5): allora "Collegamento in corso", prima di ogni altra regola.
 */
export function screenFor(
  snapshot: StationSnapshot | null,
  launchOpen: boolean,
  agentReachable: boolean,
): ScreenKind {
  if (!agentReachable || snapshot === null) {
    return 'connecting';
  }
  switch (snapshot.state) {
    case 'Off':
    case 'Booting':
      return 'booting';
    case 'Maintenance':
      return 'maintenance';
    case 'Ready':
    case 'AccessRequested':
      return 'lock';
    case 'SessionOpen':
    case 'InGame':
      return launchOpen ? 'launch' : 'home';
    case 'Closing':
    case 'Cleaning':
      return 'sessionEnd';
    case 'Blocked':
      return 'unavailable';
  }
}
