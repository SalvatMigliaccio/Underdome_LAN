// Factory della connessione SignalR verso /hubs/panel con riconnessione automatica (piano 017, 023).

import { HubConnectionBuilder, LogLevel } from '@microsoft/signalr';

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
  return new HubConnectionBuilder()
    .withUrl(PANEL_HUB_URL)
    .withAutomaticReconnect([...PANEL_HUB_RECONNECT_DELAYS])
    .configureLogging(LogLevel.Warning)
    .build();
}
