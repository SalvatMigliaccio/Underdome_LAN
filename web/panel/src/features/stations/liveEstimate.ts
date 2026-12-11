// Stima visiva del timer/importo tra due eventi server (piano 024, par. 5.1 e 8).
// NON e' mai fonte di verita' (TR-07): il conto definitivo arriva sempre dal server.
// Usa solo aritmetica intera (BigInt) con arrotondamento AwayFromZero al centesimo (TR-02).

import { SessionStatus } from '../../api/types';
import type { ActiveSessionView } from '../../api/types';

export interface LiveSessionEstimate {
  effectiveSeconds: number;
  billedSeconds: number;
  amountCents: number;
  minimumApplied: boolean;
}

const SECONDS_PER_HOUR = 3600n;
const HALF_HOUR_SECONDS = 1800n;

function computeAmountCentsInteger(rateCentsPerHour: number, billedSeconds: number): number {
  const safeRate = BigInt(Math.max(0, Math.trunc(rateCentsPerHour)));
  const safeSeconds = BigInt(Math.max(0, Math.trunc(billedSeconds)));
  const numerator = safeRate * safeSeconds;
  return Number((numerator + HALF_HOUR_SECONDS) / SECONDS_PER_HOUR);
}

/**
 * Restituisce i valori visivi stimati per una sessione attiva tra due aggiornamenti server.
 * - Se la sessione e' chiusa, in pausa o ancora in attesa del primo gioco (`timeStartedAt === null`),
 *   il tempo rimane fermo sui valori ricevuti dal server.
 * - Se la sessione e' aperta, avviata (`timeStartedAt !== null`) e non in pausa,
 *   aggiunge i secondi trascorsi da `syncedAtMs` a `nowMs` per mantenere fluido l'indicatore.
 */
export function estimateLiveSession(
  session: ActiveSessionView,
  syncedAtMs: number,
  nowMs: number,
): LiveSessionEstimate {
  const isRunning =
    session.status === SessionStatus.Open && session.timeStartedAt !== null && !session.isPaused;

  if (!isRunning) {
    return {
      effectiveSeconds: session.effectiveSeconds,
      billedSeconds: session.billedSeconds,
      amountCents: session.amountCents,
      minimumApplied: session.minimumApplied,
    };
  }

  const deltaSeconds = Math.max(0, Math.floor((nowMs - syncedAtMs) / 1000));
  if (deltaSeconds === 0) {
    return {
      effectiveSeconds: session.effectiveSeconds,
      billedSeconds: session.billedSeconds,
      amountCents: session.amountCents,
      minimumApplied: session.minimumApplied,
    };
  }

  const effectiveSeconds = session.effectiveSeconds + deltaSeconds;
  const minimumSeconds = Math.max(0, Math.trunc(session.minimumMinutes)) * 60;
  const billedSeconds = Math.max(effectiveSeconds, minimumSeconds);
  const minimumApplied = effectiveSeconds < minimumSeconds;
  const amountCents = computeAmountCentsInteger(session.rateCentsPerHour, billedSeconds);

  return {
    effectiveSeconds,
    billedSeconds,
    amountCents,
    minimumApplied,
  };
}

/**
 * Formatta il numero postazione a due cifre ("01".."11", "12"...).
 */
export function formatStationNumber(num: number): string {
  return String(num).padStart(2, '0');
}

/**
 * Formatta un tempo trascorso in secondi come m:ss (es. 42 -> "0:42", 125 -> "2:05")
 * per il banner delle richieste di accesso.
 */
export function formatElapsedMinSec(elapsedSeconds: number): string {
  const safe = Math.max(0, Math.floor(elapsedSeconds));
  const minutes = Math.floor(safe / 60);
  const seconds = safe % 60;
  return `${String(minutes)}:${String(seconds).padStart(2, '0')}`;
}
