// Formattazione per la visualizzazione: nessun calcolo d'importo, solo presentazione dei valori dell'agente (TR-07).
// Req: TR-07, TR-02

const euro = new Intl.NumberFormat('it-IT', { style: 'currency', currency: 'EUR' });

const SECONDS_PER_MINUTE = 60;
const SECONDS_PER_HOUR = 3_600;

/** Centesimi interi ricevuti dall'agente -> testo in euro (es. 667 -> "6,67 €"). */
export function formatCents(cents: number): string {
  return euro.format(cents / 100);
}

/** Tariffa oraria ricevuta, in centesimi -> "3,00 €/h". Solo presentazione: nessun calcolo con la tariffa (TR-02). */
export function formatRate(centsPerHour: number): string {
  return `${formatCents(centsPerHour)}/h`;
}

const pad = (n: number): string => String(n).padStart(2, '0');

function split(totalSeconds: number): { hours: number; minutes: number; seconds: number } {
  const s = Math.max(0, Math.floor(totalSeconds));
  return {
    hours: Math.floor(s / SECONDS_PER_HOUR),
    minutes: Math.floor((s % SECONDS_PER_HOUR) / SECONDS_PER_MINUTE),
    seconds: s % SECONDS_PER_MINUTE,
  };
}

/** Secondi effettivi ricevuti dall'agente -> `hh:mm:ss`. */
export function formatDuration(totalSeconds: number): string {
  const { hours, minutes, seconds } = split(totalSeconds);
  return `${pad(hours)}:${pad(minutes)}:${pad(seconds)}`;
}

/** Secondi effettivi ricevuti -> "45 min", "1 h 12 min" (secondi troncati), come il mockup Main. */
export function formatElapsed(totalSeconds: number): string {
  const { hours, minutes } = split(totalSeconds);
  return hours === 0 ? `${String(minutes)} min` : `${String(hours)} h ${String(minutes)} min`;
}
