// Card di un gioco (mockup Main; FE-02, FE-12): numero, launcher, nome, descrizione, "ENTRA →" solo a fuoco.
// Animazioni solo con transform e opacity; linea "scanner" e bagliore solo sulla card a fuoco.
// Req: FE-02, FE-12, FE-11, FE-04, FE-05, FE-06
import { useEffect, useState } from 'react';
import type { ShellCatalogItem } from '../../bridge/protocol';
import { it } from '../../i18n/it';
import { useFocusable } from '../../navigation/hooks';
import './GameCard.css';

export interface CoverProps {
  url: string | null;
  name: string;
  className: string;
}

/** Copertina o segnaposto nero con il nome (senza indirizzo valido o se l'immagine non si carica). */
export function Cover({ url, name, className }: CoverProps) {
  const [failed, setFailed] = useState<string | null>(null);
  if (url === null || failed === url) {
    return (
      <div className={`${className} ${className}--placeholder`} data-testid="cover-placeholder">
        {name}
      </div>
    );
  }
  return (
    <img
      className={className}
      src={url}
      alt=""
      draggable={false}
      onError={() => {
        setFailed(url);
      }}
    />
  );
}

export interface GameCardProps {
  item: ShellCatalogItem;
  number: string;
  section: string;
  coverUrl: string | null;
  initialFocus: boolean;
  busy: boolean;
  /** Il focus è nella sezione GIOCHI ma non su questa card: opacità 0,75. */
  dimmed: boolean;
  reducedMotion: boolean;
  onConfirm: () => void;
  onFocusSection: (section: string) => void;
}

export function GameCard({
  item,
  number,
  section,
  coverUrl,
  initialFocus,
  busy,
  dimmed,
  reducedMotion,
  onConfirm,
  onFocusSection,
}: GameCardProps) {
  const { ref, focused } = useFocusable({
    id: item.id,
    section,
    onConfirm,
    autoFocus: initialFocus,
  });
  useEffect(() => {
    if (focused) {
      onFocusSection(section);
    }
  }, [focused, section, onFocusSection]);

  const classes = ['game-card'];
  if (focused) classes.push('game-card--selected');
  if (dimmed && !focused) classes.push('game-card--dimmed');
  const launcher = it.launchers[item.launcher];

  return (
    <button ref={ref} type="button" className={classes.join(' ')} aria-busy={busy || undefined}>
      <span className="game-card__bar" aria-hidden="true" />
      <span className="game-card__cover-frame">
        {focused && !reducedMotion && (
          <span className="game-card__sweep" data-testid="sweep" aria-hidden="true" />
        )}
        <Cover url={coverUrl} name={item.name} className="game-card__cover" />
      </span>
      <span className="game-card__body">
        <span className="game-card__head">
          <span className="game-card__number" aria-hidden="true">
            {number}
          </span>
          {launcher !== '' && <span className="game-card__launcher">{launcher}</span>}
        </span>
        <span className="game-card__name">{item.name}</span>
        {item.description !== '' && (
          <span className="game-card__description">{item.description}</span>
        )}
        {focused && <span className="game-card__enter">{it.home.enter}</span>}
      </span>
    </button>
  );
}
