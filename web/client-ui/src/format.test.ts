import { describe, expect, it } from 'vitest';
import { formatCents, formatDuration } from './format';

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
