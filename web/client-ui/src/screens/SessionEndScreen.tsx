// Fine sessione (piano 064, par. 5.1–5.2; Q97 = A): conto in `Closing`, pulizia in `Cleaning`. Composizione come il
// mockup Blocco. Tempo e importo sono quelli del tick dell'agente (finale dal server, Q105 = A), mostrati così come
// arrivano: nessun calcolo, nessun arrotondamento (TR-02, TR-07). Nessun elemento interattivo.
// Req: TR-07, TR-02, PN-06, D-19, SC-06, FE-01, FE-04, NF-10
import { HazardStripe, UnderdomeLogo } from '@underdome/design-system';
import type { SessionTick } from '../bridge/protocol';
import { formatCents, formatElapsed, formatRate } from '../format';
import { it } from '../i18n/it';
import { IndeterminateBar } from '../ui/IndeterminateBar';
import './SessionEndScreen.css';

const t = it.sessionEnd;

export interface SessionEndScreenProps {
  phase: 'closing' | 'cleaning';
  stationNumber: number;
  tick: SessionTick | null;
  rateCentsPerHour: number;
  minimumMinutes: number;
}

function Bill({
  tick,
  rateCentsPerHour,
  minimumMinutes,
}: Pick<SessionEndScreenProps, 'rateCentsPerHour' | 'minimumMinutes'> & { tick: SessionTick }) {
  return (
    <>
      <div className="session-end__figures">
        <div className="session-end__figure">
          <span className="session-end__figure-label">{t.totalTime}</span>
          <span className="session-end__figure-value">{formatElapsed(tick.effectiveSeconds)}</span>
        </div>
        <div className="session-end__figure">
          <span className="session-end__figure-label">{t.amount}</span>
          <span className="session-end__figure-value session-end__figure-value--amount">
            {formatCents(tick.estimatedAmountCents)}
          </span>
        </div>
      </div>
      <p className="session-end__note">
        {t.rateLine(formatRate(rateCentsPerHour), minimumMinutes)}
      </p>
    </>
  );
}

export function SessionEndScreen({
  phase,
  stationNumber,
  tick,
  rateCentsPerHour,
  minimumMinutes,
}: SessionEndScreenProps) {
  return (
    <div className="session-end">
      <HazardStripe className="session-end__hazard" />
      <main className="session-end__main">
        <UnderdomeLogo variant="kiosk" className="session-end__logo" />
        <div className="session-end__station">{it.stationLabel(stationNumber)}</div>
        {phase === 'closing' ? (
          <>
            <h1 className="session-end__title">{t.title}</h1>
            {tick !== null && (
              <Bill
                tick={tick}
                rateCentsPerHour={rateCentsPerHour}
                minimumMinutes={minimumMinutes}
              />
            )}
            <div className="session-end__pay">{t.payAtDesk}</div>
            {tick === null && <p className="session-end__note">{t.noBill}</p>}
            {tick !== null && !tick.isFinal && (
              <p className="session-end__note">{t.estimateNote}</p>
            )}
          </>
        ) : (
          <>
            <h1 className="session-end__title">{t.cleaningTitle}</h1>
            <IndeterminateBar className="session-end__bar" />
            <p className="session-end__text">{t.cleaningText}</p>
            <p className="session-end__note">{t.cleaningBye}</p>
          </>
        )}
      </main>
      <HazardStripe className="session-end__hazard" />
      <footer className="session-end__footer">{t.thanks}</footer>
    </div>
  );
}
