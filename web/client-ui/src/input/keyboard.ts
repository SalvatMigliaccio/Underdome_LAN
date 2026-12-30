// Tastiera in parallelo al controller: stessi tasti, stesse azioni logiche (piano 059, par. 5.3).
// Req: FE-06
import { isDirection, type NavAction } from './actions';

const KEY_ACTIONS: Readonly<Record<string, NavAction>> = {
  ArrowUp: 'up',
  ArrowDown: 'down',
  ArrowLeft: 'left',
  ArrowRight: 'right',
  Enter: 'confirm',
  ' ': 'confirm',
  Escape: 'back',
  PageUp: 'prevSection',
  PageDown: 'nextSection',
};

export interface KeyLike {
  key: string;
  repeat?: boolean;
  altKey?: boolean;
  ctrlKey?: boolean;
  metaKey?: boolean;
}

/**
 * Azione per un tasto, `null` se il tasto non è della navigazione (e allora non si chiama `preventDefault`).
 * Con Alt/Ctrl/Win premuti il tasto non è della navigazione; la ripetizione automatica vale solo per le frecce.
 */
export function keyToAction(event: KeyLike): NavAction | null {
  if (event.altKey === true || event.ctrlKey === true || event.metaKey === true) {
    return null;
  }
  const action = Object.hasOwn(KEY_ACTIONS, event.key) ? KEY_ACTIONS[event.key] : undefined;
  if (action === undefined) {
    return null;
  }
  return event.repeat === true && !isDirection(action) ? null : action;
}
