// Legenda del controller in basso, come il footer del mockup Main (piano 060, par. 5.5).
// Req: FE-05, FE-01, NF-10
import { it, type ControllerGlyph } from '../i18n/it';
import './ui.css';

export interface LegendItem {
  glyph: ControllerGlyph;
  label: string;
  /** Voce cliccabile col mouse (per esempio "START Menu sessione", piano 062, par. 5.7). */
  onClick?: () => void;
}

export interface ControllerLegendProps {
  items: readonly LegendItem[];
  /** Testo facoltativo a destra. */
  aside?: string;
}

function glyphClass(glyph: ControllerGlyph): string {
  switch (glyph) {
    case 'A':
      return 'ud-legend__glyph ud-legend__glyph--A';
    case 'B':
      return 'ud-legend__glyph ud-legend__glyph--B';
    case 'LB RB':
    case 'START':
      return 'ud-legend__glyph ud-legend__glyph--box';
  }
}

export function ControllerLegend({ items, aside }: ControllerLegendProps) {
  return (
    <footer className="ud-legend">
      <ul className="ud-legend__items">
        {items.map((item) => {
          const content = (
            <>
              <span className={glyphClass(item.glyph)} data-glyph={item.glyph}>
                {it.controllerGlyphs[item.glyph]}
              </span>
              {item.label}
            </>
          );
          return (
            <li key={item.glyph} className="ud-legend__item">
              {item.onClick === undefined ? (
                content
              ) : (
                <button type="button" className="ud-legend__button" onClick={item.onClick}>
                  {content}
                </button>
              )}
            </li>
          );
        })}
      </ul>
      {aside !== undefined && <span className="ud-legend__aside">{aside}</span>}
    </footer>
  );
}
