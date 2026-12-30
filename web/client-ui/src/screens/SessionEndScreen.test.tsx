// Fine sessione e Manutenzione montate con il ponte finto (piano 064, par. 7). Gli importi sono quelli del server
// (casi obbligatori di billing-rules), qui solo mostrati.
// Req: TR-07, TR-02, PN-06, D-19, SC-06, MN-01, FE-04, FE-05, FE-01, NF-10
import { act, screen } from '@testing-library/react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, describe, expect, it as test } from 'vitest';
import type { SessionTick, StationSnapshot } from '../bridge/protocol';
import { it } from '../i18n/it';
import { fakePad } from '../test/fakeGamepad';
import { sampleSnapshot, sampleTick } from '../test/sampleSnapshot';
import { mountStation, type Station } from '../test/stationHarness';

const t = it.sessionEnd;

let station: Station | undefined;

afterEach(() => {
  station?.bridge.dispose();
  station = undefined;
  Reflect.deleteProperty(navigator, 'getGamepads');
});

const finalTick = (overrides: Partial<SessionTick>): SessionTick =>
  sampleTick({ timeStarted: true, isEstimate: false, isFinal: true, ...overrides });

async function mount(overrides: Partial<StationSnapshot>): Promise<Station> {
  station = await mountStation(sampleSnapshot({ stationNumber: 4, ...overrides }));
  return station;
}

const closing = (tick: SessionTick | null, rateCentsPerHour = 300, minimumMinutes = 30) =>
  mount({ state: 'Closing', session: tick, rateCentsPerHour, minimumMinutes });

const text = () => document.body.textContent.replace(/\s/g, ' ');

describe('TR-07 / TR-02 / PN-06 fine sessione con il conto del server', () => {
  test('caso 1: 20 min, 1,50 €, tariffa 3,00 €/h, minimo 30 minuti, PAGA AL BANCO', async () => {
    await closing(finalTick({ effectiveSeconds: 1200, estimatedAmountCents: 150 }));
    expect(screen.getByRole('heading', { level: 1, name: t.title })).toBeInTheDocument();
    expect(screen.getByText('POSTAZIONE 04')).toBeInTheDocument();
    expect(screen.getByText(t.totalTime)).toBeInTheDocument();
    expect(screen.getByText('20 min')).toBeInTheDocument();
    expect(text()).toContain('1,50 €');
    expect(text()).toContain('Tariffa 3,00 €/h · minimo 30 minuti');
    expect(screen.getByText(t.payAtDesk)).toBeInTheDocument();
    expect(screen.getByText(t.thanks)).toBeInTheDocument();
    expect(screen.queryByText(t.estimateNote)).toBeNull();
  });

  test('caso 2: 20 min, 2,00 €, 4,00 €/h', async () => {
    await closing(finalTick({ effectiveSeconds: 1200, estimatedAmountCents: 200 }), 400);
    expect(screen.getByText('20 min')).toBeInTheDocument();
    expect(text()).toContain('2,00 €');
    expect(text()).toContain('4,00 €/h');
  });

  test('casi 4 e 5: 1 h 40 min con 5,00 € e 6,67 €', async () => {
    const s = await closing(finalTick({ effectiveSeconds: 6000, estimatedAmountCents: 500 }));
    expect(screen.getByText('1 h 40 min')).toBeInTheDocument();
    expect(text()).toContain('5,00 €');
    s.receive({
      type: 'sessionTick',
      tick: finalTick({ effectiveSeconds: 6000, estimatedAmountCents: 667 }),
    });
    expect(text()).toContain('6,67 €');
  });

  test('caso 9: tempo mai partito, 0 min e il minimo 1,50 €', async () => {
    await closing(
      finalTick({ timeStarted: false, effectiveSeconds: 0, estimatedAmountCents: 150 }),
    );
    expect(screen.getByText('0 min')).toBeInTheDocument();
    expect(text()).toContain('1,50 €');
  });

  test('caso 19: 40 min e 2,03 €, nessun arrotondamento nel frontend', async () => {
    await closing(finalTick({ effectiveSeconds: 2430, estimatedAmountCents: 203 }));
    expect(screen.getByText('40 min')).toBeInTheDocument();
    expect(text()).toContain('2,03 €');
  });

  test('tick finale della fixture d’oro (058) arrivato dopo il passaggio a Closing', async () => {
    const s = await closing(
      sampleTick({ timeStarted: true, effectiveSeconds: 5990, estimatedAmountCents: 499 }),
    );
    expect(screen.getByText(t.estimateNote)).toBeInTheDocument();
    const fixture: unknown = JSON.parse(
      readFileSync(
        resolve(
          process.cwd(),
          '../../tests/fixtures/shell-protocol/variants/sessionTick-final.json',
        ),
        'utf8',
      ),
    );
    s.receive(fixture);
    expect(screen.getByText('1 h 40 min')).toBeInTheDocument();
    expect(text()).toContain('5,00 €');
    expect(screen.queryByText(t.estimateNote)).toBeNull();
  });
});

