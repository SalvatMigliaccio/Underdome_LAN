// Verifica indipendente di M5 (qa-engineer): casi non coperti dai test degli implementatori.
// - Piano 064 crit. 5 e piano 068 M1: nessun suono dove il controller non fa nulla (spia su Web Audio).
// - Regola 4 di CLAUDE.md / TR-02: il frontend mostra gli importi ricevuti anche se "incoerenti" con la tariffa.
// - Piani 066/067: sequenza reale della shell all'avvio (shellInfo + agentLinkChanged prima del rendering) e finestre
//   di conferma smontate alla caduta della pipe.
// - AG-07: ogni fixture in variants/ e compat/ passa dal validatore; campi in più ammessi (compatibilità in avanti).
// - NF-10 / SC-12: nessun testo letterale nel JSX e nessuna memoria persistente o rete nei sorgenti di produzione.
// Req: FE-04, FE-05, TR-02, TR-07, PN-06, NF-04, AG-07, NF-10, SC-12
import { act, fireEvent, render, screen } from '@testing-library/react';
import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { afterEach, beforeEach, describe, expect, it as test, vi } from 'vitest';
import { StationApp } from '../app/StationApp';
import type { ShellCatalogItem, StationSnapshot } from '../bridge/protocol';
import { createShellBridge, type ShellBridge } from '../bridge/shellBridge';
import { parseIncomingMessage } from '../bridge/validators';
import { AGENT_LINK_DOWN_GRACE_MS, SNAPSHOT_RETRY_MS } from '../config';
import { it } from '../i18n/it';
import { createFakeWebView, type FakeWebView } from '../test/fakeWebView';
import { fakePad } from '../test/fakeGamepad';
import { sampleSnapshot, sampleTick } from '../test/sampleSnapshot';
import { flush, mountStation, type Station } from '../test/stationHarness';

// ---------------------------------------------------------------------------------------------------------------
// Spia su Web Audio: AudioContext finto globale, così i suoni del NavigationProvider reale passano da qui.
// Frequenze dei toni in uiSounds.ts: focus 880 Hz, confirm 660 + 990 Hz, back 330 Hz.
const played: number[] = [];

class FakeAudioContext {
  state: AudioContextState = 'running';
  currentTime = 0;
  destination = {};
  resume(): Promise<void> {
    return Promise.resolve();
  }
  createOscillator() {
    return {
      type: 'sine',
      frequency: {
        setValueAtTime: (hz: number) => {
          played.push(hz);
        },
      },
      connect: () => undefined,
      start: () => undefined,
      stop: () => undefined,
    };
  }
  createGain() {
    return {
      gain: { setValueAtTime: () => undefined, exponentialRampToValueAtTime: () => undefined },
      connect: () => undefined,
    };
  }
}

const FOCUS_HZ = 880;
const CONFIRM_HZ = 660;

let station: Station | undefined;
let pads: Gamepad[] = [];
let gamepadReads = 0;

beforeEach(() => {
  played.length = 0;
  pads = [];
  gamepadReads = 0;
  vi.stubGlobal('AudioContext', FakeAudioContext);
  Object.defineProperty(navigator, 'getGamepads', {
    value: () => {
      gamepadReads += 1;
      return pads;
    },
    configurable: true,
  });
});

afterEach(() => {
  station?.bridge.dispose();
  station = undefined;
  Reflect.deleteProperty(navigator, 'getGamepads');
  vi.unstubAllGlobals();
  vi.useRealTimers();
});

const wait = (ms: number) =>
  act(async () => {
    await new Promise((r) => setTimeout(r, ms));
  });

async function pressAndRelease(button: number): Promise<void> {
  pads = [fakePad({ pressed: [button] })];
  await wait(50);
  pads = [fakePad()];
  await wait(50);
}

const key = (k: string) => {
  act(() => {
    fireEvent.keyDown(window, { key: k });
  });
};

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

const appItem = (n: number): ShellCatalogItem => ({
  ...game(n),
  id: `00000000-0000-4000-8000-0000000000a${String(n)}`,
  name: `App ${String(n)}`,
  kind: 'App',
  launcher: 'None',
  row: 'apps',
});

describe('FE-05 / FE-04 suoni: controllo positivo della spia (piano 059, criterio 7)', () => {
  test('Blocco: A sul controller invia requestAccess e suona "confirm"', async () => {
    station = await mountStation(
      sampleSnapshot({ state: 'Ready', session: null, accessRequest: 'None' }),
    );
    await wait(50);
    await pressAndRelease(0);
    expect(gamepadReads).toBeGreaterThan(0);
    expect(station.sentOf('requestAccess')).toHaveLength(1);
    expect(played).toContain(CONFIRM_HZ);
  });
});

