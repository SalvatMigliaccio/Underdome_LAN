// Test criterio 4 e casi obbligatori billing-rules: conversione euro -> centesimi interi senza float (TR-02, PN-09).

import { describe, expect, it as test } from 'vitest';
import { formatCents } from '../../lib/format';
import { parseEuroToCents } from './parseEuroToCents';

describe('parseEuroToCents e visualizzazione importi billing-rules (TR-02, PN-09)', () => {
  test.each([
    ['1,50', 150, '1,50 €'],
    ['2,00', 200, '2,00 €'],
    ['5,00', 500, '5,00 €'],
    ['6,67', 667, '6,67 €'],
    ['3,33', 333, '3,33 €'],
    ['3,60', 360, '3,60 €'],
    ['6,25', 625, '6,25 €'],
    ['19,99', 1999, '19,99 €'],
    ['0,05', 5, '0,05 €'],
    ['0,00', 0, '0,00 €'],
  ])(
    'converte "%s" in %i centesimi esatti e formatta come "%s"',
    (input, expectedCents, formatted) => {
      expect(parseEuroToCents(input)).toBe(expectedCents);
      expect(formatCents(expectedCents)).toBe(formatted);
    },
  );

  test('supporta punto decimale, interi e una sola cifra decimale', () => {
    expect(parseEuroToCents('6.67')).toBe(667);
    expect(parseEuroToCents('19.99')).toBe(1999);
    expect(parseEuroToCents('5')).toBe(500);
    expect(parseEuroToCents('2,5')).toBe(250);
    expect(parseEuroToCents('  3.5  ')).toBe(350);
    expect(parseEuroToCents('0')).toBe(0);
  });

  test.each(['', '   ', 'abc', '-1,00', '1,234', '1.2.3', '€5,00', ',50'])(
    'rifiuta input non valido "%s" restituendo null',
    (invalid) => {
      expect(parseEuroToCents(invalid)).toBeNull();
    },
  );
});
