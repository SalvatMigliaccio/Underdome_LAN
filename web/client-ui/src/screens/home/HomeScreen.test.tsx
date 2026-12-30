import { act, fireEvent, screen, waitFor, within } from '@testing-library/react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import type { SessionTick, ShellCatalogItem, StationSnapshot } from '../../bridge/protocol';
import { it } from '../../i18n/it';
import { fakePad } from '../../test/fakeGamepad';
import { sampleSnapshot, sampleTick } from '../../test/sampleSnapshot';
import { flush, MEDIA_BASE, mountStation, type Station } from '../../test/stationHarness';

const t = it.home;
const HASH = (c: string) => c.repeat(64);

const game = (n: number, overrides: Partial<ShellCatalogItem> = {}): ShellCatalogItem => ({
  id: `00000000-0000-4000-8000-00000000000${String(n)}`,
  name: `Gioco ${String(n)}`,
  kind: 'Game',
  launcher: 'Epic',
  description: `Descrizione ${String(n)}`,
  coverFileName: null,
  logoFileName: null,
  row: 'games',
  sortOrder: n,
  ...overrides,
});

const app = (n: number, overrides: Partial<ShellCatalogItem> = {}): ShellCatalogItem => ({
  ...game(n),
  id: `00000000-0000-4000-8000-0000000000a${String(n)}`,
  name: `App ${String(n)}`,
  kind: 'App',
  launcher: 'None',
  row: 'apps',
  ...overrides,
});

const catalog = [
  game(1),
  game(2),
  game(3),
  game(4),
  app(1, { name: 'Discord' }),
  app(2, { name: 'Steam', kind: 'Launcher' }),
];

const home = (overrides: Partial<StationSnapshot> = {}) =>
  sampleSnapshot({
    state: 'SessionOpen',
    stationNumber: 4,
    rateCentsPerHour: 300,
    catalog,
    session: sampleTick({
      timeStarted: true,
      effectiveSeconds: 4320,
      estimatedAmountCents: 360,
      isEstimate: false,
    }),
    ...overrides,
  });

let station: Station | undefined;

afterEach(() => {
  station?.bridge.dispose();
  station = undefined;
  Reflect.deleteProperty(navigator, 'getGamepads');
});

async function mount(snapshot: StationSnapshot = home()): Promise<Station> {
  station = await mountStation(snapshot);
  return station;
}

const key = (k: string) => {
  act(() => {
    fireEvent.keyDown(window, { key: k });
  });
};

const card = (name: string) => screen.getByRole('button', { name: new RegExp(name) });
const normalize = (text: string | null | undefined) => (text ?? '').replace(/\s/g, ' ');
function present<T>(value: T | null | undefined): T {
  if (value === null || value === undefined) {
    throw new Error('elemento mancante');
  }
  return value;
}
const topbar = () => present(document.querySelector<HTMLElement>('.topbar'));

describe('FE-02 / FE-09 sezioni e card', () => {
  test('GIOCHI con card numerate 01…04, LAUNCHER E APP con i riquadri, titolo della schermata', async () => {
    await mount();
    expect(screen.getByRole('heading', { level: 1, name: t.title })).toBeInTheDocument();
    const cards = document.querySelectorAll('.game-card');
    expect(
      Array.from(cards).map((c) => c.querySelector('.game-card__number')?.textContent),
    ).toEqual(['01', '02', '03', '04']);
    expect(card('Gioco 1')).toHaveTextContent('EPIC GAMES');
    expect(screen.getByRole('heading', { level: 2, name: t.appsSection })).toBeInTheDocument();
    expect(document.querySelectorAll('.app-tile')).toHaveLength(2);
  });

  test('catalogo vuoto: messaggio', async () => {
    await mount(home({ catalog: [] }));
    expect(screen.getByText(t.emptyCatalog)).toBeInTheDocument();
  });
});

