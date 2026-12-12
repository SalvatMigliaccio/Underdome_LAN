// Formattazione compatta e dinamica degli intervalli postazioni assegnate (piano 026; PN-10, NF-09).

function padStationNumber(num: number): string {
  return String(num).padStart(2, '0');
}

/**
 * Formatta un elenco di numeri di postazione in intervalli compatti con en-dash.
 * Esempi: [1..11] -> "01–11", [1..10] -> "01–10", [1,2,4,5,11] -> "01–02, 04–05, 11", [] -> emptyLabel.
 */
export function formatStationNumbersRange(numbers: readonly number[], emptyLabel: string): string {
  const uniqueSorted = Array.from(
    new Set(numbers.filter((n) => Number.isInteger(n) && n > 0)),
  ).sort((a, b) => a - b);

  const first = uniqueSorted[0];
  if (first === undefined) {
    return emptyLabel;
  }

  const segments: string[] = [];
  let rangeStart = first;
  let rangeEnd = first;

  for (const current of uniqueSorted.slice(1)) {
    if (current === rangeEnd + 1) {
      rangeEnd = current;
    } else {
      segments.push(
        rangeStart === rangeEnd
          ? padStationNumber(rangeStart)
          : `${padStationNumber(rangeStart)}–${padStationNumber(rangeEnd)}`,
      );
      rangeStart = current;
      rangeEnd = current;
    }
  }

  segments.push(
    rangeStart === rangeEnd
      ? padStationNumber(rangeStart)
      : `${padStationNumber(rangeStart)}–${padStationNumber(rangeEnd)}`,
  );

  return segments.join(', ');
}

/**
 * Converte gli ID postazione assegnati in intervallo formattato usando la mappa dinamica dal database.
 */
export function formatAssignedStations(
  stationIds: readonly string[],
  stationsById: ReadonlyMap<string, number>,
  emptyLabel: string,
): string {
  const numbers: number[] = [];
  for (const id of stationIds) {
    const num = stationsById.get(id);
    if (num !== undefined) {
      numbers.push(num);
    }
  }
  return formatStationNumbersRange(numbers, emptyLabel);
}