describe('FE-05 / FE-04 nessun suono sulle schermate senza interazione (piano 064, criterio 5)', () => {
  const cases: [string, Partial<StationSnapshot>][] = [
    [
      'Closing',
      {
        state: 'Closing',
        session: sampleTick({
          timeStarted: true,
          isFinal: true,
          isEstimate: false,
          estimatedAmountCents: 150,
        }),
      },
    ],
    ['Cleaning', { state: 'Cleaning', session: null }],
    ['Maintenance', { state: 'Maintenance', session: null }],
  ];
  for (const [name, overrides] of cases) {
    test(`${name}: A, B, Start, frecce e Invio non inviano nulla e non suonano`, async () => {
      station = await mountStation(sampleSnapshot(overrides));
      await wait(50);
      const sentBefore = station.webview.sent.length;
      for (const button of [0, 1, 9, 12, 13, 4, 5]) {
        await pressAndRelease(button);
      }
      for (const k of ['Enter', 'Escape', 'ArrowDown', 'PageDown']) {
        key(k);
      }
      expect(gamepadReads).toBeGreaterThan(0);
      expect(station.webview.sent.length).toBe(sentBefore);
      expect(played).toEqual([]);
    });
  }
});

describe('FE-05 piano 068 M1: sinistra dalla prima card non suona', () => {
  test('ArrowLeft da 01: focus fermo, nessun suono; PagGiù sposta il focus e suona "focus"', async () => {
    station = await mountStation(
      sampleSnapshot({
        state: 'SessionOpen',
        catalog: [game(1), game(2), game(3), game(4), game(5), game(6), appItem(1), appItem(2)],
      }),
    );
    const first = document.activeElement;
    expect(first).toHaveTextContent('Gioco 1');
    played.length = 0;
    key('ArrowLeft');
    expect(document.activeElement).toBe(first);
    expect(played).toEqual([]);
    key('PageDown');
    expect(document.activeElement).toHaveTextContent('App 1');
    expect(played).toEqual([FOCUS_HZ]);
  });
});

// ---------------------------------------------------------------------------------------------------------------
describe('TR-02 / regola 4: importi mostrati così come arrivano, mai ricalcolati dalla tariffa', () => {
  // 3600 s a 3,00 €/h darebbero 300 c: il frontend deve mostrare 1 c, il valore ricevuto.
  const oddTick = sampleTick({
    timeStarted: true,
    effectiveSeconds: 3600,
    estimatedAmountCents: 1,
    isEstimate: false,
  });

  test('Home: barra e menu sessione mostrano 0,01 €', async () => {
    station = await mountStation(
      sampleSnapshot({
        state: 'SessionOpen',
        rateCentsPerHour: 300,
        catalog: [game(1)],
        session: oddTick,
      }),
    );
    const bar = document.querySelector('.topbar');
    expect(bar?.textContent.replace(/\s/g, ' ')).toContain('0,01 €');
    // "3,00 €/h" è la tariffa; un importo di 3,00 € (senza "/h") sarebbe un ricalcolo.
    expect(bar?.textContent.replace(/\s/g, ' ')).not.toMatch(/3,00 €(?!\/h)/);
    expect(bar?.textContent).toContain('1 h 0 min');
    key('Escape');
    await flush();
    const menu = screen.getByRole('dialog', { name: it.sessionMenu.title });
    expect(menu.textContent.replace(/\s/g, ' ')).toContain('0,01 €');
  });

  test('Fine sessione: importo finale 0,01 € del server, non quello della tariffa', async () => {
    station = await mountStation(
      sampleSnapshot({
        state: 'Closing',
        rateCentsPerHour: 300,
        session: { ...oddTick, isFinal: true },
      }),
    );
    const text = document.body.textContent.replace(/\s/g, ' ');
    expect(text).toContain('0,01 €');
    expect(text).toContain('1 h 0 min');
    expect(text).not.toContain(it.sessionEnd.estimateNote);
  });

  test('un sessionTick successivo sostituisce l’importo senza interpolazioni', async () => {
    station = await mountStation(
      sampleSnapshot({
        state: 'SessionOpen',
        rateCentsPerHour: 300,
        catalog: [game(1)],
        session: oddTick,
      }),
    );
    station.receive({
      type: 'sessionTick',
      tick: { ...oddTick, effectiveSeconds: 7200, estimatedAmountCents: 2 },
    });
    await flush();
    const bar = document.querySelector('.topbar')?.textContent.replace(/\s/g, ' ') ?? '';
    expect(bar).toContain('0,02 €');
    expect(bar).toContain('2 h 0 min');
  });
});

