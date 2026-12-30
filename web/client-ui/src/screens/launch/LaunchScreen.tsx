// Schermata Avvio (mockup Avvio, piano 063): numero, launcher e nome del gioco, barra indeterminata, passaggi guidati
// da `launchProgress`, tempo non ancora partito, tempo massimo scaduto ed errori. Il frontend non fa mai partire il
// tempo: mostra solo `GameDetected` e `timeStarted` dall'agente (TR-03, TR-07). Q101 = A: B torna alla home senza
// chiudere nulla (nessun `closeItem`).
// Req: TR-03, TR-07, D-07, AG-07, FE-04, FE-05, FE-06, NF-10
import { HazardStripe } from '@underdome/design-system';
import { useMemo, useRef, useState } from 'react';
import type { SessionTick, ShellCatalogItem, StationSnapshot } from '../../bridge/protocol';
import type { ShellActions } from '../../bridge/useShellState';
import type { LaunchState } from '../../app/launchState';
import { errorText, it } from '../../i18n/it';
import { useFocusable, useNavAction } from '../../navigation/hooks';
import { ControllerLegend } from '../../ui/ControllerLegend';
import { IndeterminateBar } from '../../ui/IndeterminateBar';
import { Notice } from '../../ui/Notice';
import { useNotice } from '../../ui/useNotice';
import { catalogSections, cardNumber } from '../home/catalogSections';
import { stepsFor, type StepStatus } from './launchSteps';
import './LaunchScreen.css';

const t = it.launch;

/** Oltre questa lunghezza il nome passa a 80 px (mockup: 120 px), al massimo su 2 righe (par. 5.3). */
const LONG_NAME_CHARS = 16;

const STATUS_TEXT: Readonly<Record<StepStatus, string>> = {
  done: t.stepDone,
  active: t.stepActive,
  waiting: t.stepWaiting,
};

type Phase = 'running' | 'started' | 'timedOut' | 'failed';

export interface LaunchScreenProps {
  launch: LaunchState;
  snapshot: StationSnapshot;
  tick: SessionTick | null;
  actions: Pick<ShellActions, 'launchItem'>;
  /** Nuovo avvio accettato dopo "Riprova": riapre lo stato dell'avvio della stessa voce. */
  onRetryAccepted: (item: ShellCatalogItem) => void;
  /** "Torna alla home": chiude lo stato dell'avvio, senza chiudere launcher o gioco. */
  onClose: () => void;
}

interface ActionButtonProps {
  id: string;
  label: string;
  primary?: boolean;
  initialFocus?: boolean;
  onConfirm: () => void;
}

function ActionButton({
  id,
  label,
  primary = false,
  initialFocus = false,
  onConfirm,
}: ActionButtonProps) {
  const { ref } = useFocusable({ id, section: 'launch', onConfirm, autoFocus: initialFocus });
  return (
    <button
      ref={ref}
      type="button"
      className={primary ? 'ud-dialog__button ud-dialog__button--primary' : 'ud-dialog__button'}
    >
      {label}
    </button>
  );
}

