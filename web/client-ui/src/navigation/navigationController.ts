// Stato unico della navigazione spaziale, senza React: elementi a fuoco, sezioni, ambiti modali, gestori di
// `back`/`menu` (piano 059, par. 5.4). Il focus è il focus DOM vero, con `data-focused` per gli stili.
// Memoria del movimento inverso (piano 068, Q110 = B): giù e poi su (o viceversa) torna all'elemento di partenza.
// Req: FE-05, FE-06
import type { UiSounds } from '../audio/uiSounds';
import { isDirection, type Direction, type NavAction } from '../input/actions';
import { findNext, sameRow, type Candidate } from './findNext';

export const ROOT_SCOPE = 'root';

export type HandledAction = 'back' | 'menu';

export interface FocusableRegistration {
  id: string;
  section: string;
  scope: string;
  element: HTMLElement;
  autoFocus: boolean;
  isDisabled: () => boolean;
  confirm: () => void;
}

interface Entry extends FocusableRegistration {
  order: number;
}

interface Handler {
  scope: string;
  action: HandledAction;
  run: () => void;
  order: number;
}

/** Ultimo spostamento verticale riuscito, per tornare indietro con il movimento inverso (Q110). */
interface VerticalMove {
  dir: 'up' | 'down';
  from: string;
  to: string;
}

const isVertical = (dir: Direction): dir is 'up' | 'down' => dir === 'up' || dir === 'down';

interface ScopeFrame {
  id: string;
  /** Elemento a fuoco prima dell'apertura, a cui tornare alla chiusura. */
  previousFocus: string | null;
}

export interface NavigationController {
  register(registration: FocusableRegistration): () => void;
  pushScope(id: string): void;
  popScope(id: string): void;
  registerHandler(scope: string, action: HandledAction, run: () => void): () => void;
  /** Esegue un'azione logica; `true` se qualcosa l'ha gestita. */
  dispatch(action: NavAction): boolean;
  /** Mouse sopra un elemento: gli dà il focus. */
  hover(id: string): void;
  /** Clic su un elemento: focus e conferma. */
  click(id: string): void;
  /** L'elemento ha ricevuto il focus DOM per altre vie (per esempio Tab). */
  domFocused(id: string): void;
  /** Con un gioco in primo piano nessuna azione, nessun suono (FE-04). */
  setPaused(value: boolean): void;
  readonly getFocusedId: () => string | null;
  readonly subscribe: (listener: () => void) => () => void;
}

export interface NavigationControllerOptions {
  sounds: UiSounds;
}

