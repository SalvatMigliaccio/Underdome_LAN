// Test unitari per liveEstimate.ts (piano 024 par. 7 criterio 8 e casi obbligatori billing-rules).

import { describe, expect, it as test } from 'vitest';
import { SessionStatus } from '../../api/types';
import { estimateLiveSession, formatElapsedMinSec, formatStationNumber } from './liveEstimate';
import { makeSession } from './testFixtures';

describe('liveEstimate (TR-02, TR-03, TR-05, TR-07)', () => {
  const baseTime = Date.parse('2026-12-11T15:00:00Z');

  test('sessione sotto il minimo (20 min): standard 1,50 € e simulatore 2,00 €', () => {
    const standard = makeSession({
      effectiveSeconds: 15 * 60,
      billedSeconds: 30 * 60,
      amountCents: 150,
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      minimumApplied: true,
    });
    const sim = makeSession({
      effectiveSeconds: 15 * 60,
      billedSeconds: 30 * 60,
      amountCents: 200,
      rateCentsPerHour: 400,
      minimumMinutes: 30,
      minimumApplied: true,
    });

    const estStd = estimateLiveSession(standard, baseTime, baseTime + 5 * 60 * 1000);
    expect(estStd.effectiveSeconds).toBe(20 * 60);
    expect(estStd.billedSeconds).toBe(30 * 60);
    expect(estStd.amountCents).toBe(150);
    expect(estStd.minimumApplied).toBe(true);

    const estSim = estimateLiveSession(sim, baseTime, baseTime + 5 * 60 * 1000);
    expect(estSim.effectiveSeconds).toBe(20 * 60);
    expect(estSim.billedSeconds).toBe(30 * 60);
    expect(estSim.amountCents).toBe(200);
    expect(estSim.minimumApplied).toBe(true);
  });

  test('sessione 1h 40m: standard 5,00 € e simulatore 6,67 € (arrotondamento AwayFromZero)', () => {
    const standard = makeSession({
      effectiveSeconds: 90 * 60,
      billedSeconds: 90 * 60,
      amountCents: 450,
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      minimumApplied: false,
    });
    const sim = makeSession({
      effectiveSeconds: 90 * 60,
      billedSeconds: 90 * 60,
      amountCents: 600,
      rateCentsPerHour: 400,
      minimumMinutes: 30,
      minimumApplied: false,
    });

    const estStd = estimateLiveSession(standard, baseTime, baseTime + 10 * 60 * 1000);
    expect(estStd.effectiveSeconds).toBe(100 * 60);
    expect(estStd.amountCents).toBe(500);
    expect(estStd.minimumApplied).toBe(false);

    const estSim = estimateLiveSession(sim, baseTime, baseTime + 10 * 60 * 1000);
    expect(estSim.effectiveSeconds).toBe(100 * 60);
    expect(estSim.amountCents).toBe(667);
    expect(estSim.minimumApplied).toBe(false);
  });

  test('attesa pre-gioco (timeStartedAt null): tempo fermo e minimo invariato', () => {
    const waiting = makeSession({
      timeStartedAt: null,
      effectiveSeconds: 0,
      billedSeconds: 30 * 60,
      amountCents: 150,
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      minimumApplied: true,
    });

    const est = estimateLiveSession(waiting, baseTime, baseTime + 12 * 60 * 1000);
    expect(est.effectiveSeconds).toBe(0);
    expect(est.billedSeconds).toBe(30 * 60);
    expect(est.amountCents).toBe(150);
    expect(est.minimumApplied).toBe(true);
  });

  test('sessione in pausa: tempo e importo restano fermi', () => {
    const paused = makeSession({
      isPaused: true,
      effectiveSeconds: 45 * 60,
      billedSeconds: 45 * 60,
      amountCents: 225,
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      minimumApplied: false,
    });

    const est = estimateLiveSession(paused, baseTime, baseTime + 15 * 60 * 1000);
    expect(est.effectiveSeconds).toBe(45 * 60);
    expect(est.amountCents).toBe(225);
  });

  test('sessione chiusa: non incrementa', () => {
    const closed = makeSession({
      status: SessionStatus.Closed,
      effectiveSeconds: 50 * 60,
      billedSeconds: 50 * 60,
      amountCents: 333,
      rateCentsPerHour: 400,
    });

    const est = estimateLiveSession(closed, baseTime, baseTime + 5 * 60 * 1000);
    expect(est.effectiveSeconds).toBe(50 * 60);
    expect(est.amountCents).toBe(333);
  });

  test('formatStationNumber e formatElapsedMinSec formattano correttamente', () => {
    expect(formatStationNumber(1)).toBe('01');
    expect(formatStationNumber(11)).toBe('11');
    expect(formatElapsedMinSec(42)).toBe('0:42');
    expect(formatElapsedMinSec(125)).toBe('2:05');
  });
});
