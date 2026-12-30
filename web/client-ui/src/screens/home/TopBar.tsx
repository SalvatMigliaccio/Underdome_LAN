// Barra superiore della Home (mockup Main): postazione, sezioni LB/RB, tempo e importo dal tick (piano 062, par. 5.2).
// Nessun calcolo: tempo e importo sono quelli dell'agente (TR-07, TR-02).
// Req: TR-07, TR-05, FE-05, AG-02, NF-10
import { IconWifiOff, UnderdomeLogo } from '@underdome/design-system';
import type { SessionTick } from '../../bridge/protocol';
import { formatCents, formatElapsed, formatRate } from '../../format';
import { it } from '../../i18n/it';

const t = it.home;

export interface TopBarSection {
  key: string;
  title: string;
}

export interface TopBarProps {
  stationNumber: number;
  sections: readonly TopBarSection[];
  activeSection: string | null;
  onSectionClick: (key: string) => void;
  tick: SessionTick | null;
  rateCentsPerHour: number;
  serverOnline: boolean;
}

export function TopBar({
  stationNumber,
  sections,
  activeSection,
  onSectionClick,
  tick,
  rateCentsPerHour,
  serverOnline,
}: TopBarProps) {
  return (
    <header className="topbar">
      <div className="topbar__left">
        <UnderdomeLogo variant="kiosk" className="topbar__logo" />
        <div className="topbar__station">{it.stationLabel(stationNumber)}</div>
      </div>

      <nav className="topbar__nav">
        <span className="topbar__key" aria-hidden="true">
          {t.keyLb}
        </span>
        {sections.map((section) => (
          <button
            key={section.key}
            type="button"
            tabIndex={-1}
            className={
              section.key === activeSection ? 'topbar__tab topbar__tab--active' : 'topbar__tab'
            }
            aria-current={section.key === activeSection ? 'true' : undefined}
            onClick={() => {
              onSectionClick(section.key);
            }}
          >
            {section.title}
          </button>
        ))}
        <span className="topbar__key" aria-hidden="true">
          {t.keyRb}
        </span>
      </nav>

      <div className="topbar__right">
        {!serverOnline && (
          <span className="topbar__offline">
            <IconWifiOff size={26} />
            {t.offline}
          </span>
        )}
        {tick !== null &&
          (tick.timeStarted ? (
            <div className="topbar__figure">
              <span className="topbar__label">
                {t.time}
                {tick.isPaused && <span className="topbar__tag">{t.paused}</span>}
              </span>
              <span className="topbar__value">{formatElapsed(tick.effectiveSeconds)}</span>
            </div>
          ) : (
            <div className="topbar__waiting">{t.timeStartsWithFirstGame}</div>
          ))}
        {tick !== null && (
          <div className="topbar__figure">
            <span className="topbar__label">
              {t.amount(formatRate(rateCentsPerHour))}
              {tick.isEstimate && (
                <span className="topbar__tag topbar__tag--muted">{t.estimate}</span>
              )}
            </span>
            <span className="topbar__value topbar__value--amount">
              {tick.timeStarted
                ? formatCents(tick.estimatedAmountCents)
                : t.minimum(formatCents(tick.estimatedAmountCents))}
            </span>
          </div>
        )}
      </div>
    </header>
  );
}
