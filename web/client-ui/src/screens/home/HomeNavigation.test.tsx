// Navigazione a righe e colonne sulla Home montata (piano 068, par. 7.4), con i rettangoli del par. 5.1.
// Req: FE-05, FE-12
import { act, fireEvent, screen, within } from '@testing-library/react';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import type { ShellCatalogItem } from '../../bridge/protocol';
import { it } from '../../i18n/it';
import { sampleSnapshot, sampleTick } from '../../test/sampleSnapshot';
import { flush, mountStation, type Station } from '../../test/stationHarness';

const t = it.home;

const game = (n: number): ShellCatalogItem => ({
  id: `00000000-0000-4000-8000-00000000000${String(n)}`,
  name: `Gioco ${String(n)}`,
  kind: 'Game',
  launcher: 'Epic',
  description: `Descrizione ${String(n)}`,
  coverFileName: null,
  logoFileName: null,
  row: 'games',
  sortOrder: n,
});

const app = (n: number): ShellCatalogItem => ({
  ...game(n),
  id: `00000000-0000-4000-8000-0000000000a${String(n)}`,
  name: `App ${String(n)}`,
  kind: 'App',
  launcher: 'None',
  row: 'apps',
});

const catalog = [1, 2, 3, 4, 5, 6].map(game).concat([1, 2, 3, 4, 5].map(app));

type Box = [number, number, number, number];

/** Rettangolo dalla posizione nel DOM: card (ingrandita se a fuoco, FE-12), riquadro, voce del menu sessione. */
function boxOf(element: HTMLElement): Box {
  const grid = element.closest('.home__grid');
  if (grid !== null) {
    const i = Array.from(grid.querySelectorAll('button')).indexOf(element as HTMLButtonElement);
    const left = 96 + (i % 4) * 440;
    const top = 260 + Math.floor(i / 4) * 472;
    return element.dataset.focused === 'true'
      ? [left - 8.16, top - 20.8, 424.32, 457.6]
      : [left, top, 408, 440];
  }
  const tiles = element.closest('.home__tiles');
  if (tiles !== null) {
    const i = Array.from(tiles.querySelectorAll('button')).indexOf(element as HTMLButtonElement);
    return [96 + (i % 6) * 284, 1296 + Math.floor(i / 6) * 120, 260, 96];
  }
  const menu = element.closest('.session-menu__items');
  if (menu !== null) {
    const i = Array.from(menu.querySelectorAll('button')).indexOf(element as HTMLButtonElement);
    return [600, 400 + i * 100, 720, 80];
  }
  return [-1000, -1000, 0, 0];
}

let station: Station | undefined;

beforeEach(() => {
  vi.spyOn(HTMLElement.prototype, 'getBoundingClientRect').mockImplementation(function (
    this: HTMLElement,
  ) {
    const [left, top, width, height] = boxOf(this);
    return {
      left,
      top,
      width,
      height,
      x: left,
      y: top,
      right: left + width,
      bottom: top + height,
      toJSON: () => ({}),
    };
  });
});

afterEach(() => {
  station?.bridge.dispose();
  station = undefined;
  vi.restoreAllMocks();
});

async function mount(): Promise<void> {
  station = await mountStation(
    sampleSnapshot({
      state: 'SessionOpen',
      stationNumber: 4,
      catalog,
      session: sampleTick({ timeStarted: true, effectiveSeconds: 600, isEstimate: false }),
    }),
  );
}

const key = (k: string) => {
  act(() => {
    fireEvent.keyDown(window, { key: k });
  });
};

const button = (name: string) => screen.getByRole('button', { name: new RegExp(`${name}(?!\\d)`) });
const focused = () => document.activeElement;
function activeSection(): HTMLElement {
  const topbar = document.querySelector<HTMLElement>('.topbar');
  if (topbar === null) throw new Error('barra mancante');
  return within(topbar).getByRole('button', { current: true });
}

describe('FE-05 / FE-12 navigazione sulla Home montata (piano 068)', () => {
  test('M1 sinistra da 01: il focus non si muove', async () => {
    await mount();
    expect(focused()).toBe(button('Gioco 1'));
    key('ArrowLeft');
    expect(focused()).toBe(button('Gioco 1'));
  });

  test('M2 giù, giù: 05 poi app 1, con LAUNCHER E APP attiva', async () => {
    await mount();
    key('ArrowDown');
    expect(focused()).toBe(button('Gioco 5'));
    key('ArrowDown');
    expect(focused()).toBe(button('App 1'));
    expect(activeSection()).toHaveTextContent(t.appsSection);
  });

  test('M3 destra × 5 dall’app 1: app 2…5, poi resta sull’app 5', async () => {
    await mount();
    key('ArrowDown');
    key('ArrowDown');
    for (const n of [2, 3, 4, 5, 5]) {
      key('ArrowRight');
      expect(focused()).toBe(button(`App ${String(n)}`));
    }
  });

  test('M4 su dall’app 5 a 06, poi destra non si muove', async () => {
    await mount();
    fireEvent.mouseEnter(button('App 5'));
    key('ArrowUp');
    expect(focused()).toBe(button('Gioco 6'));
    key('ArrowRight');
    expect(focused()).toBe(button('Gioco 6'));
  });

  test('M5 da 06: su, destra, giù → 02, 03, 06', async () => {
    await mount();
    fireEvent.mouseEnter(button('Gioco 6'));
    key('ArrowUp');
    expect(focused()).toBe(button('Gioco 2'));
    key('ArrowRight');
    expect(focused()).toBe(button('Gioco 3'));
    key('ArrowDown');
    expect(focused()).toBe(button('Gioco 6'));
  });

  test('M6 da 04 (ingrandita) giù va a 06', async () => {
    await mount();
    fireEvent.mouseEnter(button('Gioco 4'));
    key('ArrowDown');
    expect(focused()).toBe(button('Gioco 6'));
  });

  test('M7 giù, destra, giù, PagSu, PagGiù: 05, 06, app 3, 06, app 3', async () => {
    await mount();
    const steps: [string, string][] = [
      ['ArrowDown', 'Gioco 5'],
      ['ArrowRight', 'Gioco 6'],
      ['ArrowDown', 'App 3'],
      ['PageUp', 'Gioco 6'],
      ['PageDown', 'App 3'],
    ];
    for (const [k, name] of steps) {
      key(k);
      expect(focused()).toBe(button(name));
    }
  });

  test('M8 menu sessione: giù passa alla voce successiva, sinistra non esce dal menu', async () => {
    await mount();
    key('Escape');
    await flush();
    expect(focused()).toHaveTextContent(it.sessionMenu.home);
    key('ArrowDown');
    expect(focused()).toHaveTextContent(it.sessionMenu.callStaff);
    key('ArrowLeft');
    expect(focused()).toHaveTextContent(it.sessionMenu.callStaff);
  });

  test('Q110 giù da 03 a 06, poi su torna a 03', async () => {
    await mount();
    fireEvent.mouseEnter(button('Gioco 3'));
    key('ArrowDown');
    expect(focused()).toBe(button('Gioco 6'));
    key('ArrowUp');
    expect(focused()).toBe(button('Gioco 3'));
  });

  test('Q110 giù da 03 a 06, destra, poi su segue la regola normale: 02', async () => {
    await mount();
    fireEvent.mouseEnter(button('Gioco 3'));
    key('ArrowDown');
    key('ArrowRight');
    key('ArrowUp');
    expect(focused()).toBe(button('Gioco 2'));
  });
});
