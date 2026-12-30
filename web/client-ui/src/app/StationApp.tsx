// Struttura definitiva del frontend della postazione (piano 060): stato dall'agente, pausa, navigazione unica,
// palco scalato, schermata scelta dallo stato, messaggio del gestore. Le schermate 061–064 si agganciano in
// `ScreenView`. Avvio: piano 063; Fine sessione e Manutenzione: piano 064.
// Req: FE-01, FE-02, FE-03, FE-04, FE-07, AG-03, TR-07, TR-03, CV-03, NF-04, MN-01, D-19
import { useCallback, useState } from 'react';
import type { AccessRequestStatus, SessionTick, StationSnapshot } from '../bridge/protocol';
import type { ShellBridge } from '../bridge/shellBridge';
import { useShellState, type ShellActions } from '../bridge/useShellState';
import { it } from '../i18n/it';
import { usePause } from '../input/usePause';
import { NavigationProvider } from '../navigation/NavigationProvider';
import { HomeScreen } from '../screens/home/HomeScreen';
import { LaunchScreen } from '../screens/launch/LaunchScreen';
import { LockScreen } from '../screens/LockScreen';
import { MaintenanceScreen } from '../screens/MaintenanceScreen';
import { SessionEndScreen } from '../screens/SessionEndScreen';
import { StatusScreen } from '../screens/StatusScreen';
import { MessageDialog } from '../ui/MessageDialog';
import { Stage } from './Stage';
import { AGENT_LINK_DOWN_GRACE_MS } from '../config';
import { useLaunchState, type LaunchControls } from './launchState';
import { screenFor, type ScreenKind } from './screenFor';
import { useGrace } from './useGrace';
import '../ui/ui.css';
import './StationApp.css';

const NO_DEVICES: readonly string[] = [];

interface ScreenViewProps {
  kind: ScreenKind;
  snapshot: StationSnapshot | null;
  accessStatus: AccessRequestStatus;
  tick: SessionTick | null;
  mediaBaseUrl: string | null;
  actions: ShellActions;
  launchControls: LaunchControls;
}

function ScreenView({
  kind,
  snapshot,
  accessStatus,
  tick,
  mediaBaseUrl,
  actions,
  launchControls,
}: ScreenViewProps) {
  if (snapshot === null || kind === 'connecting') {
    // Q108 = A: dopo una caduta il numero viene dall'ultima fotografia; all'avvio non c'è.
    return (
      <StatusScreen
        stationNumber={snapshot?.stationNumber ?? null}
        title={it.status.connectingTitle}
        text={it.status.connectingText}
        busy
      />
    );
  }
  const station = snapshot.stationNumber;
  switch (kind) {
    case 'booting':
      return (
        <StatusScreen
          stationNumber={station}
          title={it.status.bootingTitle}
          text={it.status.bootingText}
          busy
        />
      );
    case 'unavailable':
      return (
        <StatusScreen
          stationNumber={station}
          title={it.status.unavailableTitle}
          text={it.status.unavailableText}
        />
      );
    case 'lock':
      return <LockScreen snapshot={snapshot} accessStatus={accessStatus} actions={actions} />;
    case 'home':
      return (
        <HomeScreen
          snapshot={snapshot}
          tick={tick}
          mediaBaseUrl={mediaBaseUrl}
          actions={actions}
          onGameLaunched={launchControls.start}
        />
      );
    case 'launch':
      return launchControls.launch === null ? null : (
        <LaunchScreen
          launch={launchControls.launch}
          snapshot={snapshot}
          tick={tick}
          actions={actions}
          onRetryAccepted={launchControls.start}
          onClose={launchControls.clear}
        />
      );
    case 'maintenance':
      return <MaintenanceScreen stationNumber={station} />;
    case 'sessionEnd':
      return (
        <SessionEndScreen
          phase={snapshot.state === 'Cleaning' ? 'cleaning' : 'closing'}
          stationNumber={station}
          tick={tick}
          rateCentsPerHour={snapshot.rateCentsPerHour}
          minimumMinutes={snapshot.minimumMinutes}
        />
      );
  }
}

export interface StationAppProps {
  bridge: ShellBridge;
}

export function StationApp({ bridge }: StationAppProps) {
  const shell = useShellState(bridge);
  const { snapshot, message } = shell;
  const launchControls = useLaunchState(bridge, snapshot?.state);

  // Pipe verso l'agente giù, o fotografia dopo il ricollegamento non ancora arrivata (piano 067, par. 5.5). Con
  // 'unknown' (shell vecchia, pagina appena aperta) vale la sola regola della fotografia, come nel 060.
  const agentReachable = shell.agentLink !== 'down' && !shell.resyncPending;
  // "Collegamento in corso" solo dopo AGENT_LINK_DOWN_GRACE_MS; nel frattempo resta la schermata di prima con le
  // azioni del cliente bloccate (navigazione in pausa), e un ricollegamento entro il ritardo non mostra nulla.
  const showConnecting = useGrace(!agentReachable, AGENT_LINK_DOWN_GRACE_MS);
  const inGrace = !agentReachable && !showConnecting;
  const paused = usePause(shell.foreground) || inGrace;
  const kind = screenFor(snapshot, launchControls.launch !== null, !showConnecting);

  // Messaggi del gestore già chiusi, per `receivedAt`: solo in memoria, nulla resta nel profilo (piano 060, par. 8).
  const [dismissed, setDismissed] = useState<ReadonlySet<string>>(() => new Set());
  const closeMessage = useCallback((receivedAt: string) => {
    setDismissed((current) => new Set(current).add(receivedAt));
  }, []);
  const showMessage =
    message !== null && kind !== 'connecting' && !dismissed.has(message.receivedAt);

  return (
    <NavigationProvider
      paused={paused}
      excludedDevices={snapshot?.excludedInputDevices ?? NO_DEVICES}
    >
      <Stage>
        <div key={kind} className="station-app__screen" data-screen={kind}>
          <ScreenView
            kind={kind}
            snapshot={snapshot}
            accessStatus={shell.accessStatus}
            tick={shell.tick}
            mediaBaseUrl={shell.mediaBaseUrl}
            actions={shell.actions}
            launchControls={launchControls}
          />
        </div>
        {showMessage && (
          <MessageDialog
            key={message.receivedAt}
            message={message}
            onClose={() => {
              closeMessage(message.receivedAt);
            }}
          />
        )}
      </Stage>
    </NavigationProvider>
  );
}
