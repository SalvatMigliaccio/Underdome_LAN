import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import type { ReactNode } from 'react';
import { createPanelHubConnection } from '../api/panelHub';
import type { HubConnectionStatus, PanelHubConnection } from '../api/panelHub';
import type { PanelHubEventMap, PanelHubEventName } from '../api/types';
import { useAuth } from './useAuth';
import { RealtimeContext } from './useRealtime';
import type { PanelHubEventListener } from './useRealtime';

export interface RealtimeProviderProps {
  children: ReactNode;
  connectionFactory?: () => PanelHubConnection;
}

const SINGLE_ARG_EVENTS = [
  'StationChanged',
  'AccessRequestCreated',
  'AccessRequestResolved',
  'SessionClosed',
  'AlertRaised',
  'CommandStatusChanged',
  'CatalogUpdated',
] as const;

type AnyListener = (payload: unknown) => void;

export function RealtimeProvider({
  children,
  connectionFactory = createPanelHubConnection,
}: RealtimeProviderProps) {
  const { status } = useAuth();
  const [connectionStatus, setConnectionStatus] = useState<HubConnectionStatus>('disconnected');

  const listenersRef = useRef<Map<PanelHubEventName, Set<AnyListener>>>(new Map());
  const reconnectedListenersRef = useRef<Set<() => void>>(new Set());

  const emitEvent = useCallback(
    <K extends PanelHubEventName>(event: K, payload: PanelHubEventMap[K]) => {
      const set = listenersRef.current.get(event);
      if (set === undefined) {
        return;
      }
      for (const listener of set) {
        listener(payload);
      }
    },
    [],
  );

  const subscribe = useCallback(
    <K extends PanelHubEventName>(event: K, listener: PanelHubEventListener<K>) => {
      let set = listenersRef.current.get(event);
      if (set === undefined) {
        set = new Set<AnyListener>();
        listenersRef.current.set(event, set);
      }
      const wrapped = listener as AnyListener;
      set.add(wrapped);

      return () => {
        const current = listenersRef.current.get(event);
        if (current !== undefined) {
          current.delete(wrapped);
          if (current.size === 0) {
            listenersRef.current.delete(event);
          }
        }
      };
    },
    [],
  );

  const onReconnected = useCallback((listener: () => void) => {
    reconnectedListenersRef.current.add(listener);
    return () => {
      reconnectedListenersRef.current.delete(listener);
    };
  }, []);

  useEffect(() => {
    if (status !== 'authenticated') {
      return;
    }

    let disposed = false;
    const connection = connectionFactory();

    const registeredHandlers: { name: string; handler: (...args: unknown[]) => void }[] = [];

    for (const eventName of SINGLE_ARG_EVENTS) {
      const handler = (payload: unknown) => {
        emitEvent(eventName, payload as PanelHubEventMap[typeof eventName]);
      };
      connection.on(eventName, handler);
      registeredHandlers.push({ name: eventName, handler });
    }

    const alertAckHandler = (...args: unknown[]) => {
      const [alertId, acknowledgedBy, acknowledgedAt] = args;
      if (
        typeof alertId === 'string' &&
        typeof acknowledgedBy === 'string' &&
        typeof acknowledgedAt === 'string'
      ) {
        emitEvent('AlertAcknowledged', { alertId, acknowledgedBy, acknowledgedAt });
      }
    };
    connection.on('AlertAcknowledged', alertAckHandler);
    registeredHandlers.push({ name: 'AlertAcknowledged', handler: alertAckHandler });

    connection.onreconnecting(() => {
      if (!disposed) {
        setConnectionStatus('reconnecting');
      }
    });

    connection.onreconnected(() => {
      if (disposed) {
        return;
      }
      setConnectionStatus('connected');
      for (const listener of reconnectedListenersRef.current) {
        listener();
      }
    });

    connection.onclose(() => {
      if (!disposed) {
        setConnectionStatus('disconnected');
      }
    });

    void connection
      .start()
      .then(() => {
        if (!disposed) {
          setConnectionStatus('connected');
        }
      })
      .catch(() => {
        if (!disposed) {
          setConnectionStatus('disconnected');
        }
      });

    return () => {
      disposed = true;
      for (const { name, handler } of registeredHandlers) {
        connection.off(name, handler);
      }
      setConnectionStatus('disconnected');
      void connection.stop().catch(() => {
        // Ignora errori di chiusura in cleanup.
      });
    };
  }, [status, connectionFactory, emitEvent]);

  const effectiveStatus: HubConnectionStatus =
    status === 'authenticated' ? connectionStatus : 'disconnected';

  const value = useMemo(
    () => ({
      connectionStatus: effectiveStatus,
      subscribe,
      onReconnected,
    }),
    [effectiveStatus, subscribe, onReconnected],
  );

  return <RealtimeContext.Provider value={value}>{children}</RealtimeContext.Provider>;
}
