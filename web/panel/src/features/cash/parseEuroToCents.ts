// Conversione stringa euro -> centesimi interi esatti senza aritmetica floating-point (TR-02, PN-09).

const EURO_INPUT_PATTERN = /^(\d+)(?:[.,](\d{1,2}))?$/;

/**
 * Converte una stringa in euro (es. "6,67", "6.67", "19,99", "0,05", "5")
 * in centesimi interi esatti senza mai usare parseFloat o moltiplicazioni float.
 * Restituisce `null` se la stringa è vuota o non valida.
 */
export function parseEuroToCents(input: string): number | null {
  const trimmed = input.trim();
  if (trimmed.length === 0) {
    return null;
  }

  const match = EURO_INPUT_PATTERN.exec(trimmed);
  if (match === null) {
    return null;
  }

  const euros = Number.parseInt(match[1] ?? '0', 10);
  const centsText = (match[2] ?? '').padEnd(2, '0');
  const cents = Number.parseInt(centsText, 10);
  const totalCents = euros * 100 + cents;

  if (!Number.isSafeInteger(totalCents)) {
    return null;
  }

  return totalCents;
}
