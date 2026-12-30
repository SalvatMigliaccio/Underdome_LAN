// Schermata di stato semplice (collegamento, avvio, non disponibile), composta come il mockup Blocco:
// strisce di pericolo, logo, "POSTAZIONE NN", titolo, testo, barra indeterminata facoltativa (piano 060, par. 5.4).
// Nessun elemento interattivo. Variante `hazard` per la manutenzione (piano 064, par. 5.3): titolo arancione e
// barra a strisce al posto del runner.
// Req: FE-01, FE-03, NF-10, MN-01
import { HazardStripe, UnderdomeLogo } from '@underdome/design-system';
import { it } from '../i18n/it';
import { HazardBar } from '../ui/HazardBar';
import { IndeterminateBar } from '../ui/IndeterminateBar';
import './StatusScreen.css';

export interface StatusScreenProps {
  /** Numero della postazione; `null` se non c'è ancora una fotografia. */
  stationNumber: number | null;
  title: string;
  text?: string;
  busy?: boolean;
  variant?: 'default' | 'hazard';
}

export function StatusScreen({
  stationNumber,
  title,
  text,
  busy = false,
  variant = 'default',
}: StatusScreenProps) {
  const hazard = variant === 'hazard';
  return (
    <div className={hazard ? 'status-screen status-screen--hazard' : 'status-screen'}>
      <HazardStripe className="status-screen__hazard" />
      <main className="status-screen__main">
        <UnderdomeLogo variant="kiosk" className="status-screen__logo" />
        {stationNumber !== null && (
          <div className="status-screen__station">{it.stationLabel(stationNumber)}</div>
        )}
        <h1 className="status-screen__title">{title}</h1>
        {text !== undefined && <p className="status-screen__text">{text}</p>}
        {busy && !hazard && <IndeterminateBar className="status-screen__bar" />}
        {busy && hazard && <HazardBar className="status-screen__bar" />}
      </main>
      <HazardStripe className="status-screen__hazard" />
    </div>
  );
}
