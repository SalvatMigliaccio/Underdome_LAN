// Test unitari per formattazione dinamica degli intervalli postazioni (piano 026, criterio 1; PN-10, NF-09).

import { describe, expect, it } from 'vitest';
import { formatAssignedStations, formatStationNumbersRange } from './stationRangeFormat';

describe('stationRangeFormat (PN-10, NF-09)', () => {
  it('formatta intervalli continui, multipli e vuoti', () => {
    expect(formatStationNumbersRange([1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11], 'Nessuna')).toBe('01–11');
    expect(formatStationNumbersRange([1, 2, 3, 4, 5, 6, 7, 8, 9, 10], 'Nessuna')).toBe('01–10');
    expect(formatStationNumbersRange([1, 2, 4, 5, 11], 'Nessuna')).toBe('01–02, 04–05, 11');
    expect(formatStationNumbersRange([7], 'Nessuna')).toBe('07');
    expect(formatStationNumbersRange([], 'Nessuna')).toBe('Nessuna');
  });

  it('deduplica e ordina numeri fuori sequenza', () => {
    expect(formatStationNumbersRange([11, 2, 1, 2, 5, 4], 'Nessuna')).toBe('01–02, 04–05, 11');
  });

  it('risolve gli ID postazione tramite mappa dinamica dal database', () => {
    const stationsById = new Map<string, number>([
      ['st-1', 1],
      ['st-2', 2],
      ['st-3', 3],
    ]);

    expect(formatAssignedStations(['st-3', 'st-1', 'st-2'], stationsById, 'Nessuna')).toBe('01–03');
    expect(formatAssignedStations(['st-1', 'st-3'], stationsById, 'Nessuna')).toBe('01, 03');
    expect(formatAssignedStations([], stationsById, 'Nessuna')).toBe('Nessuna');
  });
});
