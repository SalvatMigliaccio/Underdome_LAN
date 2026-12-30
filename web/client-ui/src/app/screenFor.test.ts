import { describe, expect, it } from 'vitest';
import type { StationState } from '../bridge/protocol';
import { sampleSnapshot } from '../test/sampleSnapshot';
import { screenFor, type ScreenKind } from './screenFor';

const expected: Record<StationState, [ScreenKind, ScreenKind]> = {
  Off: ['booting', 'booting'],
  Booting: ['booting', 'booting'],
  Maintenance: ['maintenance', 'maintenance'],
  Ready: ['lock', 'lock'],
  AccessRequested: ['lock', 'lock'],
  SessionOpen: ['home', 'launch'],
  InGame: ['home', 'launch'],
  Closing: ['sessionEnd', 'sessionEnd'],
  Cleaning: ['sessionEnd', 'sessionEnd'],
  Blocked: ['unavailable', 'unavailable'],
};

describe('FE-02 / CV-03 schermata scelta dallo stato (tabella 5.3)', () => {
  it.each(Object.entries(expected))(
    '%s -> %j (senza / con avvio in corso)',
    (state, [idle, launching]) => {
      const snapshot = sampleSnapshot({ state: state as StationState });
      expect(screenFor(snapshot, false, true)).toBe(idle);
      expect(screenFor(snapshot, true, true)).toBe(launching);
      // Pipe verso l'agente giù o fotografia non ancora riallineata: sempre collegamento (piano 067).
      expect(screenFor(snapshot, false, false)).toBe('connecting');
      expect(screenFor(snapshot, true, false)).toBe('connecting');
    },
  );

  it('senza fotografia valida: collegamento in corso', () => {
    expect(screenFor(null, false, true)).toBe('connecting');
    expect(screenFor(null, true, true)).toBe('connecting');
    expect(screenFor(null, false, false)).toBe('connecting');
  });
});
