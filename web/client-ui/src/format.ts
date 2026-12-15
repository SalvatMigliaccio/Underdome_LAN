// Formattazione per la visualizzazione: nessun calcolo d'importo, solo presentazione dei valori dell'agente (TR-07).
// Req: TR-07, TR-02

const euro = new Intl.NumberFormat('it-IT', { style: 'currency', currency: 'EUR' });

/** Centesimi interi ricevuti dall'agente -> testo in euro (es. 667 -> "6,67 €"). */
export function formatCents(cents: number): string {
  return euro.format(cents / 100);
}

const pad = (n: number): string => String(n).padStart(2, '0');

/** Secondi effettivi ricevuti dall'agente -> `hh:mm:ss`. */
export function formatDuration(totalSeconds: number): string {
  const s = Math.max(0, Math.floor(totalSeconds));
  const hours = Math.floor(s / 3600);
  const minutes = Math.floor((s % 3600) / 60);
  return `${pad(hours)}:${pad(minutes)}:${pad(s % 60)}`;
}
