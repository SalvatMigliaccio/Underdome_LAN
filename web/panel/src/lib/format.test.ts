import { describe, expect, it } from 'vitest';
import { formatCents, formatDateRome, formatDuration, formatTimeRome } from './format';

describe('formatCents (PN-16, TR-02, billing-rules)', () => {
  it.each([
    [150, '1,50 €'],
    [200, '2,00 €'],
    [500, '5,00 €'],
    [667, '6,67 €'],
    [333, '3,33 €'],
    [360, '3,60 €'],
    [625, '6,25 €'],
    [0, '0,00 €'],
    [5, '0,05 €'],
  ])('formatta %i centesimi come %s', (cents, expected) => {
    expect(formatCents(cents)).toBe(expected);
  });
});

describe('formatDuration (PN-16, TR-02)', () => {
  it('formatta secondi in H:MM come nei mockup', () => {
    expect(formatDuration(0)).toBe('0:00');
    expect(formatDuration(2700)).toBe('0:45');
    expect(formatDuration(4320)).toBe('1:12');
    expect(formatDuration(7500)).toBe('2:05');
    expect(formatDuration(-10)).toBe('0:00');
  });
});

describe('formatTimeRome e formatDateRome (Europe/Rome +1/+2)', () => {
  it('converte correttamente un istante UTC in ora solare (CET, +1)', () => {
    const winterUtc = '2026-01-15T17:42:00Z';
    expect(formatTimeRome(winterUtc)).toBe('18:42');
    expect(formatDateRome(winterUtc)).toBe('15/01/2026');
  });

  it('converte correttamente un istante UTC in ora legale (CEST, +2)', () => {
    const summerUtc = '2026-07-15T16:42:00Z';
    expect(formatTimeRome(summerUtc)).toBe('18:42');
    expect(formatDateRome(summerUtc)).toBe('15/07/2026');
  });
});
