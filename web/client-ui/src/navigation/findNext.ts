// Scelta del vicino nella navigazione spaziale: funzione pura sui rettangoli, regola a righe e colonne
// (piano 059, par. 5.4; piano 068). Sinistra/destra restano nella riga; su/giù vanno alla riga più vicina e, dentro
// quella riga, alla colonna più vicina. Nessuna soglia in pixel: vale a qualunque scala del palco.
// Rischio noto (piano 068, par. 8): la card a fuoco (FE-12) cresce di ~21 px verso l'alto; se lo spazio tra le righe
// scendesse sotto questa misura, la card a fuoco si sovrapporrebbe alla riga sopra e sinistra/destra la raggiungerebbero.
// Req: FE-05, FE-12
import type { Direction } from '../input/actions';

export interface Rect {
  left: number;
  top: number;
  width: number;
  height: number;
}

export interface Candidate {
  id: string;
  rect: Rect;
}

const bottom = (r: Rect): number => r.top + r.height;
const cx = (r: Rect): number => r.left + r.width / 2;
const cy = (r: Rect): number => r.top + r.height / 2;

/** Stessa riga: sovrapposizione verticale strettamente positiva (Q111 = A; bordi che si toccano non bastano). */
export function sameRow(a: Rect, b: Rect): boolean {
  return Math.min(bottom(a), bottom(b)) - Math.max(a.top, b.top) > 0;
}

/** Primo candidato con la chiave minima (a parità vince l'ordine dell'elenco, cioè di registrazione). */
function minBy(
  list: readonly Candidate[],
  key: (c: Candidate) => readonly number[],
): Candidate | null {
  let best: Candidate | null = null;
  let bestKey: readonly number[] = [];
  for (const c of list) {
    const k = key(c);
    if (best === null || lessThan(k, bestKey)) {
      best = c;
      bestKey = k;
    }
  }
  return best;
}

/** Confronto lessicografico tra chiavi della stessa lunghezza. */
function lessThan(a: readonly number[], b: readonly number[]): boolean {
  for (let i = 0; i < a.length; i++) {
    const ai = a[i] ?? 0;
    const bi = b[i] ?? 0;
    if (ai !== bi) {
      return ai < bi;
    }
  }
  return false;
}

/**
 * Candidato nella direzione `dir`, regola a righe e colonne (piano 068, par. 5.2):
 * - sinistra/destra: solo i candidati sulla stessa riga con il centro dalla parte della direzione; vince la minima
 *   distanza orizzontale tra i centri, poi la minima distanza verticale;
 * - su/giù: solo i candidati fuori dalla riga corrente con il centro dalla parte della direzione; la riga di arrivo è
 *   quella del candidato con il bordo più vicino (alto per giù, basso per su), poi vince la colonna più vicina.
 * A parità vince il primo nell'elenco. Nessun giro dal bordo opposto: senza candidati, `null`. Nessuno stato.
 */
export function findNext(
  current: Rect,
  candidates: readonly Candidate[],
  dir: Direction,
): string | null {
  const x = cx(current);
  const y = cy(current);

  if (dir === 'left' || dir === 'right') {
    const valid = candidates.filter(
      (c) => sameRow(current, c.rect) && (dir === 'left' ? cx(c.rect) < x : cx(c.rect) > x),
    );
    return minBy(valid, (c) => [Math.abs(cx(c.rect) - x), Math.abs(cy(c.rect) - y)])?.id ?? null;
  }

  const ahead = candidates.filter(
    (c) => !sameRow(current, c.rect) && (dir === 'down' ? cy(c.rect) > y : cy(c.rect) < y),
  );
  const nearest = minBy(ahead, (c) => [dir === 'down' ? c.rect.top : -bottom(c.rect)]);
  if (nearest === null) {
    return null;
  }
  const row = ahead.filter((c) => sameRow(nearest.rect, c.rect));
  return minBy(row, (c) => [Math.abs(cx(c.rect) - x)])?.id ?? null;
}