// ---------------------------------------------------------------------------------------------------------------
describe('NF-04 sequenza reale della shell (piani 066 + 067)', () => {
  let bridge: ShellBridge | undefined;
  afterEach(() => {
    bridge?.dispose();
    bridge = undefined;
  });

  const screenKind = () => document.querySelector('[data-screen]')?.getAttribute('data-screen');
  const snapshotRequests = (w: FakeWebView) => w.sent.filter((m) => m.type === 'getSnapshot');
  const advance = async (ms: number) => {
    await act(async () => {
      await vi.advanceTimersByTimeAsync(ms);
    });
  };

  test('pagina caricata con l’agente fermo: shellInfo + false prima del rendering, poi true e fotografia', async () => {
    vi.useFakeTimers();
    const webview = createFakeWebView();
    bridge = createShellBridge(webview);
    // OnPageReady della shell: arriva prima che React si iscriva (main.tsx crea il ponte prima del rendering).
    webview.receive({
      type: 'shellInfo',
      mediaBaseUrl: 'https://media.underdome.example/',
      protocolVersion: 1,
    });
    webview.receive({ type: 'agentLinkChanged', connected: false });
    render(<StationApp bridge={bridge} />);
    await flush();
    expect(screenKind()).toBe('connecting');
    expect(screen.queryByText(/POSTAZIONE \d/)).toBeNull();

    // La fotografia del montaggio fallisce (la shell risponde agent-unavailable); si ritenta ogni 3 s.
    const first = snapshotRequests(webview).at(-1);
    act(() => {
      webview.receive({
        type: 'result',
        requestId: first?.requestId,
        outcome: 'Failed',
        errorCode: 'agent-unavailable',
      });
    });
    await flush();
    await advance(SNAPSHOT_RETRY_MS);
    const afterRetry = snapshotRequests(webview).length;
    expect(afterRetry).toBeGreaterThanOrEqual(2);
    expect(screenKind()).toBe('connecting');

    // L'agente torna: true -> nuova fotografia subito; la schermata si sblocca solo alla risposta.
    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: true });
    });
    expect(snapshotRequests(webview).length).toBe(afterRetry + 1);
    expect(screenKind()).toBe('connecting');
    const last = snapshotRequests(webview).at(-1);
    act(() => {
      webview.receive({
        type: 'snapshot',
        requestId: last?.requestId,
        snapshot: sampleSnapshot({ state: 'Ready', session: null, accessRequest: 'None' }),
      });
    });
    await flush();
    expect(screenKind()).toBe('lock');
  });

  test('conferma "Termina sessione" aperta alla caduta: si smonta e al ritorno non riappare, nessun endSession', async () => {
    vi.useFakeTimers();
    const webview = createFakeWebView();
    bridge = createShellBridge(webview);
    render(<StationApp bridge={bridge} />);
    const snap = () => sampleSnapshot({ state: 'SessionOpen', catalog: [game(1)] });
    act(() => {
      webview.receive({
        type: 'snapshot',
        requestId: webview.lastSent().requestId,
        snapshot: snap(),
      });
    });
    await flush();
    key('Escape');
    await flush();
    fireEvent.click(screen.getByRole('button', { name: new RegExp(it.sessionMenu.endSession) }));
    await flush();
    expect(
      screen.getByRole('dialog', { name: new RegExp(it.sessionMenu.endConfirmTitle) }),
    ).toBeInTheDocument();

    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: false });
    });
    await advance(AGENT_LINK_DOWN_GRACE_MS);
    expect(screenKind()).toBe('connecting');
    expect(screen.queryByRole('dialog')).toBeNull();

    act(() => {
      webview.receive({ type: 'agentLinkChanged', connected: true });
    });
    act(() => {
      webview.receive({
        type: 'snapshot',
        requestId: webview.lastSent().requestId,
        snapshot: snap(),
      });
    });
    await flush();
    expect(screenKind()).toBe('home');
    expect(screen.queryByRole('dialog')).toBeNull();
    expect(webview.sent.filter((m) => m.type === 'endSession')).toHaveLength(0);
  });
});

