// Schermata Avvio montata con il ponte finto (piano 063, par. 7).
// Req: TR-03, TR-07, D-07, AG-07, FE-04, FE-05, NF-10
import { act, fireEvent, screen, within } from '@testing-library/react';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { afterEach, describe, expect, it as test } from 'vitest';
import type { LaunchStep, ShellCatalogItem, StationSnapshot } from '../../bridge/protocol';
import { it } from '../../i18n/it';
import { sampleSnapshot, sampleTick } from '../../test/sampleSnapshot';
import { flush, mountStation, type Station } from '../../test/stationHarness';

const t = it.launch;

const fortnite: ShellCatalogItem = {
  id: '00000000-0000-4000-8000-000000000001',
  name: 'Fortnite',
  kind: 'Game',
  launcher: 'Epic',
  description: 'Battle royale',
  coverFileName: null,
  logoFileName: null,
  row: 'games',
  sortOrder: 1,
};

const minecraft: ShellCatalogItem = {
  ...fortnite,
  id: '00000000-0000-4000-8000-000000000002',
  name: 'Minecraft',
  launcher: 'None',
  sortOrder: 2,
};

const home = (timeStarted = false): StationSnapshot =>
  sampleSnapshot({
    state: 'SessionOpen',
    stationNumber: 4,
    catalog: [fortnite, minecraft],
    session: sampleTick({ timeStarted, effectiveSeconds: timeStarted ? 600 : 0 }),
  });

let station: Station | undefined;

afterEach(() => {
  station?.bridge.dispose();
  station = undefined;
});

const key = (k: string) => {
  act(() => {
    fireEvent.keyDown(window, { key: k });
  });
};

/** Home montata, A sulla card a fuoco (Fortnite, o Minecraft con `second`), avvio accettato. */
async function launchGame(options: { timeStarted?: boolean; second?: boolean } = {}) {
  const s = await mountStation(home(options.timeStarted ?? false));
  station = s;
  if (options.second === true) {
    fireEvent.mouseEnter(screen.getByRole('button', { name: /Minecraft/ }));
  }
  key('Enter');
  await s.reply('Accepted');
  return s;
}

const progress = (
  s: Station,
  step: LaunchStep,
  id = fortnite.id,
  errorCode: string | null = null,
) => {
  s.receive({ type: 'launchProgress', catalogItemId: id, step, errorCode });
};

const screenKind = () =>
  document.querySelector<HTMLElement>('.station-app__screen')?.dataset.screen ?? null;

/** Righe dei passaggi come "etichetta|stato". */
function steps(): string[] {
  return Array.from(document.querySelectorAll('.launch-screen__step')).map((row) => {
    const [label, status] = Array.from(row.children).map((c) => c.textContent);
    return `${label ?? ''}|${status ?? ''}`;
  });
}

describe('TR-03 schermata di avvio', () => {
  test('numero, launcher e nome; il tempo non è ancora partito; legenda con B Torna alla home', async () => {
    await launchGame();
    expect(screenKind()).toBe('launch');
    expect(screen.getByText('01 · EPIC GAMES')).toBeInTheDocument();
    expect(screen.getByRole('heading', { level: 1, name: 'FORTNITE' })).toBeInTheDocument();
    expect(screen.getByText(t.timeNotStartedLead)).toBeInTheDocument();
    expect(screen.getByText(t.accountHint)).toBeInTheDocument();
    expect(screen.getByText(new RegExp(t.running))).toBeInTheDocument();
    const legend = document.querySelector<HTMLElement>('.ud-legend');
    if (legend === null) throw new Error('legenda mancante');
    expect(within(legend).getByRole('button', { name: /Torna alla home/ })).toBeInTheDocument();
    expect(legend).toHaveTextContent('POSTAZIONE 04');
    expect(steps()).toEqual([
      `1 · Apertura di Epic Games|${t.stepActive}`,
      `2 · ${t.stepUpdates}|${t.stepWaiting}`,
      `3 · ${t.stepStartGame}|${t.stepWaiting}`,
    ]);
  });

  test('LauncherDetected: FATTO, IN CORSO, IN ATTESA', async () => {
    const s = await launchGame();
    progress(s, 'ProcessStarted');
    progress(s, 'LauncherDetected');
    expect(steps().map((r) => r.split('|')[1])).toEqual([t.stepDone, t.stepActive, t.stepWaiting]);
  });

  test('launcher None: due passaggi, "Apertura del gioco"', async () => {
    const s = await launchGame({ second: true });
    expect(screen.getByRole('heading', { level: 1, name: 'MINECRAFT' })).toBeInTheDocument();
    expect(screen.getByText('02')).toBeInTheDocument();
    progress(s, 'ProcessStarted', minecraft.id);
    expect(steps()).toEqual([
      `1 · ${t.stepOpenGame}|${t.stepDone}`,
      `2 · ${t.stepStartGame}|${t.stepWaiting}`,
    ]);
  });
});

