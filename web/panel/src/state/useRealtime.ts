import { createContext, useContext } from 'react';
import type { HubConnectionStatus } from '../api/panelHub';
import type { PanelHubEventMap, PanelHubEventName } from '../api/types';

export type PanelHubEventListener<K extends PanelHubEventName> = (
  payload: PanelHubEventMap[K],
) => void;

export interface RealtimeContextValue {
  connectionStatus: HubConnectionStatus;
  subscribe: <K extends PanelHubEventName>(
    event: K,
    listener: PanelHubEventListener<K>,
  ) => () => void;
  onReconnected: (listener: () => void) => () => void;
}

export const RealtimeContext = createContext<RealtimeContextValue | null>(null);

export function useRealtime(): RealtimeContextValue {
  const ctx = useContext(RealtimeContext);
  if (ctx === null) {
    throw new Error('useRealtime deve essere usato dentro RealtimeProvider');
  }
  return ctx;
}