export function createNavigationController(
  options: NavigationControllerOptions,
): NavigationController {
  const entries = new Map<string, Entry>();
  const handlers: Handler[] = [];
  const scopes: ScopeFrame[] = [];
  const listeners = new Set<() => void>();
  /** Ultimo elemento a fuoco per sezione, per LB/RB. */
  const lastBySection = new Map<string, string>();
  let focusedId: string | null = null;
  /** Sezione dell'ultimo elemento a fuoco, per riparare il focus se l'elemento sparisce. */
  let focusedSection: string | null = null;
  let counter = 0;
  let repairQueued = false;
  let paused = false;
  /** Azzerata da ogni cambio di focus che non sia uno spostamento verticale, e da ogni apertura o chiusura di ambito. */
  let lastMove: VerticalMove | null = null;

  const activeScope = (): string => scopes.at(-1)?.id ?? ROOT_SCOPE;

  /** Elementi navigabili nell'ambito attivo, in ordine di registrazione. */
  function candidates(): Entry[] {
    const scope = activeScope();
    return [...entries.values()]
      .filter((e) => e.scope === scope && !e.isDisabled())
      .sort((a, b) => a.order - b.order);
  }

  function notify(): void {
    for (const listener of listeners) {
      listener();
    }
  }

  function applyFocus(entry: Entry | null, playSound: boolean): boolean {
    lastMove = null;
    const previous = focusedId === null ? undefined : entries.get(focusedId);
    if (entry === null) {
      if (previous !== undefined) {
        delete previous.element.dataset.focused;
      }
      if (focusedId !== null) {
        focusedId = null;
        notify();
      }
      return false;
    }
    const changed = focusedId !== entry.id;
    if (previous !== undefined && previous !== entry) {
      delete previous.element.dataset.focused;
    }
    focusedId = entry.id;
    focusedSection = entry.section;
    lastBySection.set(entry.section, entry.id);
    entry.element.dataset.focused = 'true';
    if (typeof document === 'undefined' || document.activeElement !== entry.element) {
      entry.element.focus({ preventScroll: true });
    }
    // jsdom non implementa scrollIntoView.
    if (typeof entry.element.scrollIntoView === 'function') {
      entry.element.scrollIntoView({ block: 'nearest' });
    }
    if (changed) {
      if (playSound && !paused) {
        options.sounds.play('focus');
      }
      notify();
    }
    return changed;
  }

  function focusedEntry(): Entry | undefined {
    return focusedId === null ? undefined : entries.get(focusedId);
  }

  /** Il focus è valido se l'elemento esiste ed è nell'ambito attivo; altrimenti lo ripara (5.4). */
  function ensureFocus(): void {
    const current = focusedEntry();
    const scope = activeScope();
    if (current?.scope === scope && !current.isDisabled()) {
      if (current.element.dataset.focused !== 'true') {
        applyFocus(current, false);
      }
      return;
    }
    const list = candidates();
    const replacement =
      list.find((e) => e.id === focusedId) ??
      list.find((e) => e.section === focusedSection) ??
      list.find((e) => e.autoFocus) ??
      list[0] ??
      null;
    applyFocus(replacement, false);
  }

  function queueRepair(): void {
    if (repairQueued) {
      return;
    }
    repairQueued = true;
    queueMicrotask(() => {
      repairQueued = false;
      ensureFocus();
    });
  }

  function move(dir: Direction): boolean {
    const memory = lastMove;
    lastMove = null;
    const current = focusedEntry();
    const list = candidates();
    if (current?.scope !== activeScope()) {
      const first = list.find((e) => e.autoFocus) ?? list[0];
      return first === undefined ? false : applyFocus(first, true);
    }
    const others: Candidate[] = list
      .filter((e) => e !== current)
      .map((e) => ({ id: e.id, rect: e.element.getBoundingClientRect() }));
    const currentRect = current.element.getBoundingClientRect();
    let nextId = findNext(currentRect, others, dir);
    // Q110: movimento inverso dell'ultimo spostamento verticale e partenza ancora nella riga di arrivo → si torna lì.
    if (
      nextId !== null &&
      memory !== null &&
      isVertical(dir) &&
      memory.dir !== dir &&
      memory.to === current.id
    ) {
      const arrival = others.find((c) => c.id === nextId);
      const origin = others.find((c) => c.id === memory.from);
      if (
        arrival !== undefined &&
        origin !== undefined &&
        sameRow(arrival.rect, origin.rect) &&
        !sameRow(currentRect, origin.rect)
      ) {
        nextId = origin.id;
      }
    }
    const next = nextId === null ? undefined : entries.get(nextId);
    if (next === undefined) {
      return false;
    }
    const moved = applyFocus(next, true);
    if (moved && isVertical(dir)) {
      lastMove = { dir, from: current.id, to: next.id };
    }
    return moved;
  }

  function switchSection(step: -1 | 1): boolean {
    const list = candidates();
    const sections: string[] = [];
    for (const e of list) {
      if (!sections.includes(e.section)) {
        sections.push(e.section);
      }
    }
    const current = focusedEntry();
    const index = current === undefined ? -1 : sections.indexOf(current.section);
    const target = index === -1 ? sections[0] : sections[index + step];
    if (target === undefined) {
      return false;
    }
    const remembered = lastBySection.get(target);
    const entry =
      list.find((e) => e.id === remembered && e.section === target) ??
      list.find((e) => e.section === target);
    return entry === undefined ? false : applyFocus(entry, true);
  }

  function runHandler(action: HandledAction): boolean {
    const scope = activeScope();
    const handler = handlers
      .filter((h) => h.scope === scope && h.action === action)
      .reduce<Handler | undefined>(
        (last, h) => (last === undefined || h.order > last.order ? h : last),
        undefined,
      );
    if (handler === undefined) {
      return false;
    }
    options.sounds.play(action === 'back' ? 'back' : 'confirm');
    handler.run();
    return true;
  }

  function confirm(entry: Entry): boolean {
    if (entry.isDisabled()) {
      return false;
    }
    options.sounds.play('confirm');
    entry.confirm();
    return true;
  }

  return {
    register(registration) {
      const entry: Entry = { ...registration, order: counter++ };
      entries.set(entry.id, entry);
      queueRepair();
      return () => {
        // Un elemento nuovo con lo stesso id può essersi già registrato: si toglie solo questo.
        if (entries.get(entry.id) === entry) {
          entries.delete(entry.id);
        }
        delete entry.element.dataset.focused;
        queueRepair();
      };
    },
    pushScope(id) {
      lastMove = null;
      scopes.push({ id, previousFocus: focusedId });
      ensureFocus();
    },
    popScope(id) {
      let index = scopes.length - 1;
      while (index >= 0 && scopes[index]?.id !== id) {
        index--;
      }
      if (index === -1) {
        return;
      }
      lastMove = null;
      const [frame] = scopes.splice(index, 1);
      const previous = frame?.previousFocus == null ? undefined : entries.get(frame.previousFocus);
      if (previous?.scope === activeScope() && !previous.isDisabled()) {
        applyFocus(previous, false);
      } else {
        ensureFocus();
      }
    },
    registerHandler(scope, action, run) {
      const handler: Handler = { scope, action, run, order: counter++ };
      handlers.push(handler);
      return () => {
        const index = handlers.indexOf(handler);
        if (index !== -1) {
          handlers.splice(index, 1);
        }
      };
    },
    dispatch(action) {
      if (paused) {
        return false;
      }
      if (isDirection(action)) {
        return move(action);
      }
      switch (action) {
        case 'confirm': {
          const current = focusedEntry();
          return current?.scope === activeScope() ? confirm(current) : false;
        }
        case 'prevSection':
          return switchSection(-1);
        case 'nextSection':
          return switchSection(1);
        case 'back':
        case 'menu':
          return runHandler(action);
      }
    },
    hover(id) {
      const entry = entries.get(id);
      if (paused || entry?.scope !== activeScope() || entry.isDisabled()) {
        return;
      }
      applyFocus(entry, true);
    },
    click(id) {
      const entry = entries.get(id);
      if (paused || entry?.scope !== activeScope()) {
        return;
      }
      options.sounds.unlock();
      applyFocus(entry, false);
      confirm(entry);
    },
    domFocused(id) {
      const entry = entries.get(id);
      if (entry !== undefined && focusedId !== id && entry.scope === activeScope()) {
        applyFocus(entry, false);
      }
    },
    setPaused(value) {
      paused = value;
    },
    getFocusedId: () => focusedId,
    subscribe(listener) {
      listeners.add(listener);
      return () => {
        listeners.delete(listener);
      };
    },
  };
}