describe('FE-05 focus e sezioni', () => {
  test('all’ingresso focus su "01"; PagGiù al primo riquadro con LAUNCHER E APP attiva; PagSu di nuovo "01"', async () => {
    await mount();
    expect(document.activeElement).toBe(card('Gioco 1'));
    const active = () => within(topbar()).getByRole('button', { current: true });
    expect(active()).toHaveTextContent(t.gamesSection);
    key('PageDown');
    expect(document.activeElement).toBe(card('Discord'));
    expect(active()).toHaveTextContent(t.appsSection);
    key('PageUp');
    expect(document.activeElement).toBe(card('Gioco 1'));
    expect(active()).toHaveTextContent(t.gamesSection);
  });

  test('clic sul titolo di una sezione porta il focus lì', async () => {
    await mount();
    fireEvent.click(within(topbar()).getByRole('button', { name: t.appsSection }));
    expect(document.activeElement).toBe(card('Discord'));
  });
});

describe('FE-12 card a fuoco', () => {
  test('card 2 selezionata con "ENTRA →"; le altre attenuate', async () => {
    await mount();
    fireEvent.mouseEnter(card('Gioco 2'));
    const cards = Array.from(document.querySelectorAll<HTMLElement>('.game-card'));
    expect(cards[1]).toHaveAttribute('data-focused', 'true');
    expect(cards[1]).toHaveClass('game-card--selected');
    expect(within(present(cards[1])).getByText(t.enter)).toBeInTheDocument();
    expect(within(present(cards[1])).getByTestId('sweep')).toBeInTheDocument();
    for (const index of [0, 2, 3]) {
      expect(cards[index]).toHaveClass('game-card--dimmed');
      expect(within(present(cards[index])).queryByText(t.enter)).toBeNull();
    }
    // Focus fuori dalla sezione GIOCHI: nessuna card attenuata.
    key('PageDown');
    expect(document.querySelectorAll('.game-card--dimmed')).toHaveLength(0);
  });

  test('CSS: transizioni solo transform/opacity in --ud-dur, bagliore con opacità, regole di movimento ridotto', () => {
    const css = readFileSync(resolve(process.cwd(), 'src/screens/home/GameCard.css'), 'utf8');
    expect(css).toMatch(
      /transition:\s*transform var\(--ud-dur\) var\(--ud-ease\),\s*opacity var\(--ud-dur\) var\(--ud-ease\);/,
    );
    expect(css).toMatch(/translateY\(-12px\) scale\(1\.04\)/);
    expect(css).not.toMatch(/transition:[^;]*box-shadow/);
    const keyframes = css.match(/@keyframes[\s\S]*?\n}\n/g) ?? [];
    for (const block of keyframes) {
      expect(block).not.toMatch(/box-shadow|border-color|background/);
    }
    expect(css).toMatch(/1\.6s/);
    expect(css).toMatch(/var\(--ud-sweep\)/);
    expect(css).toMatch(/@media \(prefers-reduced-motion: reduce\)[\s\S]*animation: none/);
    const pause = readFileSync(resolve(process.cwd(), 'src/input/pause.css'), 'utf8');
    expect(pause).toMatch(/\.ud-paused \*[\s\S]*animation-play-state: paused/);
  });

  test('movimento ridotto: nessuna linea "scanner" montata', async () => {
    const matchMedia = vi.fn((query: string) => ({
      matches: query.includes('reduce'),
      addEventListener: vi.fn(),
      removeEventListener: vi.fn(),
    }));
    vi.stubGlobal('matchMedia', matchMedia);
    try {
      await mount();
      expect(card('Gioco 1')).toHaveClass('game-card--selected');
      expect(screen.queryByTestId('sweep')).toBeNull();
    } finally {
      vi.unstubAllGlobals();
    }
  });
});

