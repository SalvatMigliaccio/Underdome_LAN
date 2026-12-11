// Test QA indipendenti (Piano 024): billing-rules completi su liveEstimate + verifiche statiche criterio 8.

import { readdirSync, readFileSync } from 'node:fs';
import { extname, join, resolve } from 'node:path';
import { describe, expect, it as test } from 'vitest';
import { SessionStatus } from '../../api/types';
import { estimateLiveSession } from './liveEstimate';
import { makeSession } from './testFixtures';

const stationsDir = resolve(process.cwd(), 'src/features/stations');

function getProductionStationFiles(): string[] {
  return readdirSync(stationsDir)
    .filter((name) => {
      const ext = extname(name);
      if (!['.ts', '.tsx', '.css'].includes(ext)) {
        return false;
      }
      return !name.includes('.test.') && name !== 'testFixtures.ts';
    })
    .map((name) => join(stationsDir, name));
}

describe('QA Piano 024 – liveEstimate billing-rules completi (TR-02, TR-03, TR-05, TR-07)', () => {
  const baseTime = Date.parse('2026-12-11T15:00:00Z');

  test.each([
    {
      label: 'standard 20m -> minimo 1,50 € (150)',
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      startSeconds: 10 * 60,
      deltaSeconds: 10 * 60,
      expectedCents: 150,
      expectedMinApplied: true,
    },
    {
      label: 'simulatore 20m -> minimo 2,00 € (200)',
      rateCentsPerHour: 400,
      minimumMinutes: 30,
      startSeconds: 10 * 60,
      deltaSeconds: 10 * 60,
      expectedCents: 200,
      expectedMinApplied: true,
    },
    {
      label: 'simulatore 50m -> 3,33 € (333)',
      rateCentsPerHour: 400,
      minimumMinutes: 30,
      startSeconds: 45 * 60,
      deltaSeconds: 5 * 60,
      expectedCents: 333,
      expectedMinApplied: false,
    },
    {
      label: 'standard 1h 12m -> 3,60 € (360)',
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      startSeconds: 70 * 60,
      deltaSeconds: 2 * 60,
      expectedCents: 360,
      expectedMinApplied: false,
    },
    {
      label: 'standard 1h 40m -> 5,00 € (500)',
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      startSeconds: 95 * 60,
      deltaSeconds: 5 * 60,
      expectedCents: 500,
      expectedMinApplied: false,
    },
    {
      label: 'simulatore 1h 40m -> 6,67 € (667, AwayFromZero)',
      rateCentsPerHour: 400,
      minimumMinutes: 30,
      startSeconds: 95 * 60,
      deltaSeconds: 5 * 60,
      expectedCents: 667,
      expectedMinApplied: false,
    },
    {
      label: 'standard 2h 05m -> 6,25 € (625)',
      rateCentsPerHour: 300,
      minimumMinutes: 30,
      startSeconds: 120 * 60,
      deltaSeconds: 5 * 60,
      expectedCents: 625,
      expectedMinApplied: false,
    },
  ])(
    '$label',
    ({
      rateCentsPerHour,
      minimumMinutes,
      startSeconds,
      deltaSeconds,
      expectedCents,
      expectedMinApplied,
    }) => {
      const session = makeSession({
        status: SessionStatus.Open,
        timeStartedAt: '2026-12-11T14:00:00Z',
        isPaused: false,
        effectiveSeconds: startSeconds,
        billedSeconds: Math.max(startSeconds, minimumMinutes * 60),
        rateCentsPerHour,
        minimumMinutes,
        minimumApplied: startSeconds < minimumMinutes * 60,
      });

      const result = estimateLiveSession(session, baseTime, baseTime + deltaSeconds * 1000);
      expect(result.effectiveSeconds).toBe(startSeconds + deltaSeconds);
      expect(result.amountCents).toBe(expectedCents);
      expect(result.minimumApplied).toBe(expectedMinApplied);
    },
  );

  test('clock skew negativo (nowMs < syncedAtMs) non fa mai decrescere tempo né importo', () => {
    const session = makeSession({
      effectiveSeconds: 3600,
      billedSeconds: 3600,
      amountCents: 300,
      rateCentsPerHour: 300,
    });
    const result = estimateLiveSession(session, baseTime, baseTime - 30_000);
    expect(result.effectiveSeconds).toBe(3600);
    expect(result.amountCents).toBe(300);
  });
});

describe('QA Piano 024 – vincoli statici design system, sicurezza e NF-10 (PN-15, PN-16, NF-09, NF-10)', () => {
  test('zero style inline, zero dangerouslySetInnerHTML, zero colori letterali, zero emoji', () => {
    const files = getProductionStationFiles();
    expect(files.length).toBeGreaterThan(0);

    const violations: string[] = [];
    const literalColor =
      /#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3,4})\b|\b(?:rgba?|hsla?)\(/;
    const surrogateEmoji = /[\uD800-\uDBFF][\uDC00-\uDFFF]/;

    for (const filePath of files) {
      const content = readFileSync(filePath, 'utf8');
      if (/\bstyle\s*=/.test(content)) {
        violations.push(`inline style in ${filePath}`);
      }
      if (content.includes('dangerouslySetInnerHTML')) {
        violations.push(`dangerouslySetInnerHTML in ${filePath}`);
      }
      if (literalColor.test(content)) {
        violations.push(`literal color in ${filePath}`);
      }
      if (surrogateEmoji.test(content)) {
        violations.push(`emoji in ${filePath}`);
      }
    }

    expect(violations).toEqual([]);
  });

  test('NF-10: nessun messaggio di errore visibile hardcoded fuori da i18n/it.ts', () => {
    const files = getProductionStationFiles().filter((p) => !p.endsWith('.css'));
    const violations: string[] = [];

    for (const filePath of files) {
      const content = readFileSync(filePath, 'utf8');
      if (/['"]Errore nel caricamento/.test(content)) {
        violations.push(`stringa italiana hardcoded in ${filePath}`);
      }
    }

    expect(violations).toEqual([]);
  });
});
