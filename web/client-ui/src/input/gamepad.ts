// Lettura del controller con la Gamepad API del browser: funzioni pure, nessun hook di sistema (piano 059, par. 5.2).
// Req: FE-05, FE-07, AG-11
import { GAMEPAD_DEADZONE, REPEAT_DELAY_MS, REPEAT_INTERVAL_MS } from '../config';
import type { NavAction } from './actions';

/** Indici della mappatura `standard` della Gamepad API (W3C), uguale per XInput e DualSense/DualShock. */
const BUTTON_A = 0;
const BUTTON_B = 1;
const BUTTON_LB = 4;
const BUTTON_RB = 5;
const BUTTON_START = 9;
const DPAD_UP = 12;
const DPAD_DOWN = 13;
const DPAD_LEFT = 14;
const DPAD_RIGHT = 15;
const AXIS_LEFT_X = 0;
const AXIS_LEFT_Y = 1;

/** Ordine fisso degli ingressi logici: a parità di lettura le azioni escono in quest'ordine. */
const INPUTS: readonly NavAction[] = [
  'up',
  'down',
  'left',
  'right',
  'confirm',
  'back',
  'prevSection',
  'nextSection',
  'menu',
];

/** Solo le direzioni si ripetono se tenute premute. */
const REPEATING: ReadonlySet<NavAction> = new Set<NavAction>(['up', 'down', 'left', 'right']);

/**
 * Controller utilizzabili: collegati, con mappatura `standard` e senza nessuna voce esclusa nell'`id`
 * (confronto senza maiuscole; le voci vuote si ignorano, altrimenti escluderebbero tutto). FE-07.
 */
export function selectGamepads(
  pads: readonly (Gamepad | null)[],
  excluded: readonly string[],
): Gamepad[] {
  const needles = excluded.map((e) => e.trim().toLowerCase()).filter((e) => e.length > 0);
  return pads.filter((pad): pad is Gamepad => {
    if (pad === null || !pad.connected || pad.mapping !== 'standard') {
      return false;
    }
    const id = pad.id.toLowerCase();
    return !needles.some((needle) => id.includes(needle));
  });
}

function isPressed(pad: Gamepad, index: number): boolean {
  return pad.buttons[index]?.pressed === true;
}

function axis(pad: Gamepad, index: number): number {
  return pad.axes[index] ?? 0;
}

/** Ingressi logici attivi su un controller, con la mappatura standard. */
export function activeInputs(pad: Gamepad): Set<NavAction> {
  const active = new Set<NavAction>();
  const x = axis(pad, AXIS_LEFT_X);
  const y = axis(pad, AXIS_LEFT_Y);
  if (isPressed(pad, DPAD_UP) || y < -GAMEPAD_DEADZONE) active.add('up');
  if (isPressed(pad, DPAD_DOWN) || y > GAMEPAD_DEADZONE) active.add('down');
  if (isPressed(pad, DPAD_LEFT) || x < -GAMEPAD_DEADZONE) active.add('left');
  if (isPressed(pad, DPAD_RIGHT) || x > GAMEPAD_DEADZONE) active.add('right');
  if (isPressed(pad, BUTTON_A)) active.add('confirm');
  if (isPressed(pad, BUTTON_B)) active.add('back');
  if (isPressed(pad, BUTTON_LB)) active.add('prevSection');
  if (isPressed(pad, BUTTON_RB)) active.add('nextSection');
  if (isPressed(pad, BUTTON_START)) active.add('menu');
  return active;
}

interface InputState {
  /** Prossimo istante in cui una direzione tenuta si ripete. */
  nextRepeatAt: number;
  /** Premuto già prima di un `reset()`: nessuna azione finché non viene rilasciato. */
  blocked: boolean;
}

export interface GamepadReader {
  /** Legge i controller (già filtrati con `selectGamepads`) all'istante `now` (ms) e restituisce le azioni. */
  read(pads: readonly Gamepad[], now: number): NavAction[];
  /** Dopo una ripresa: ciò che è premuto alla prossima lettura vale come "già visto" fino al rilascio. */
  reset(): void;
}

/**
 * Lettore con memoria: azione solo sul fronte di pressione, direzioni ripetute dopo `REPEAT_DELAY_MS`
 * e poi ogni `REPEAT_INTERVAL_MS`; più controller sommati (qualunque controller può navigare).
 */
export function createGamepadReader(): GamepadReader {
  const held = new Map<NavAction, InputState>();
  let resetPending = true;

  return {
    read(pads, now) {
      const active = new Set<NavAction>();
      for (const pad of pads) {
        for (const input of activeInputs(pad)) {
          active.add(input);
        }
      }

      const blockAll = resetPending;
      resetPending = false;
      const actions: NavAction[] = [];

      for (const input of INPUTS) {
        const state = held.get(input);
        if (!active.has(input)) {
          held.delete(input);
          continue;
        }
        if (state === undefined) {
          held.set(input, { nextRepeatAt: now + REPEAT_DELAY_MS, blocked: blockAll });
          if (!blockAll) {
            actions.push(input);
          }
          continue;
        }
        if (state.blocked || !REPEATING.has(input)) {
          continue;
        }
        if (now >= state.nextRepeatAt) {
          actions.push(input);
          state.nextRepeatAt += REPEAT_INTERVAL_MS;
          // Dopo una pausa lunga tra due letture non si recuperano le ripetizioni perse.
          if (state.nextRepeatAt <= now) {
            state.nextRepeatAt = now + REPEAT_INTERVAL_MS;
          }
        }
      }
      return actions;
    },
    reset() {
      held.clear();
      resetPending = true;
    },
  };
}