describe('FE-11 copertine', () => {
  test('nome valido dal virtual host; nome non valido o errore di caricamento -> segnaposto col nome', async () => {
    await mount(
      home({
        catalog: [
          game(1, { coverFileName: `${HASH('a')}.png` }),
          game(2, { coverFileName: '../../evil.png' }),
          app(1, { logoFileName: `${HASH('b')}.webp` }),
        ],
      }),
    );
    const img = card('Gioco 1').querySelector('img');
    expect(img).toHaveAttribute('src', `${MEDIA_BASE}${HASH('a')}.png`);
    expect(within(card('Gioco 2')).getByTestId('cover-placeholder')).toHaveTextContent('Gioco 2');
    expect(card('App 1').querySelector('img')).toHaveAttribute(
      'src',
      `${MEDIA_BASE}${HASH('b')}.webp`,
    );
    fireEvent.error(present(img));
    expect(within(card('Gioco 1')).getByTestId('cover-placeholder')).toHaveTextContent('Gioco 1');
  });
});

describe('TR-07 / TR-05 tempo e importo nella barra', () => {
  const bar = () => normalize(topbar().textContent);

  test('tempo partito: 4320 s e 360 c (caso 7) -> "1 h 12 min", "3,60 €"', async () => {
    await mount();
    expect(bar()).toContain('1 h 12 min');
    expect(bar()).toContain('3,60 €');
    expect(bar()).toContain('IMPORTO · 3,00 €/h');
  });

  test('6000 s, 667 c, tariffa 400 (caso 5)', async () => {
    const s = await mount(home({ rateCentsPerHour: 400 }));
    s.receive({
      type: 'sessionTick',
      tick: sampleTick({
        timeStarted: true,
        effectiveSeconds: 6000,
        estimatedAmountCents: 667,
        isEstimate: false,
        isFinal: false,
      }),
    });
    expect(bar()).toContain('1 h 40 min');
    expect(bar()).toContain('6,67 €');
    expect(bar()).toContain('IMPORTO · 4,00 €/h');
  });

  test('prima del primo gioco: "IL TEMPO PARTE CON IL PRIMO GIOCO" e "MINIMO 1,50 €" (Q104)', async () => {
    await mount(home({ session: sampleTick({ timeStarted: false, estimatedAmountCents: 150 }) }));
    expect(bar()).toContain(t.timeStartsWithFirstGame);
    expect(bar()).toContain('MINIMO 1,50 €');
    expect(within(topbar()).queryByText(t.time)).toBeNull();
  });

  test('pausa, stima e offline visibili', async () => {
    const tick: SessionTick = sampleTick({
      timeStarted: true,
      isPaused: true,
      isEstimate: true,
      effectiveSeconds: 60,
    });
    await mount(home({ session: tick, serverOnline: false }));
    expect(bar()).toContain(t.paused);
    expect(bar()).toContain(t.estimate);
    expect(bar()).toContain(t.offline);
  });
});

describe('AG-07 avvio delle voci', () => {
  test('A su un gioco invia launchItem con il solo id e apre lo stato di avvio', async () => {
    const s = await mount();
    key('Enter');
    key('Enter');
    expect(s.sentOf('launchItem')).toHaveLength(1);
    expect(s.sentOf('launchItem')[0]).toEqual({
      type: 'launchItem',
      requestId: expect.any(String) as string,
      catalogItemId: game(1).id,
    });
    await s.reply('Accepted');
    expect(document.querySelector('[data-screen="launch"]')).not.toBeNull();
  });

  test('pipe verso l’agente caduta: l’avvio aperto si chiude, al ritorno si vede la Home (piano 067)', async () => {
    const s = await mount();
    key('Enter');
    await s.reply('Accepted');
    expect(document.querySelector('[data-screen="launch"]')).not.toBeNull();
    s.receive({ type: 'agentLinkChanged', connected: false });
    s.receive({ type: 'agentLinkChanged', connected: true });
    await s.answerSnapshot(home());
    expect(document.querySelector('[data-screen="home"]')).not.toBeNull();
  });

  test('A su Discord (App): "Apertura di Discord…", nessun cambio di schermata', async () => {
    const s = await mount();
    key('PageDown');
    key('Enter');
    await s.reply('Accepted');
    expect(screen.getByRole('status')).toHaveTextContent('Apertura di Discord…');
    expect(document.querySelector('[data-screen="home"]')).not.toBeNull();
  });

  test('esito Rejected/not-installed: testo tradotto, mai il codice', async () => {
    const s = await mount();
    key('Enter');
    await s.reply('Rejected', 'not-installed');
    expect(screen.getByRole('alert')).toHaveTextContent(
      'Gioco non installato su questa postazione',
    );
    expect(document.body.textContent).not.toContain('not-installed');
    expect(document.querySelector('[data-screen="home"]')).not.toBeNull();
  });
});

