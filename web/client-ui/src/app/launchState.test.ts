import { describe, expect, it } from 'vitest';
import { sampleSnapshot } from '../test/sampleSnapshot';
import type { LaunchStep } from '../bridge/protocol';
import { isSessionState, launchReducer, type LaunchAction, type LaunchState } from './launchState';

const [item] = sampleSnapshot().catalog;
if (item === undefined) throw new Error('catalogo di prova vuoto');

describe('AG-07 stato dell’avvio', () => {
  it('start apre con Requested; launchProgress della stessa voce aggiorna, delle altre no; clear chiude', () => {
    const started = launchReducer(null, { kind: 'start', item, now: 1000 });
    expect(started).toEqual({
      item,
      startedAt: 1000,
      lastStep: 'Requested',
      errorCode: null,
      seen: ['Requested'],
      shellAway: false,
      awayAfterGame: false,
    });
    const other = launchReducer(started, {
      kind: 'progress',
      catalogItemId: 'altro',
      step: 'Failed',
      errorCode: 'x',
    });
    expect(other).toBe(started);
    const next = launchReducer(started, {
      kind: 'progress',
      catalogItemId: item.id,
      step: 'LauncherDetected',
      errorCode: null,
    });
    expect(next?.lastStep).toBe('LauncherDetected');
    expect(launchReducer(next, { kind: 'clear' })).toBeNull();
    expect(
      launchReducer(null, {
        kind: 'progress',
        catalogItemId: item.id,
        step: 'GameDetected',
        errorCode: null,
      }),
    ).toBeNull();
  });

  it('vale solo in SessionOpen e InGame', () => {
    expect(isSessionState('SessionOpen')).toBe(true);
    expect(isSessionState('InGame')).toBe(true);
    expect(isSessionState('Closing')).toBe(false);
    expect(isSessionState(undefined)).toBe(false);
  });
});

describe('TR-03 / FE-04 chiusura dell’avvio al ritorno dal gioco (piano 063, par. 5.1)', () => {
  const progress = (step: LaunchStep): LaunchAction => ({
    kind: 'progress',
    catalogItemId: item.id,
    step,
    errorCode: null,
  });
  const fg = (shellInForeground: boolean): LaunchAction => ({
    kind: 'foreground',
    shellInForeground,
  });
  const run = (actions: LaunchAction[]) =>
    actions.reduce<LaunchState | null>(
      (state, action) => launchReducer(state, action),
      launchReducer(null, { kind: 'start', item, now: 0 }),
    );

  it('i passi visti si accumulano', () => {
    expect(run([progress('ProcessStarted'), progress('LauncherDetected')])?.seen).toEqual([
      'Requested',
      'ProcessStarted',
      'LauncherDetected',
    ]);
  });

  it('dopo GameDetected la shell perde e riprende il primo piano: l’avvio si chiude', () => {
    const away = run([progress('GameDetected'), fg(false)]);
    expect(away).not.toBeNull();
    expect(launchReducer(away, fg(true))).toBeNull();
  });

  it('GameDetected arrivato con la shell già in secondo piano: al ritorno l’avvio si chiude', () => {
    expect(run([fg(false), progress('GameDetected'), fg(true)])).toBeNull();
  });

  it('il launcher in primo piano prima del gioco non chiude l’avvio', () => {
    const back = run([progress('LauncherDetected'), fg(false), fg(true)]);
    expect(back?.lastStep).toBe('LauncherDetected');
    expect(back?.shellAway).toBe(false);
  });
});
