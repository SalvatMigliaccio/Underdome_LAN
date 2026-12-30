// Contesto unico della navigazione con l'unico hook di input installato una volta sola (piano 059, par. 5.4–5.5).
// Req: FE-04, FE-05, FE-06, FE-07, NF-03
import { useLayoutEffect, useState, type ReactNode } from 'react';
import { createUiSounds, type UiSounds } from '../audio/uiSounds';
import { useControllerNavigation, type GetGamepads } from '../input/useControllerNavigation';
import { NavigationContext, ScopeContext } from './context';
import { useNavigationScope } from './hooks';
import { createNavigationController } from './navigationController';

export interface NavigationProviderProps {
  /** Da `usePause(foreground)`: con un gioco in primo piano niente input, suoni né animazioni. */
  paused: boolean;
  /** Dispositivi esclusi dal profilo della postazione (FE-07, Q102). */
  excludedDevices: readonly string[];
  /** Sostituibili nei test. */
  sounds?: UiSounds;
  getGamepads?: GetGamepads;
  children: ReactNode;
}

export function NavigationProvider({
  paused,
  excludedDevices,
  sounds,
  getGamepads,
  children,
}: NavigationProviderProps) {
  const [state] = useState(() => {
    const uiSounds = sounds ?? createUiSounds();
    return { controller: createNavigationController({ sounds: uiSounds }), sounds: uiSounds };
  });

  // Prima degli effetti dell'hook di input: in pausa nessuna azione e nessun suono (par. 5.6–5.7).
  useLayoutEffect(() => {
    state.controller.setPaused(paused);
  }, [state, paused]);

  useControllerNavigation({
    paused,
    excludedDevices,
    onAction: (action) => state.controller.dispatch(action),
    onGesture: () => {
      state.sounds.unlock();
    },
    ...(getGamepads === undefined ? {} : { getGamepads }),
  });

  return (
    <NavigationContext.Provider value={state.controller}>{children}</NavigationContext.Provider>
  );
}

export interface NavigationScopeProps {
  id: string;
  children: ReactNode;
}

/** Ambito modale (conferme, messaggi, menu): cattura la navigazione finché è montato. */
export function NavigationScope({ id, children }: NavigationScopeProps) {
  useNavigationScope(id);
  return <ScopeContext.Provider value={id}>{children}</ScopeContext.Provider>;
}