describe('PN-05 menu sessione', () => {
  test('Start sul controller apre il menu con postazione, tempo e importo', async () => {
    let pads: Gamepad[] = [];
    Object.defineProperty(navigator, 'getGamepads', { value: () => pads, configurable: true });
    await mount();
    await new Promise((r) => setTimeout(r, 50));
    pads = [fakePad({ pressed: [9] })];
    const menu = await screen.findByRole('dialog', { name: it.sessionMenu.title });
    expect(normalize(menu.textContent)).toContain('04');
    expect(normalize(menu.textContent)).toContain('1 h 12 min');
    expect(normalize(menu.textContent)).toContain('3,60 €');
    expect(document.activeElement).toHaveTextContent(it.sessionMenu.home);
  });

  test('clic su "START Menu sessione" apre il menu; B lo chiude', async () => {
    await mount();
    fireEvent.click(screen.getByRole('button', { name: new RegExp(t.legendMenu) }));
    expect(screen.getByRole('dialog', { name: it.sessionMenu.title })).toBeInTheDocument();
    key('Escape');
    await flush();
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(document.activeElement).toBe(card('Gioco 1'));
  });

  test('"Chiama lo staff" invia callStaff e avvisa', async () => {
    const s = await mount();
    key('Escape');
    await flush();
    fireEvent.click(screen.getByRole('button', { name: new RegExp(it.sessionMenu.callStaff) }));
    expect(s.sentOf('callStaff')).toHaveLength(1);
    await s.reply('Accepted');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(screen.getByRole('status')).toHaveTextContent(t.staffCalled);
  });

  test('"Termina sessione" chiede conferma (focus su Annulla) e solo dopo invia endSession una volta', async () => {
    const s = await mount();
    key('Escape');
    await flush();
    fireEvent.mouseEnter(
      screen.getByRole('button', { name: new RegExp(it.sessionMenu.endSession) }),
    );
    key('Enter');
    await flush();
    const confirm = screen.getByRole('dialog', {
      name: new RegExp(it.sessionMenu.endConfirmTitle),
    });
    expect(confirm).toHaveTextContent(it.sessionMenu.endConfirmText);
    expect(document.activeElement).toHaveTextContent(it.dialog.cancel);
    key('Enter');
    await flush();
    expect(s.sentOf('endSession')).toHaveLength(0);
    // Annulla riporta al menu, sulla voce "Termina sessione".
    expect(screen.getByRole('dialog', { name: it.sessionMenu.title })).toBeInTheDocument();
    expect(document.activeElement).toHaveTextContent(it.sessionMenu.endSession);
    key('Enter');
    await flush();
    fireEvent.click(screen.getByRole('button', { name: it.dialog.confirm }));
    await flush();
    expect(s.sentOf('endSession')).toHaveLength(1);
    expect(screen.queryByRole('dialog')).toBeNull();
  });
});

describe('FE-09 catalogo cambiato con la Home aperta', () => {
  test('la voce "03" resta a fuoco anche se diventa "02"', async () => {
    const s = await mount();
    fireEvent.mouseEnter(card('Gioco 3'));
    expect(document.activeElement).toBe(card('Gioco 3'));
    s.receive({ type: 'catalogChanged', catalogVersion: 8 });
    await s.answerSnapshot(home({ catalogVersion: 8, catalog: [game(2), game(3), game(4)] }));
    await waitFor(() => {
      expect(document.activeElement).toBe(card('Gioco 3'));
    });
    expect(card('Gioco 3').querySelector('.game-card__number')).toHaveTextContent('02');
    expect(screen.queryByRole('button', { name: /Gioco 1/ })).toBeNull();
  });
});
