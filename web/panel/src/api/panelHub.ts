// Factory della connessione SignalR verso /hubs/panel con riconnessione automatica (piano 017, 023).

import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';
import { BACKGROUND_HEADER_NAME } from './client';

export const PANEL_HUB_URL = '/hubs/panel';
export const PANEL_HUB_RECONNECT_DELAYS = [0, 1000, 2000, 5000, 10000] as const;

export type HubConnectionStatus = 'connected' | 'reconnecting' | 'disconnected';

/**
 * Sottoinsieme tipizzato di HubConnection usato da RealtimeContext e facilmente mockabile nei test.
 */
export interface PanelHubConnection {
  start(): Promise<void>;
  stop(): Promise<void>;
  on(methodName: string, newMethod: (...args: unknown[]) => void): void;
  off(methodName: string, method: (...args: unknown[]) => void): void;
  onreconnecting(callback: (error?: Error) => void): void;
  onreconnected(callback: (connectionId?: string) => void): void;
  onclose(callback: (error?: Error) => void): void;
}

export function createPanelHubConnection(): PanelHubConnection {
  return (
    new HubConnectionBuilder()
      // La negoziazione e i trasporti HTTP sono richieste automatiche: non rinnovano la sessione.
      // L'upgrade WebSocket non porta header: il server tratta /hubs/panel come non interattivo (piani 029, 032; SC-14).
      .withUrl(PANEL_HUB_URL, { headers: { [BACKGROUND_HEADER_NAME]: '1' } })
      .withAutomaticReconnect([...PANEL_HUB_RECONNECT_DELAYS])
      .configureLogging(LogLevel.Warning)
      .build()
  );
}