describe('TR-07 conto non ancora definitivo o assente', () => {
  test('tick non finale: importo mostrato con "Importo indicativo…"', async () => {
    await closing(
      sampleTick({ timeStarted: true, effectiveSeconds: 1200, estimatedAmountCents: 150 }),
    );
    expect(text()).toContain('1,50 €');
    expect(screen.getByText(t.estimateNote)).toBeInTheDocument();
  });

  test('nessun tick: solo titolo e PAGA AL BANCO con "Il conto è al banco."', async () => {
    await closing(null);
    expect(screen.getByRole('heading', { level: 1, name: t.title })).toBeInTheDocument();
    expect(screen.getByText(t.payAtDesk)).toBeInTheDocument();
    expect(screen.getByText(t.noBill)).toBeInTheDocument();
    expect(screen.queryByText(t.totalTime)).toBeNull();
    expect(text()).not.toContain('€');
  });
});

describe('D-19 / SC-06 pulizia', () => {
  test('stateChanged Cleaning: PULIZIA IN CORSO, testo sugli account, nessun importo', async () => {
    const s = await closing(finalTick({ effectiveSeconds: 1200, estimatedAmountCents: 150 }));
    s.receive({ type: 'stateChanged', state: 'Cleaning', sessionId: null });
    expect(screen.getByRole('heading', { level: 1, name: t.cleaningTitle })).toBeInTheDocument();
    expect(screen.getByText(t.cleaningText)).toBeInTheDocument();
    expect(screen.getByText(t.cleaningBye)).toBeInTheDocument();
    expect(text()).not.toContain('€');
  });
});

describe('MN-01 manutenzione', () => {
  test('POSTAZIONE IN AGGIORNAMENTO con la barra a strisce, nessun pulsante', async () => {
    await mount({ state: 'Maintenance', session: null });
    expect(
      screen.getByRole('heading', { level: 1, name: it.maintenance.title }),
    ).toBeInTheDocument();
    expect(screen.getByText(it.maintenance.text)).toBeInTheDocument();
    expect(screen.getByText('POSTAZIONE 04')).toBeInTheDocument();
    expect(document.querySelector('.ud-hazard-bar')).not.toBeNull();
    expect(screen.queryAllByRole('button')).toHaveLength(0);
    expect(text()).not.toContain('%');
  });
});

describe('FE-05 / FE-04 nessuna reazione al controller', () => {
  const cases: [string, Partial<StationSnapshot>][] = [
    ['Closing', { state: 'Closing', session: finalTick({ estimatedAmountCents: 150 }) }],
    ['Cleaning', { state: 'Cleaning', session: null }],
    ['Maintenance', { state: 'Maintenance', session: null }],
  ];
  for (const [name, overrides] of cases) {
    test(`${name}: A, B e Start non inviano nulla`, async () => {
      let pads: Gamepad[] = [];
      Object.defineProperty(navigator, 'getGamepads', { value: () => pads, configurable: true });
      const s = await mount(overrides);
      const sentBefore = s.webview.sent.length;
      const html = document.body.innerHTML;
      for (const button of [0, 1, 9]) {
        pads = [fakePad({ pressed: [button] })];
        await act(async () => {
          await new Promise((r) => setTimeout(r, 50));
        });
        pads = [fakePad()];
        await act(async () => {
          await new Promise((r) => setTimeout(r, 50));
        });
      }
      expect(s.webview.sent.length).toBe(sentBefore);
      expect(document.body.innerHTML).toBe(html);
      expect(screen.queryAllByRole('button')).toHaveLength(0);
    });
  }
});

describe('FE-04 / FE-01 animazioni', () => {
  test('la barra a strisce si muove solo con transform ed è ferma con movimento ridotto', () => {
    const css = readFileSync(resolve(__dirname, '../ui/ui.css'), 'utf8');
    const keyframes = css.slice(css.indexOf('@keyframes ud-hazard-run'));
    const block = keyframes.slice(0, keyframes.indexOf('}\n}') + 3);
    expect(block).toContain('transform');
    expect(block).not.toMatch(/\b(left|width|background-position)\s*:/);
    const reduced = css.slice(css.lastIndexOf('@media (prefers-reduced-motion: reduce)'));
    expect(reduced).toContain('.ud-hazard-bar__stripes');
  });
});
