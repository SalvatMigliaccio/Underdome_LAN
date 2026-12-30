import { lazy, Suspense } from 'react';
import { StationApp } from './app/StationApp';
import type { ShellBridge } from './bridge/shellBridge';

export interface AppProps {
  bridge: ShellBridge;
}

// Schermata di diagnostica del 043: solo in sviluppo, con `?diagnostics` nell'indirizzo. Sotto
// `import.meta.env.DEV` l'import dinamico sparisce dal pacchetto di produzione (piano 060, par. 5.8; SC-12).
const DiagnosticsScreen = import.meta.env.DEV
  ? lazy(() => import('./dev/DiagnosticsScreen').then((m) => ({ default: m.DiagnosticsScreen })))
  : null;

function wantsDiagnostics(): boolean {
  return new URLSearchParams(window.location.search).has('diagnostics');
}

export function App({ bridge }: AppProps) {
  if (DiagnosticsScreen !== null && wantsDiagnostics()) {
    return (
      <Suspense fallback={null}>
        <DiagnosticsScreen bridge={bridge} />
      </Suspense>
    );
  }
  return <StationApp bridge={bridge} />;
}