export function LaunchScreen({
  launch,
  snapshot,
  tick,
  actions,
  onRetryAccepted,
  onClose,
}: LaunchScreenProps) {
  const { item, lastStep } = launch;
  const { notice, showNotice } = useNotice();
  // Tempo già partito prima di questo avvio (secondo gioco della sessione): non si dice "non è ancora partito".
  const [timeStartedAtOpen] = useState(() => tick?.timeStarted === true);
  const retrying = useRef(false);

  useNavAction('back', onClose);

  const number = useMemo(() => {
    const games = catalogSections(snapshot.catalog).find((s) => s.kind === 'games');
    const index = games?.items.findIndex((i) => i.id === item.id) ?? -1;
    return index === -1 ? '' : cardNumber(index);
  }, [snapshot.catalog, item.id]);

  const gameDetected = lastStep === 'GameDetected' || launch.seen.includes('GameDetected');
  const started = gameDetected || (tick?.timeStarted === true && !timeStartedAtOpen);
  let phase: Phase = 'running';
  if (started) phase = 'started';
  else if (lastStep === 'TimedOut') phase = 'timedOut';
  else if (lastStep === 'Failed') phase = 'failed';

  const seen = new Set(launch.seen);
  if (started) seen.add('GameDetected');
  const steps = stepsFor(item.launcher, lastStep, seen);

  const retry = () => {
    if (retrying.current) {
      return;
    }
    retrying.current = true;
    void actions
      .launchItem(item.id)
      .then((result) => {
        if (result.outcome === 'Accepted') {
          onRetryAccepted(item);
        } else {
          showNotice('error', errorText(result.errorCode));
        }
      })
      .finally(() => {
        retrying.current = false;
      });
  };

  const name = item.name.toLocaleUpperCase('it-IT');
  let barTitle: string = t.running;
  if (phase === 'started') barTitle = t.started;
  else if (phase === 'failed') barTitle = t.failedTitle;

  let barClass = 'launch-screen__bar';
  if (phase === 'started') barClass += ' launch-screen__bar--done';
  else if (phase !== 'running') barClass += ' launch-screen__bar--stopped';

  return (
    <div className="launch-screen">
      <HazardStripe size="lg" />
      <main className="launch-screen__main">
        <div className="launch-screen__heading">
          <span className="launch-screen__header">
            {t.header(number, it.launchers[item.launcher])}
          </span>
          <h1
            className={
              name.length > LONG_NAME_CHARS
                ? 'launch-screen__name launch-screen__name--long'
                : 'launch-screen__name'
            }
          >
            {name}
          </h1>
        </div>

        <div className="launch-screen__progress">
          <div className="launch-screen__progress-head">
            <span
              className={
                phase === 'failed'
                  ? 'launch-screen__bar-title launch-screen__bar-title--failed'
                  : 'launch-screen__bar-title'
              }
            >
              {barTitle}
              {phase === 'running' && (
                <span className="launch-screen__cursor" aria-hidden="true">
                  _
                </span>
              )}
            </span>
            {phase !== 'started' && phase !== 'failed' && (
              <span className="launch-screen__hint">{t.mayTakeMinute}</span>
            )}
          </div>
          <IndeterminateBar className={barClass} />
        </div>

        <div className="launch-screen__steps">
          {steps.map((step, index) => (
            <div
              key={step.label}
              className={`launch-screen__step launch-screen__step--${step.status}`}
            >
              <span>
                {t.stepNumber(index + 1)}
                {step.label}
              </span>
              <span className="launch-screen__step-status">{STATUS_TEXT[step.status]}</span>
            </div>
          ))}
        </div>

        {phase === 'timedOut' && (
          <div className="launch-screen__alert" role="status">
            <span className="launch-screen__alert-title">{t.timedOutTitle}</span>
            <span>{t.timedOutText}</span>
          </div>
        )}
        {phase === 'failed' && (
          <div className="launch-screen__alert">
            <span className="launch-screen__alert-title">{errorText(launch.errorCode)}</span>
            <div className="launch-screen__actions">
              <ActionButton
                id="launch-retry"
                label={t.retry}
                primary
                initialFocus
                onConfirm={retry}
              />
              <ActionButton id="launch-home" label={t.backHome} onConfirm={onClose} />
            </div>
          </div>
        )}

        <div className="launch-screen__notes">
          {started && <span className="launch-screen__time">{t.timeStarted}</span>}
          {!started && !timeStartedAtOpen && (
            <span>
              <span className="launch-screen__time">{t.timeNotStartedLead}</span>{' '}
              {t.timeNotStartedRest}
            </span>
          )}
          <span>{t.accountHint}</span>
        </div>
      </main>
      <ControllerLegend
        items={[{ glyph: 'B', label: t.backHome, onClick: onClose }]}
        aside={it.stationLabel(snapshot.stationNumber)}
      />
      <Notice notice={notice} />
    </div>
  );
}
