// Formattazione importi, durate e orari Europe/Rome (PN-16, TR-02, TR-07).
// Solo visualizzazione di valori interi ricevuti dal server: nessun calcolo di importi o tempo fatturabile.

const ROME_TIME_FORMATTER = new Intl.DateTimeFormat('it-IT', {
  timeZone: 'Europe/Rome',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

const ROME_DATE_FORMATTER = new Intl.DateTimeFormat('it-IT', {
  timeZone: 'Europe/Rome',
  day: '2-digit',
  month: '2-digit',
  year: 'numeric',
});

function toDate(value: Date | string | number): Date {
  return value instanceof Date ? value : new Date(value);
}

/**
 * Formatta un importo intero in centesimi nel formato dei mockup ("3,60 €").
 * Usa solo aritmetica intera, mai float/double.
 */
export function formatCents(cents: number): string {
  const truncated = Math.trunc(cents);
  const sign = truncated < 0 ? '-' : '';
  const abs = Math.abs(truncated);
  const euros = Math.floor(abs / 100);
  const remainder = abs % 100;
  return `${sign}${String(euros)},${String(remainder).padStart(2, '0')} €`;
}

/**
 * Formatta una durata in secondi nel formato H:MM dei mockup (es. 4320 -> "1:12", 0 -> "0:00").
 */
export function formatDuration(totalSeconds: number): string {
  const safeSeconds = Math.max(0, Math.floor(totalSeconds));
  const totalMinutes = Math.floor(safeSeconds / 60);
  const hours = Math.floor(totalMinutes / 60);
  const minutes = totalMinutes % 60;
  return `${String(hours)}:${String(minutes).padStart(2, '0')}`;
}

/**
 * Formatta un istante UTC (Date, ISO string o epoch ms) come ora locale Europe/Rome ("18:42").
 */
export function formatTimeRome(value: Date | string | number): string {
  return ROME_TIME_FORMATTER.format(toDate(value));
}

/**
 * Formatta un istante UTC (Date, ISO string o epoch ms) come data locale Europe/Rome ("15/01/2026").
 */
export function formatDateRome(value: Date | string | number): string {
  return ROME_DATE_FORMATTER.format(toDate(value));
}
