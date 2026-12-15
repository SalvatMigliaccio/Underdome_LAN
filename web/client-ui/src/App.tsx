import type { ShellBridge } from './bridge/shellBridge';
import { DiagnosticsScreen } from './dev/DiagnosticsScreen';

export interface AppProps {
  bridge: ShellBridge;
}

// M4: schermata provvisoria di diagnostica al posto del segnaposto (piano 043, Q76); M5 la sostituisce.
export function App({ bridge }: AppProps) {
  return <DiagnosticsScreen bridge={bridge} />;
}
