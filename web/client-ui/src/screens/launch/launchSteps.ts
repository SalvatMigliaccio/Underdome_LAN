// Passaggi della schermata Avvio guidati da `launchProgress` (piano 063, par. 5.2): funzione pura.
// Il passaggio "Controllo aggiornamenti" è un'indicazione: l'agente sa solo che il launcher è aperto e il gioco no.
// Req: TR-03, NF-10
import type { CatalogLauncher, LaunchStep } from '../../bridge/protocol';
import { it } from '../../i18n/it';

export type StepStatus = 'done' | 'active' | 'waiting';

export interface LaunchStepView {
  label: string;
  status: StepStatus;
}

const t = it.launch;

/** Passaggi da mostrare: tre con un launcher, due con `None`. `seen` più `lastStep` sono i passi ricevuti. */
export function stepsFor(
  launcher: CatalogLauncher,
  lastStep: LaunchStep,
  seen: ReadonlySet<LaunchStep>,
): LaunchStepView[] {
  const has = (step: LaunchStep) => lastStep === step || seen.has(step);
  const gameDone = has('GameDetected');

  if (launcher === 'None') {
    return [
      { label: t.stepOpenGame, status: has('ProcessStarted') || gameDone ? 'done' : 'active' },
      { label: t.stepStartGame, status: gameDone ? 'done' : 'waiting' },
    ];
  }

  const launcherOpen = has('LauncherDetected');
  let updates: StepStatus = 'waiting';
  if (gameDone) {
    updates = 'done';
  } else if (launcherOpen) {
    updates = 'active';
  }
  return [
    {
      label: t.stepOpenLauncher(it.launcherNames[launcher]),
      status: launcherOpen || gameDone ? 'done' : 'active',
    },
    { label: t.stepUpdates, status: updates },
    { label: t.stepStartGame, status: gameDone ? 'done' : 'waiting' },
  ];
}
