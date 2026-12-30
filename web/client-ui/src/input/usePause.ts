// Pausa del frontend con un gioco in primo piano o la shell nascosta (piano 059, par. 5.6).
// Req: FE-04, NF-03
import { useSyncExternalStore } from 'react';
import type { ForegroundChangedMessage } from '../bridge/protocol';

function subscribeVisibility(onChange: () => void): () => void {
  document.addEventListener('visibilitychange', onChange);
  return () => {
    document.removeEventListener('visibilitychange', onChange);
  };
}

function isHidden(): boolean {
  return document.visibilityState === 'hidden';
}

/** Regola pura: in pausa con il gioco in primo piano, la shell non in primo piano o il documento nascosto. */
export function isPaused(foreground: ForegroundChangedMessage | null, hidden: boolean): boolean {
  if (hidden) {
    return true;
  }
  if (foreground === null) {
    return false;
  }
  return foreground.gameInForeground || !foreground.shellInForeground;
}

/** Senza `foreground` (all'avvio) non è in pausa, salvo documento nascosto. */
export function usePause(foreground: ForegroundChangedMessage | null): boolean {
  const hidden = useSyncExternalStore(subscribeVisibility, isHidden, () => false);
  return isPaused(foreground, hidden);
}
