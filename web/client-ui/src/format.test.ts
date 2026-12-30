import { describe, expect, it } from 'vitest';
import { formatCents, formatDuration, formatElapsed, formatRate } from './format';

describe('TR-02 / TR-07 importi e tempo mostrati senza calcoli', () => {
  it('667 centesimi -> "6,67 €" secondo Intl it-IT', () => {
    expect(formatCents(667)).toBe(
      new Intl.NumberFormat('it-IT', { style: 'currency', currency: 'EUR' }).format(6.67),
    );
    expect(formatCents(667).replace(/\s/g, ' ')).toBe('6,67 €');
  });

  it('secondi -> hh:mm:ss', () => {
    expect(formatDuration(0)).toBe('00:00:00');
    expect(formatDuration(2430)).toBe('00:40:30');
    expect(formatDuration(3 * 3600 + 5)).toBe('03:00:05');
  });
});

describe('TR-07 tempo e tariffa come nei mockup (piano 060)', () => {
  it('formatElapsed tronca i secondi', () => {
    expect(formatElapsed(0)).toBe('0 min');
    expect(formatElapsed(2700)).toBe('45 min');
    expect(formatElapsed(4320)).toBe('1 h 12 min');
    expect(formatElapsed(7200)).toBe('2 h 0 min');
    expect(formatElapsed(7259)).toBe('2 h 0 min');
    expect(formatElapsed(-5)).toBe('0 min');
  });

  it('formatRate mostra la tariffa ricevuta senza calcoli', () => {
    expect(formatRate(300).replace(/\s/g, ' ')).toBe('3,00 €/h');
    expect(formatRate(400).replace(/\s/g, ' ')).toBe('4,00 €/h');
  });
});
