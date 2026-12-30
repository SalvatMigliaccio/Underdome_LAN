import { describe, expect, it } from 'vitest';
import type { CatalogLauncher, LaunchStep } from '../../bridge/protocol';
import { stepsFor } from './launchSteps';

/** Stati dei passaggi dopo aver visto, in ordine, i passi dati. */
function statuses(launcher: CatalogLauncher, steps: LaunchStep[]): string[] {
  const last = steps.at(-1) ?? 'Requested';
  return stepsFor(launcher, last, new Set(steps)).map((s) => s.status);
}

describe('TR-03 passaggi dell’avvio (piano 063, par. 5.2)', () => {
  for (const launcher of ['Steam', 'Epic', 'Riot', 'BattleNet'] as const) {
    it(`${launcher}: tre passaggi guidati da launchProgress`, () => {
      expect(statuses(launcher, ['Requested'])).toEqual(['active', 'waiting', 'waiting']);
      expect(statuses(launcher, ['Requested', 'ProcessStarted'])).toEqual([
        'active',
        'waiting',
        'waiting',
      ]);
      expect(statuses(launcher, ['Requested', 'ProcessStarted', 'LauncherDetected'])).toEqual([
        'done',
        'active',
        'waiting',
      ]);
      expect(
        statuses(launcher, ['Requested', 'ProcessStarted', 'LauncherDetected', 'GameDetected']),
      ).toEqual(['done', 'done', 'done']);
    });
  }

  it('GameDetected senza LauncherDetected completa tutti i passaggi', () => {
    expect(statuses('Epic', ['Requested', 'GameDetected'])).toEqual(['done', 'done', 'done']);
  });

  it('launcher None: due passaggi, il primo fatto con ProcessStarted', () => {
    expect(statuses('None', ['Requested'])).toEqual(['active', 'waiting']);
    expect(statuses('None', ['Requested', 'ProcessStarted'])).toEqual(['done', 'waiting']);
    expect(statuses('None', ['Requested', 'ProcessStarted', 'GameDetected'])).toEqual([
      'done',
      'done',
    ]);
  });

  it('TimedOut e Failed non cancellano i passaggi già visti', () => {
    expect(statuses('Epic', ['Requested', 'LauncherDetected', 'TimedOut'])).toEqual([
      'done',
      'active',
      'waiting',
    ]);
    expect(statuses('Epic', ['Requested', 'TimedOut', 'GameDetected'])).toEqual([
      'done',
      'done',
      'done',
    ]);
  });

  it('il passo corrente conta anche se non è nell’insieme dei passi visti', () => {
    expect(stepsFor('Epic', 'GameDetected', new Set()).map((s) => s.status)).toEqual([
      'done',
      'done',
      'done',
    ]);
  });

  it('etichette: "Apertura di Epic Games", aggiornamenti, avvio; con None "Apertura del gioco"', () => {
    expect(stepsFor('Epic', 'Requested', new Set()).map((s) => s.label)).toEqual([
      'Apertura di Epic Games',
      'Controllo aggiornamenti del launcher',
      'Avvio del gioco',
    ]);
    expect(stepsFor('None', 'Requested', new Set()).map((s) => s.label)).toEqual([
      'Apertura del gioco',
      'Avvio del gioco',
    ]);
  });
});