// ---------------------------------------------------------------------------------------------------------------
const fixturesDir = resolve(process.cwd(), '../../tests/fixtures/shell-protocol');
const readJson = (path: string) =>
  JSON.parse(readFileSync(path, 'utf8')) as Record<string, unknown>;

describe('AG-07 fixture di variants/ e compat/ allineate al validatore TypeScript', () => {
  const subFixtures = ['variants', 'compat'].flatMap((folder) =>
    readdirSync(join(fixturesDir, folder))
      .filter((f) => f.endsWith('.json'))
      .map((f) => join(folder, f)),
  );

  test('ci sono fixture nelle sottocartelle', () => {
    expect(subFixtures.length).toBeGreaterThanOrEqual(3);
  });

  test.each(subFixtures)(
    '%s passa da parseIncomingMessage con il tipo del nome del file',
    (path) => {
      const value = readJson(join(fixturesDir, path));
      const fileName = path.split(/[\\/]/).at(-1) ?? '';
      expect(fileName.startsWith(String(value.type))).toBe(true);
      expect(parseIncomingMessage(value)).not.toBeNull();
    },
  );

  test('compatibilità in avanti: campi sconosciuti in coda (agente più nuovo) non fanno scartare i messaggi', () => {
    for (const name of [
      'snapshot',
      'sessionTick',
      'stateChanged',
      'agentLinkChanged',
      'shellInfo',
    ]) {
      const value = readJson(join(fixturesDir, `${name}.json`));
      const extended: Record<string, unknown> = { ...value, futureField: 1 };
      if (name === 'snapshot') {
        extended.snapshot = { ...(value.snapshot as object), futureField: 'x' };
      }
      if (name === 'sessionTick') {
        extended.tick = { ...(value.tick as object), futureField: true };
      }
      expect(parseIncomingMessage(extended), name).not.toBeNull();
    }
  });
});

// ---------------------------------------------------------------------------------------------------------------
const srcDir = resolve(process.cwd(), 'src');

function productionSources(dir: string): { file: string; text: string }[] {
  return readdirSync(dir).flatMap((name) => {
    const full = join(dir, name);
    if (statSync(full).isDirectory()) {
      return ['test', 'qa', 'dev'].includes(name) ? [] : productionSources(full);
    }
    if (
      !/\.(ts|tsx)$/.test(name) ||
      /\.test\.(ts|tsx)$/.test(name) ||
      name === 'mockShellBridge.ts'
    ) {
      return [];
    }
    return [{ file: full.slice(srcDir.length + 1), text: readFileSync(full, 'utf8') }];
  });
}

describe('NF-10 / SC-12 sorgenti di produzione di client-ui', () => {
  const sources = productionSources(srcDir);

  test('ci sono sorgenti da controllare', () => {
    expect(sources.length).toBeGreaterThan(30);
  });

  test('nessun testo visibile letterale nel JSX fuori da i18n (tutte le schermate, non solo input)', () => {
    for (const { file, text } of sources.filter((s) => s.file.endsWith('.tsx'))) {
      const code = text.replace(/\/\/.*$/gm, '').replace(/\/\*[\s\S]*?\*\//g, '');
      // Testo tra due tag JSX, senza espressioni: per esempio <span>Ciao</span>.
      const matches = [...code.matchAll(/<\/?[A-Za-z][^<>]*>\s*([A-Za-zÀ-ÿ][^<>{}=;()]*?)\s*<\//g)];
      expect(
        matches.map((m) => m[1]),
        file,
      ).toEqual([]);
    }
  });

  test('nessun attributo accessibile con testo letterale (aria-label, title, alt)', () => {
    for (const { file, text } of sources.filter((s) => s.file.endsWith('.tsx'))) {
      expect(/\b(aria-label|title|alt|placeholder)="[^"]*[A-Za-zÀ-ÿ]/.test(text), file).toBe(false);
    }
  });

  test('nessuna memoria persistente nel browser né rete diretta (060 §8, SC-12)', () => {
    const forbidden = [
      /localStorage/,
      /sessionStorage/,
      /indexedDB/,
      /document\.cookie/,
      /\bfetch\s*\(/,
      /XMLHttpRequest/,
      /WebSocket/,
      /window\.open\s*\(/,
    ];
    for (const { file, text } of sources) {
      for (const pattern of forbidden) {
        expect(pattern.test(text), `${file} usa ${String(pattern)}`).toBe(false);
      }
    }
  });
});
