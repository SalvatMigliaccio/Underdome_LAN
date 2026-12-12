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

const ROME_ISO_DATE_FORMATTER = new Intl.DateTimeFormat('en-CA', {
  timeZone: 'Europe/Rome',
  year: 'numeric',
  month: '2-digit',
  day: '2-digit',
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

/**
 * Formatta un istante UTC come data e ora locale Europe/Rome ("15/01/2026 18:42").
 */
export function formatDateTimeRome(value: Date | string | number): string {
  const date = toDate(value);
  return `${ROME_DATE_FORMATTER.format(date)} ${ROME_TIME_FORMATTER.format(date)}`;
}

/**
 * Restituisce la data odierna (o quella dell'istante passato) nel formato ISO YYYY-MM-DD in fuso Europe/Rome.
 */
export function getTodayDateRome(now: Date = new Date()): string {
  const parts = ROME_ISO_DATE_FORMATTER.formatToParts(now);
  const year = parts.find((p) => p.type === 'year')?.value ?? '1970';
  const month = parts.find((p) => p.type === 'month')?.value ?? '01';
  const day = parts.find((p) => p.type === 'day')?.value ?? '01';
  return `${year}-${month}-${day}`;
}

/**
 * Sposta una data ISO YYYY-MM-DD di un numero intero di giorni senza risentire dell'ora legale.
 */
export function shiftIsoDate(isoDate: string, deltaDays: number): string {
  const match = /^(\d{4})-(\d{2})-(\d{2})$/.exec(isoDate);
  if (match === null) {
    return isoDate;
  }
  const year = Number.parseInt(match[1] ?? '1970', 10);
  const month = Number.parseInt(match[2] ?? '1', 10);
  const day = Number.parseInt(match[3] ?? '1', 10);
  const shifted = new Date(Date.UTC(year, month - 1, day + deltaDays));
  const y = String(shifted.getUTCFullYear()).padStart(4, '0');
  const m = String(shifted.getUTCMonth() + 1).padStart(2, '0');
  const d = String(shifted.getUTCDate()).padStart(2, '0');
  return `${y}-${m}-${d}`;
}
