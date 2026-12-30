// Sezioni della Home dal catalogo della fotografia (piano 062, par. 5.1): funzione pura, ordine ricevuto.
// Req: FE-02, FE-09, FE-10
import type { ShellCatalogItem } from '../../bridge/protocol';

export const GAMES_ROW = 'games';
export const APPS_ROW = 'apps';

/** Righe riservate riconosciute senza distinguere maiuscole/minuscole e spazi ai bordi ("Games", " apps "). */
function reservedRow(row: string): typeof GAMES_ROW | typeof APPS_ROW | null {
  const normalized = row.trim().toLowerCase();
  return normalized === GAMES_ROW || normalized === APPS_ROW ? normalized : null;
}

export type SectionKind = 'games' | 'tiles';

export interface CatalogSection {
  /** Chiave della sezione di navigazione (`games`, `apps` o `row:<nome>`). */
  key: string;
  kind: SectionKind;
  /** Riga del catalogo: per le righe aggiuntive il titolo è il nome in maiuscolo. */
  row: string;
  items: ShellCatalogItem[];
}

/** GIOCHI, poi LAUNCHER E APP, poi le altre righe nell'ordine in cui compaiono; sezioni vuote escluse. */
export function catalogSections(catalog: readonly ShellCatalogItem[]): CatalogSection[] {
  const byRow = new Map<string, ShellCatalogItem[]>();
  for (const item of catalog) {
    const rowKey = reservedRow(item.row) ?? item.row;
    const list = byRow.get(rowKey);
    if (list === undefined) {
      byRow.set(rowKey, [item]);
    } else {
      list.push(item);
    }
  }
  const sections: CatalogSection[] = [];
  const games = byRow.get(GAMES_ROW);
  if (games !== undefined) {
    sections.push({ key: 'games', kind: 'games', row: GAMES_ROW, items: games });
  }
  const apps = byRow.get(APPS_ROW);
  if (apps !== undefined) {
    sections.push({ key: 'apps', kind: 'tiles', row: APPS_ROW, items: apps });
  }
  for (const [row, items] of byRow) {
    if (row !== GAMES_ROW && row !== APPS_ROW) {
      sections.push({ key: `row:${row}`, kind: 'tiles', row, items });
    }
  }
  return sections;
}

/** Numero della card nella sezione GIOCHI: "01", "02"… */
export function cardNumber(index: number): string {
  return String(index + 1).padStart(2, '0');
}
