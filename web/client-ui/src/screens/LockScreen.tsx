// Schermata Blocco con richiesta di accesso, dal mockup Blocco (piano 061). Tariffa e minimo arrivano dalla
// fotografia (NF-09); nessun calcolo: il tempo parte con il primo gioco (TR-07).
// Req: CV-03, D-08, TR-07, TR-01, PN-12, FE-05, FE-06, FE-01, NF-10, AG-02
import { HazardStripe, UnderdomeLogo } from '@underdome/design-system';
import { useEffect, useRef, useState, type ReactNode } from 'react';
import type { AccessRequestStatus, StationSnapshot } from '../bridge/protocol';
import type { RequestOutcome } from '../bridge/shellBridge';
import type { ShellActions } from '../bridge/useShellState';
import { ACCESS_OUTCOME_VISIBLE_MS } from '../config';
import { formatRate } from '../format';
import { errorText, it } from '../i18n/it';
import { useFocusable, useNavAction } from '../navigation/hooks';
import { Notice } from '../ui/Notice';
import { useNotice } from '../ui/useNotice';
import './LockScreen.css';

const t = it.lock;

type Panel = 'idle' | 'pending' | 'rejected' | 'expired';

export interface LockScreenProps {
  snapshot: StationSnapshot;
  accessStatus: AccessRequestStatus;
  actions: Pick<ShellActions, 'requestAccess' | 'cancelAccessRequest'>;
}

interface LockButtonProps {
  id: string;
  className: string;
  disabled?: boolean;
  busy?: boolean;
  onConfirm: () => void;
  children: ReactNode;
}

/** Pulsante navigabile; `disabled` qui vuol dire `aria-disabled`: resta focalizzabile ma A non fa nulla. */
function LockButton({
  id,
  className,
  disabled = false,
  busy = false,
  onConfirm,
  children,
}: LockButtonProps) {
  const { ref } = useFocusable({ id, section: 'lock', onConfirm, autoFocus: true });
  return (
    <button
      ref={ref}
      type="button"
      className={className}
      aria-disabled={disabled || undefined}
      aria-busy={busy || undefined}
    >
      {children}
    </button>
  );
}

function PendingBox({ onCancel }: { onCancel: () => void }) {
  useNavAction('back', onCancel);
  return (
    <div className="lock__box lock__box--pending">
      <span className="lock__box-title lock__box-title--pending">
        {t.requestSentTitle}
        <span className="lock__cursor" aria-hidden="true">
          _
        </span>
      </span>
      <span className="lock__box-text">{t.requestSentText}</span>
      <LockButton id="lock-cancel" className="lock__cancel" onConfirm={onCancel}>
        {t.cancelRequest}
      </LockButton>
    </div>
  );
}

export function LockScreen({ snapshot, accessStatus, actions }: LockScreenProps) {
  const { notice, showNotice } = useNotice();
  const sending = useRef(false);
  const [busy, setBusy] = useState(false);

  // Esito negativo visibile finché non scade ACCESS_OUTCOME_VISIBLE_MS o il cliente richiede di nuovo.
  const [outcomeHidden, setOutcomeHidden] = useState(false);
  const [seenStatus, setSeenStatus] = useState(accessStatus);
  if (seenStatus !== accessStatus) {
    setSeenStatus(accessStatus);
    setOutcomeHidden(false);
  }
  const showsOutcome =
    (accessStatus === 'Rejected' || accessStatus === 'Expired') && !outcomeHidden;
  useEffect(() => {
    if (!showsOutcome) {
      return;
    }
    const timer = setTimeout(() => {
      setOutcomeHidden(true);
    }, ACCESS_OUTCOME_VISIBLE_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [showsOutcome, accessStatus]);

  const pending = snapshot.state === 'AccessRequested' || accessStatus === 'Pending';
  const offline = !snapshot.serverOnline && !pending;
  let panel: Panel = 'idle';
  if (pending) {
    panel = 'pending';
  } else if (showsOutcome) {
    panel = accessStatus === 'Rejected' ? 'rejected' : 'expired';
  }

  const report = (result: RequestOutcome) => {
    if (result.outcome !== 'Accepted') {
      showNotice('error', errorText(result.errorCode));
    }
  };

  const request = () => {
    if (offline || sending.current) {
      return;
    }
    sending.current = true;
    setBusy(true);
    setOutcomeHidden(true);
    void actions
      .requestAccess()
      .then(report)
      .finally(() => {
        sending.current = false;
        setBusy(false);
      });
  };

  const cancel = () => {
    void actions.cancelAccessRequest().then(report);
  };

  const outcome =
    panel === 'rejected'
      ? { title: t.rejectedTitle, text: t.rejectedText }
      : { title: t.expiredTitle, text: t.expiredText };

  return (
    <div className="lock">
      <HazardStripe className="lock__hazard" />
      <main className="lock__main">
        <UnderdomeLogo variant="kiosk" className="lock__logo" />
        <div className="lock__station">{it.stationLabel(snapshot.stationNumber)}</div>

        {panel === 'idle' && (
          <LockButton
            id="lock-request"
            className="lock__request"
            disabled={offline}
            busy={busy}
            onConfirm={request}
          >
            <span className="lock__glyph" aria-hidden="true">
              {it.controllerGlyphs.A}
            </span>
            <span className="lock__request-label">{t.requestAccess}</span>
          </LockButton>
        )}
        {panel === 'pending' && <PendingBox onCancel={cancel} />}
        {(panel === 'rejected' || panel === 'expired') && (
          <div className="lock__box lock__box--outcome" role="status">
            <span className="lock__box-title lock__box-title--outcome">{outcome.title}</span>
            <span className="lock__box-text">{outcome.text}</span>
            <LockButton
              id="lock-retry"
              className="lock__retry"
              disabled={offline}
              busy={busy}
              onConfirm={request}
            >
              {t.retry}
            </LockButton>
          </div>
        )}

        {offline && (
          <p className="lock__offline" role="alert">
            {t.serverOffline}
          </p>
        )}

        <div className="lock__info">
          <span>{formatRate(snapshot.rateCentsPerHour)}</span>
          <span className="lock__sep" aria-hidden="true">
            |
          </span>
          <span>{t.minimum(snapshot.minimumMinutes)}</span>
          <span className="lock__sep" aria-hidden="true">
            |
          </span>
          <span>{t.timeStartsWithFirstGame}</span>
        </div>
      </main>
      <div className="lock__hint">{t.hint}</div>
      <HazardStripe className="lock__hazard" />
      <Notice notice={notice} />
    </div>
  );
}