describe('AG-07 launchProgress di altre voci', () => {
  test('non cambiano la schermata', async () => {
    const s = await launchGame();
    const before = steps();
    progress(s, 'GameDetected', minecraft.id);
    progress(s, 'Failed', minecraft.id, 'launch-failed');
    expect(steps()).toEqual(before);
    expect(screen.queryByText(t.started)).toBeNull();
    expect(screen.queryByText(t.failedTitle)).toBeNull();
  });
});

describe('TR-03 / FE-04 gioco avviato', () => {
  test('GameDetected: GIOCO AVVIATO e "Il tempo è partito"; al ritorno nella shell si vede la Home', async () => {
    const s = await launchGame();
    progress(s, 'GameDetected');
    expect(screen.getByText(new RegExp(t.started))).toBeInTheDocument();
    expect(screen.getByText(t.timeStarted)).toBeInTheDocument();
    expect(screen.queryByText(t.timeNotStartedLead)).toBeNull();
    expect(steps().every((r) => r.endsWith(`|${t.stepDone}`))).toBe(true);
    s.receive({
      type: 'foregroundChanged',
      shellInForeground: false,
      gameInForeground: true,
      catalogItemId: fortnite.id,
    });
    expect(document.documentElement).toHaveClass('ud-paused');
    expect(screenKind()).toBe('launch');
    s.receive({
      type: 'foregroundChanged',
      shellInForeground: true,
      gameInForeground: false,
      catalogItemId: null,
    });
    expect(screenKind()).toBe('home');
    expect(s.sentOf('closeItem')).toHaveLength(0);
  });

  test('senza GameDetected ma con il tempo partito nel tick: "Il tempo è partito"', async () => {
    const s = await launchGame();
    s.receive({
      type: 'sessionTick',
      tick: sampleTick({ timeStarted: true, effectiveSeconds: 1, isEstimate: false }),
    });
    expect(screen.getByText(t.timeStarted)).toBeInTheDocument();
    expect(screen.getByText(new RegExp(t.started))).toBeInTheDocument();
  });

  test('tempo già partito prima dell’avvio (secondo gioco): nessun "non è ancora partito" né "avviato" finto', async () => {
    await launchGame({ timeStarted: true });
    expect(screen.queryByText(t.timeNotStartedLead)).toBeNull();
    expect(screen.queryByText(new RegExp(t.started))).toBeNull();
    expect(screen.getByText(new RegExp(t.running))).toBeInTheDocument();
  });
});

describe('TR-03 tempo massimo scaduto', () => {
  test('TimedOut mostra l’avviso; un GameDetected successivo completa i passaggi', async () => {
    const s = await launchGame();
    progress(s, 'LauncherDetected');
    progress(s, 'TimedOut');
    expect(screen.getByText(t.timedOutTitle)).toBeInTheDocument();
    expect(screen.getByText(t.timedOutText)).toBeInTheDocument();
    expect(screenKind()).toBe('launch');
    progress(s, 'GameDetected');
    expect(screen.queryByText(t.timedOutTitle)).toBeNull();
    expect(steps().every((r) => r.endsWith(`|${t.stepDone}`))).toBe(true);
    expect(screen.getByText(t.timeStarted)).toBeInTheDocument();
  });
});

