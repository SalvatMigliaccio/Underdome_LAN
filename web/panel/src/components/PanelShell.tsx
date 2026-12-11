import {
  Button,
  HazardStripe,
  IconLock,
  IconVolumeOff,
  IconVolumeOn,
  IconWifiOff,
  PanelHeader,
} from '@underdome/design-system';
import type { PanelNavTab } from '@underdome/design-system';
import { useEffect, useMemo, useState } from 'react';
import type { ReactNode } from 'react';
import { it } from '../i18n/it';
import { formatTimeRome } from '../lib/format';
import { isSoundMuted, setSoundMuted } from '../lib/sound';
import { useAuth } from '../state/useAuth';
import { useRealtime } from '../state/useRealtime';
import './PanelShell.css';

export type PanelTabId = 'postazioni' | 'catalogo' | 'cassa' | 'impostazioni';

export interface PanelShellProps {
  activeTab: PanelTabId;
  onSelectTab: (tab: PanelTabId) => void;
  stationsBadge?: number;
  children: ReactNode;
}

const CLOCK_REFRESH_MS = 15_000;

export function PanelShell({
  activeTab,
  onSelectTab,
  stationsBadge = 0,
  children,
}: PanelShellProps) {
  const { operator, lock } = useAuth();
  const { connectionStatus } = useRealtime();
  const [muted, setMuted] = useState<boolean>(() => isSoundMuted());
  const [now, setNow] = useState<Date>(() => new Date());

  useEffect(() => {
    const timer = setInterval(() => {
      setNow(new Date());
    }, CLOCK_REFRESH_MS);
    return () => {
      clearInterval(timer);
    };
  }, []);

  // Q41: solo le 4 schede M3 (AGGIORNAMENTI nascosta fino a M5).
  const tabs: readonly PanelNavTab[] = useMemo(
    () => [
      {
        id: 'postazioni',
        label: it.tabs.postazioni,
        href: '#/postazioni',
        badge: stationsBadge > 0 ? stationsBadge : undefined,
        badgeLabel: stationsBadge > 0 ? it.header.stationsBadgeLabel(stationsBadge) : undefined,
      },
      { id: 'catalogo', label: it.tabs.catalogo, href: '#/catalogo' },
      { id: 'cassa', label: it.tabs.cassa, href: '#/cassa' },
      { id: 'impostazioni', label: it.tabs.impostazioni, href: '#/impostazioni' },
    ],
    [stationsBadge],
  );

  const handleToggleAudio = () => {
    const nextMuted = !muted;
    setMuted(nextMuted);
    setSoundMuted(nextMuted);
  };

  const handleSelectTab = (tabId: string) => {
    if (
      tabId === 'postazioni' ||
      tabId === 'catalogo' ||
      tabId === 'cassa' ||
      tabId === 'impostazioni'
    ) {
      onSelectTab(tabId);
    }
  };

  const operatorName = operator?.name ?? '';
  const timeText = formatTimeRome(now);

  const rightSlot = (
    <div className="panel-shell__controls">
      <span className="panel-shell__meta">
        {it.header.operatorLabel(operatorName)} · {timeText}
      </span>

      <button
        type="button"
        className="panel-shell__icon-btn"
        aria-pressed={muted}
        aria-label={muted ? it.header.unmuteAudio : it.header.muteAudio}
        title={muted ? it.header.unmuteAudio : it.header.muteAudio}
        onClick={handleToggleAudio}
      >
        {muted ? <IconVolumeOff size={20} /> : <IconVolumeOn size={20} />}
      </button>

      <Button
        variant="ghost"
        size="sm"
        aria-label={it.header.lockButtonAria}
        onClick={() => {
          void lock('manual');
        }}
      >
        <IconLock size={16} />
        <span>{it.header.lockButton}</span>
      </Button>
    </div>
  );

  return (
    <div className="panel-shell">
      <PanelHeader
        title={it.appTitle}
        logoAlt={it.logoAlt}
        tabs={tabs}
        activeTabId={activeTab}
        onSelectTab={handleSelectTab}
        navLabel={it.navLabel}
        rightSlot={rightSlot}
      />
      <HazardStripe size="sm" />

      {connectionStatus !== 'connected' ? (
        <div className="panel-shell__realtime-banner" role="status" aria-live="polite">
          <div className="panel-shell__realtime-inner">
            <IconWifiOff size={18} />
            <span>
              {connectionStatus === 'reconnecting'
                ? it.header.realtimeReconnecting
                : it.header.realtimeDisconnected}
            </span>
          </div>
        </div>
      ) : null}

      <main className="panel-shell__main">{children}</main>
    </div>
  );
}
