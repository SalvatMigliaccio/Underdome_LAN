// Menu sessione dentro la Home (Q100), con l'aspetto del mockup Overlay ma senza sfondo del gioco: in M5 si apre
// solo sopra la Home, nella shell già in primo piano (niente finestre sopra i giochi, AG-11). Ambito modale del 059.
// Req: PN-05, FE-05, FE-06, TR-07, NF-10
import { HazardStripe } from '@underdome/design-system';
import type { SessionTick } from '../../bridge/protocol';
import { formatCents, formatElapsed } from '../../format';
import { it } from '../../i18n/it';
import { useFocusable, useNavAction } from '../../navigation/hooks';
import { NavigationScope } from '../../navigation/NavigationProvider';
import './SessionMenu.css';

const t = it.sessionMenu;

interface MenuItemProps {
  id: string;
  label: string;
  hint: string;
  danger?: boolean;
  initialFocus?: boolean;
  busy?: boolean;
  onConfirm: () => void;
}

function MenuItem({
  id,
  label,
  hint,
  danger = false,
  initialFocus = false,
  busy = false,
  onConfirm,
}: MenuItemProps) {
  const { ref } = useFocusable({ id, section: 'session-menu', onConfirm, autoFocus: initialFocus });
  return (
    <button
      ref={ref}
      type="button"
      className={danger ? 'session-menu__item session-menu__item--danger' : 'session-menu__item'}
      aria-busy={busy || undefined}
    >
      <span className="session-menu__label">{label}</span>
      <span className="session-menu__hint">{hint}</span>
    </button>
  );
}

export interface SessionMenuProps {
  stationNumber: number;
  tick: SessionTick | null;
  busy: boolean;
  onClose: () => void;
  onCallStaff: () => void;
  onEndSession: () => void;
}

function MenuBody({
  stationNumber,
  tick,
  busy,
  onClose,
  onCallStaff,
  onEndSession,
}: SessionMenuProps) {
  useNavAction('back', onClose);
  let time = '—';
  let amount = '—';
  if (tick !== null) {
    time = tick.timeStarted ? formatElapsed(tick.effectiveSeconds) : t.timeNotStarted;
    amount = tick.timeStarted
      ? formatCents(tick.estimatedAmountCents)
      : it.home.minimum(formatCents(tick.estimatedAmountCents));
  }
  return (
    <div
      className="session-menu"
      role="dialog"
      aria-modal="true"
      aria-labelledby="session-menu-title"
    >
      <div className="session-menu__bar" aria-hidden="true" />
      <div className="session-menu__body">
        <h2 id="session-menu-title" className="session-menu__title">
          {t.title}
        </h2>
        <div className="session-menu__figures">
          <div className="session-menu__figure">
            <span className="session-menu__figure-label">{t.station}</span>
            <span className="session-menu__figure-value">
              {String(stationNumber).padStart(2, '0')}
            </span>
          </div>
          <div className="session-menu__figure">
            <span className="session-menu__figure-label">{t.time}</span>
            <span className="session-menu__figure-value">{time}</span>
          </div>
          <div className="session-menu__figure">
            <span className="session-menu__figure-label">{t.amount}</span>
            <span className="session-menu__figure-value session-menu__figure-value--amount">
              {amount}
            </span>
          </div>
        </div>
        <div className="session-menu__items">
          <MenuItem
            id="menu-home"
            label={t.home}
            hint={t.homeHint}
            initialFocus
            onConfirm={onClose}
          />
          <MenuItem
            id="menu-staff"
            label={t.callStaff}
            hint={t.callStaffHint}
            busy={busy}
            onConfirm={onCallStaff}
          />
          <MenuItem
            id="menu-end"
            label={t.endSession}
            hint={t.endSessionHint}
            danger
            onConfirm={onEndSession}
          />
        </div>
      </div>
      <HazardStripe className="session-menu__hazard" />
      <div className="session-menu__footer">{t.footer}</div>
    </div>
  );
}

export function SessionMenu(props: SessionMenuProps) {
  return (
    <div className="ud-dialog-backdrop">
      <NavigationScope id="session-menu">
        <MenuBody {...props} />
      </NavigationScope>
    </div>
  );
}