describe('NF-10 / AG-07 avvio non riuscito', () => {
  test('Failed: testo tradotto; A riprova con un nuovo launchItem della stessa voce', async () => {
    const s = await launchGame();
    progress(s, 'Failed', fortnite.id, 'launch-failed');
    await flush();
    expect(screen.getByText(new RegExp(t.failedTitle))).toBeInTheDocument();
    expect(
      screen.getByText('Avvio non riuscito: riprova o rivolgiti al banco'),
    ).toBeInTheDocument();
    expect(document.body.textContent).not.toContain('launch-failed');
    expect(document.activeElement?.tagName).toBe('BUTTON');
    expect(document.activeElement).toHaveTextContent(t.retry);
    key('Enter');
    expect(s.sentOf('launchItem')).toHaveLength(2);
    expect(s.sentOf('launchItem')[1]).toMatchObject({ catalogItemId: fortnite.id });
    await s.reply('Accepted');
    expect(screenKind()).toBe('launch');
    expect(screen.queryByText(t.failedTitle)).toBeNull();
    expect(steps()[0]).toBe(`1 · Apertura di Epic Games|${t.stepActive}`);
  });

  test('Riprova rifiutata: avviso tradotto, la schermata resta', async () => {
    const s = await launchGame();
    progress(s, 'Failed', fortnite.id, 'launch-failed');
    await flush();
    key('Enter');
    await s.reply('Rejected', 'not-installed');
    expect(screen.getByRole('alert')).toHaveTextContent('Gioco non installato');
    expect(screenKind()).toBe('launch');
  });

  test('Failed: B torna alla Home', async () => {
    const s = await launchGame();
    progress(s, 'Failed', fortnite.id, 'launch-failed');
    await flush();
    key('Escape');
    expect(screenKind()).toBe('home');
    expect(s.sentOf('closeItem')).toHaveLength(0);
  });

  test('Failed: clic su "Torna alla home" torna alla Home', async () => {
    const s = await launchGame();
    progress(s, 'Failed', fortnite.id, 'launch-failed');
    await flush();
    const box = document.querySelector<HTMLElement>('.launch-screen__alert');
    if (box === null) throw new Error('riquadro mancante');
    fireEvent.click(within(box).getByRole('button', { name: t.backHome }));
    expect(screenKind()).toBe('home');
  });
});

describe('Q101 B torna alla home senza chiudere nulla', () => {
  test('Esc durante LauncherDetected: Home, nessun closeItem', async () => {
    const s = await launchGame();
    progress(s, 'LauncherDetected');
    key('Escape');
    expect(screenKind()).toBe('home');
    expect(s.sentOf('closeItem')).toHaveLength(0);
  });

  test('clic su "B Torna alla home" nella legenda: Home', async () => {
    await launchGame();
    const legend = document.querySelector<HTMLElement>('.ud-legend');
    if (legend === null) throw new Error('legenda mancante');
    fireEvent.click(within(legend).getByRole('button', { name: /Torna alla home/ }));
    expect(screenKind()).toBe('home');
  });
});

describe('FE-04 / FE-01 animazioni', () => {
  const css = readFileSync(resolve(__dirname, 'LaunchScreen.css'), 'utf8');

  test('con movimento ridotto le animazioni della schermata sono spente', () => {
    const reduced = css.slice(css.indexOf('@media (prefers-reduced-motion: reduce)'));
    expect(reduced).toContain('.launch-screen__heading');
    expect(reduced).toContain('.launch-screen__cursor');
    expect(reduced).toContain('animation: none');
  });

  test('le animazioni usano solo transform e opacity', () => {
    const keyframes = css.match(/@keyframes[^{]+\{(?:[^{}]*\{[^}]*\})*[^}]*\}/g) ?? [];
    expect(keyframes.length).toBeGreaterThan(0);
    for (const block of keyframes) {
      const props = Array.from(block.matchAll(/([a-z-]+)\s*:/g)).map((m) => m[1]);
      expect(props.every((p) => p === 'transform' || p === 'opacity')).toBe(true);
    }
  });
});
