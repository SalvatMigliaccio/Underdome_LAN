// Memoria del movimento inverso (piano 068, Q110 = B): giù e poi su (o viceversa) torna all'elemento di partenza.
// Req: FE-05
import { afterEach, describe, expect, it, vi } from 'vitest';
import type { UiSounds } from '../audio/uiSounds';
import {
  createNavigationController,
  ROOT_SCOPE,
  type NavigationController,
} from './navigationController';

type Box = readonly [number, number, number, number];

/** Home a 1920 × 1080 con 6 giochi (sezione "games") e 5 app (sezione "apps"), come nel par. 5.1 del piano. */
function homeBoxes(): [string, string, Box][] {
  const list: [string, string, Box][] = [];
  for (let i = 0; i < 6; i++) {
    list.push([
      String(i + 1).padStart(2, '0'),
      'games',
      [96 + (i % 4) * 440, 260 + Math.floor(i / 4) * 472, 408, 440],
    ]);
  }
  for (let i = 0; i < 5; i++) {
    list.push([`app${String(i + 1)}`, 'apps', [96 + i * 284, 1296, 260, 96]]);
  }
  return list;
}

interface Harness {
  nav: NavigationController;
  disabled: Set<string>;
  focused: () => string | null;
  unregister: (id: string) => void;
  register: (id: string) => void;
}

const sounds: UiSounds = { play: vi.fn(), unlock: vi.fn() };
const unregisters = new Map<string, () => void>();

afterEach(() => {
  for (const off of unregisters.values()) off();
  unregisters.clear();
  document.body.innerHTML = '';
});

async function setup(): Promise<Harness> {
  const nav = createNavigationController({ sounds });
  const disabled = new Set<string>();
  const boxes = homeBoxes();
  const register = (id: string) => {
    const found = boxes.find(([b]) => b === id);
    if (found === undefined) throw new Error(id);
    const [, section, [left, top, width, height]] = found;
    const element = document.createElement('button');
    element.getBoundingClientRect = () => ({
      left,
      top,
      width,
      height,
      x: left,
      y: top,
      right: left + width,
      bottom: top + height,
      toJSON: () => ({}),
    });
    document.body.append(element);
    unregisters.set(
      id,
      nav.register({
        id,
        section,
        scope: ROOT_SCOPE,
        element,
        autoFocus: id === '01',
        isDisabled: () => disabled.has(id),
        confirm: () => undefined,
      }),
    );
  };
  for (const [id] of boxes) register(id);
  await Promise.resolve();
  return {
    nav,
    disabled,
    focused: () => nav.getFocusedId(),
    register,
    unregister: (id) => {
      unregisters.get(id)?.();
      unregisters.delete(id);
    },
  };
}

describe('FE-05 memoria del movimento inverso (piano 068, Q110)', () => {
  it('giù da 03 a 06, poi su torna a 03', async () => {
    const { nav, focused } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    expect(focused()).toBe('06');
    nav.dispatch('up');
    expect(focused()).toBe('03');
  });

  it('viceversa: su dall’app 4 a 06, poi giù torna all’app 4 (non all’app 3)', async () => {
    const { nav, focused } = await setup();
    nav.hover('app4');
    nav.dispatch('up');
    expect(focused()).toBe('06');
    nav.dispatch('down');
    expect(focused()).toBe('app4');
  });

  it('giù da 03 a 06, destra (non si muove), poi su segue la regola normale: 02', async () => {
    const { nav, focused } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    expect(nav.dispatch('right')).toBe(false);
    expect(focused()).toBe('06');
    nav.dispatch('up');
    expect(focused()).toBe('02');
  });

  it('il ritorno vale una volta sola: giù, su, su non risale oltre la riga 1', async () => {
    const { nav, focused } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    nav.dispatch('up');
    expect(focused()).toBe('03');
    expect(nav.dispatch('up')).toBe(false);
    nav.dispatch('down');
    expect(focused()).toBe('06');
  });

  it('il cambio di sezione azzera la memoria', async () => {
    const { nav, focused } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    nav.dispatch('nextSection');
    expect(focused()).toBe('app1');
    nav.dispatch('prevSection');
    expect(focused()).toBe('06');
    nav.dispatch('up');
    expect(focused()).toBe('02');
  });

  it('il mouse azzera la memoria', async () => {
    const { nav, focused } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    nav.hover('01');
    nav.hover('06');
    nav.dispatch('up');
    expect(focused()).toBe('02');
  });

  it('un ambito modale aperto e chiuso azzera la memoria', async () => {
    const { nav, focused } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    nav.pushScope('modal');
    nav.popScope('modal');
    expect(focused()).toBe('06');
    nav.dispatch('up');
    expect(focused()).toBe('02');
  });

  it('la riparazione del focus azzera la memoria', async () => {
    const { nav, focused, register, unregister } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    unregister('06');
    register('06');
    await Promise.resolve();
    expect(focused()).toBe('06');
    nav.dispatch('up');
    expect(focused()).toBe('02');
  });

  it('se l’elemento di partenza non è più navigabile si segue la regola normale', async () => {
    const { nav, focused, disabled } = await setup();
    nav.hover('03');
    nav.dispatch('down');
    disabled.add('03');
    nav.dispatch('up');
    expect(focused()).toBe('02');
  });
});
