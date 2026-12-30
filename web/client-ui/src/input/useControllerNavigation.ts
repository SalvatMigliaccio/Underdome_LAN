// L'unico hook di input della postazione: controller (Gamepad API del browser, ciclo requestAnimationFrame) e
// tastiera, tradotti in azioni logiche. Installato una sola volta da NavigationProvider (piano 059, par. 5.5).
// In pausa il ciclo si ferma, la tastiera è ignorata e la radice riceve `ud-paused` (par. 5.6).
// Req: FE-04, FE-05, FE-06, FE-07, NF-03, AG-11
import { useEffect, useRef } from 'react';
import type { NavAction } from './actions';
import { createGamepadReader, selectGamepads } from './gamepad';
import { keyToAction } from './keyboard';
import './pause.css';

export const PAUSED_CLASS = 'ud-paused';

export type GetGamepads = () => readonly (Gamepad | null)[];

export interface ControllerNavigationOptions {
  paused: boolean;
  /** Voci del profilo: un controller il cui `id` ne contiene una non naviga (FE-07, Q102). */
  excludedDevices: readonly string[];
  /** Consegna un'azione; restituisce `true` se qualcosa l'ha gestita. */
  onAction: (action: NavAction) => boolean;
  /** Gesto dell'utente (tasto, puntatore, controller): serve a riattivare l'audio sospeso. */
  onGesture: () => void;
  /** Sostituibile nei test; normalmente `navigator.getGamepads`. */
  getGamepads?: GetGamepads;
}

function browserGamepads(): readonly (Gamepad | null)[] {
  return typeof navigator.getGamepads === 'function' ? navigator.getGamepads() : [];
}

export function useControllerNavigation(options: ControllerNavigationOptions): void {
  const { paused } = options;
  const latest = useRef(options);
  useEffect(() => {
    latest.current = options;
  });

  const readerRef = useRef<ReturnType<typeof createGamepadReader> | null>(null);

  // Classe di pausa sulla radice del documento (ferma animazioni e transizioni CSS).
  useEffect(() => {
    const root = document.documentElement;
    root.classList.toggle(PAUSED_CLASS, paused);
    return () => {
      root.classList.remove(PAUSED_CLASS);
    };
  }, [paused]);

  // Ciclo del controller: gira solo fuori pausa; alla ripresa i pulsanti già premuti non contano.
  useEffect(() => {
    if (paused) {
      return;
    }
    readerRef.current ??= createGamepadReader();
    const reader = readerRef.current;
    reader.reset();
    let frame = 0;
    const tick = (now: number) => {
      const current = latest.current;
      const pads = selectGamepads(
        (current.getGamepads ?? browserGamepads)(),
        current.excludedDevices,
      );
      const actions = reader.read(pads, now);
      if (actions.length > 0) {
        current.onGesture();
      }
      for (const action of actions) {
        current.onAction(action);
      }
      frame = requestAnimationFrame(tick);
    };
    frame = requestAnimationFrame(tick);
    return () => {
      cancelAnimationFrame(frame);
    };
  }, [paused]);

  // Tastiera e puntatore: in pausa gli eventi sono ignorati.
  useEffect(() => {
    if (paused) {
      return;
    }
    const onKeyDown = (event: KeyboardEvent) => {
      const action = keyToAction(event);
      if (action === null) {
        return;
      }
      event.preventDefault();
      const current = latest.current;
      current.onGesture();
      const handled = current.onAction(action);
      // Esc senza nessun gestore di "indietro" apre il menu della schermata (piano 059, par. 5.3; Q100).
      if (!handled && event.key === 'Escape') {
        current.onAction('menu');
      }
    };
    const onPointerDown = () => {
      latest.current.onGesture();
    };
    window.addEventListener('keydown', onKeyDown);
    window.addEventListener('pointerdown', onPointerDown);
    return () => {
      window.removeEventListener('keydown', onKeyDown);
      window.removeEventListener('pointerdown', onPointerDown);
    };
  }, [paused]);
}
