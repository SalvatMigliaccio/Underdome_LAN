// Riquadro di un launcher o di un'app (mockup Main, piano 062, par. 5.4): logo locale o icona a tratto.
// Req: FE-02, FE-11, FE-05, FE-06
import { useEffect, useState } from 'react';
import type { ShellCatalogItem } from '../../bridge/protocol';
import { useFocusable } from '../../navigation/hooks';
import { IconMonitor } from '../../ui/icons';

export interface AppTileProps {
  item: ShellCatalogItem;
  section: string;
  logoUrl: string | null;
  initialFocus: boolean;
  busy: boolean;
  onConfirm: () => void;
  onFocusSection: (section: string) => void;
}

export function AppTile({
  item,
  section,
  logoUrl,
  initialFocus,
  busy,
  onConfirm,
  onFocusSection,
}: AppTileProps) {
  const { ref, focused } = useFocusable({
    id: item.id,
    section,
    onConfirm,
    autoFocus: initialFocus,
  });
  const [failed, setFailed] = useState<string | null>(null);
  useEffect(() => {
    if (focused) {
      onFocusSection(section);
    }
  }, [focused, section, onFocusSection]);

  return (
    <button ref={ref} type="button" className="app-tile" aria-busy={busy || undefined}>
      {logoUrl !== null && failed !== logoUrl ? (
        <img
          className="app-tile__logo"
          src={logoUrl}
          alt=""
          draggable={false}
          onError={() => {
            setFailed(logoUrl);
          }}
        />
      ) : (
        <IconMonitor className="app-tile__icon" />
      )}
      <span className="app-tile__name">{item.name}</span>
    </button>
  );
}
