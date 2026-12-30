// Manutenzione (piano 064, par. 5.3; Q97 = A, Q98 = A): "Postazione in aggiornamento" con la barra a strisce
// indeterminata, nessuna percentuale (arriva con la manutenzione in M8), nessun elemento interattivo.
// Req: MN-01, FE-01, FE-04, NF-10
import { it } from '../i18n/it';
import { StatusScreen } from './StatusScreen';

export interface MaintenanceScreenProps {
  stationNumber: number;
}

export function MaintenanceScreen({ stationNumber }: MaintenanceScreenProps) {
  return (
    <StatusScreen
      stationNumber={stationNumber}
      title={it.maintenance.title}
      text={it.maintenance.text}
      busy
      variant="hazard"
    />
  );
}
