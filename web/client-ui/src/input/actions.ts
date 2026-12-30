// Azioni logiche della navigazione: controller, tastiera e mouse si traducono tutti in queste (piano 059, par. 5.1).
// Req: FE-05, FE-06

export type NavAction =
  'up' | 'down' | 'left' | 'right' | 'confirm' | 'back' | 'prevSection' | 'nextSection' | 'menu';

export type Direction = 'up' | 'down' | 'left' | 'right';

export type NavSource = 'gamepad' | 'keyboard';

export function isDirection(action: NavAction): action is Direction {
  return action === 'up' || action === 'down' || action === 'left' || action === 'right';
}
