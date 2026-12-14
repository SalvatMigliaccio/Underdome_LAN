// Hook stato live della scheda POSTAZIONI (piano 024, par. 5.1).
// Carica /api/stations, /api/alerts?open=true, /api/reports/daily e si sincronizza via SignalR.

import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { apiClient, backgroundApiClient } from '../../api/client';
import { AccessRequestStatus, AlertType, StationState } from '../../api/types';
import type {
  AccessRequestView,
  AlertView,
  BillView,
  DailyReportView,
  PanelStationView,
} from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { playAccessRequest, playCriticalAlert } from '../../lib/sound';
import { useRealtime } from '../../state/useRealtime';
import { getDailyReport, listOpenAlerts, listStations } from './stationsApi';

const SOUND_ALERT_TYPES: ReadonlySet<number> = new Set<number>([
  AlertType.StaffCall,
  AlertType.CleanupFailed,
  AlertType.StationOffline,
  AlertType.WakeFailed,
  AlertType.BackupFailed,
  AlertType.BackupDestinationMissing,
  AlertType.AgentError,
]);

export interface UseStationsLiveOptions {
  onSessionClosed?: (bill: BillView) => void;
}

/** background: true per i refetch automatici (eventi SignalR, riconnessione; piano 032, SC-14). */
export interface RefreshOptions {
  background?: boolean;
}

export interface UseStationsLiveResult {
  stations: readonly PanelStationView[];
  pendingRequests: readonly AccessRequestView[];
  alerts: readonly AlertView[];
  dailyReport: DailyReportView | null;
  syncedAtByStation: Readonly<Record<string, number>>;
  nowMs: number;
  loading: boolean;
  error: string | null;
  refreshAll: (options?: RefreshOptions) => Promise<void>;
  refreshDailyReport: (options?: RefreshOptions) => Promise<void>;
  removeAlertLocal: (alertId: string) => void;
  removeRequestLocal: (requestId: string) => void;
}

function sortStationsByNumber(list: PanelStationView[]): PanelStationView[] {
  return [...list].sort((a, b) => a.number - b.number);
}

function extractPendingRequestsFromStations(
  stations: readonly PanelStationView[],
): AccessRequestView[] {
  const result: AccessRequestView[] = [];
  for (const station of stations) {
    if (station.state === StationState.AccessRequested && station.pendingAccessRequest !== null) {
      result.push({
        id: station.pendingAccessRequest.id,
        stationId: station.id,
        stationNumber: station.number,
        stationDisplayName: station.displayName,
        requestedAt: station.pendingAccessRequest.requestedAt,
        expiresAt: station.pendingAccessRequest.expiresAt,
        status: AccessRequestStatus.Pending,
        handledBy: null,
        handledAt: null,
        sessionId: null,
      });
    }
  }
  return result.sort(
    (a, b) => new Date(a.requestedAt).getTime() - new Date(b.requestedAt).getTime(),
  );
}

export function useStationsLive(options: UseStationsLiveOptions = {}): UseStationsLiveResult {
  const { subscribe, onReconnected } = useRealtime();
  const [stations, setStations] = useState<PanelStationView[]>([]);
  const [hubRequests, setHubRequests] = useState<AccessRequestView[]>([]);
  const [alerts, setAlerts] = useState<AlertView[]>([]);
  const [dailyReport, setDailyReport] = useState<DailyReportView | null>(null);
  const [syncedAtByStation, setSyncedAtByStation] = useState<Record<string, number>>({});
  const [nowMs, setNowMs] = useState<number>(() => Date.now());
  const [loading, setLoading] = useState<boolean>(true);
  const [error, setError] = useState<string | null>(null);

  const onSessionClosedRef = useRef(options.onSessionClosed);
  useEffect(() => {
    onSessionClosedRef.current = options.onSessionClosed;
  }, [options.onSessionClosed]);

  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => {
      mountedRef.current = false;
    };
  }, []);

  const refreshDailyReport = useCallback(async (refreshOptions: RefreshOptions = {}) => {
    const client = refreshOptions.background === true ? backgroundApiClient : apiClient;
    try {
      const report = await getDailyReport(client);
      if (mountedRef.current) {
        setDailyReport(report);
      }
    } catch {
      // Il KPI report e' opzionale in caso di errore temporaneo: mantieni l'ultimo valore valido.
    }
  }, []);

  const refreshAll = useCallback(async (refreshOptions: RefreshOptions = {}) => {
    const client = refreshOptions.background === true ? backgroundApiClient : apiClient;
    try {
      const [stationsData, alertsResult, reportResult] = await Promise.all([
        listStations(client),
        listOpenAlerts(client).catch(() => null),
        getDailyReport(client).catch(() => null),
      ]);

      if (!mountedRef.current) {
        return;
      }

      const now = Date.now();
      const sorted = sortStationsByNumber(stationsData);
      const nextSynced: Record<string, number> = {};
      for (const s of sorted) {
        nextSynced[s.id] = now;
      }

      setError(null);
      setStations(sorted);
      setSyncedAtByStation(nextSynced);
      setHubRequests(extractPendingRequestsFromStations(sorted));
      if (alertsResult !== null) {
        setAlerts(alertsResult);
      }
      if (reportResult !== null) {
        setDailyReport(reportResult);
      }
      setNowMs(now);
    } catch (err: unknown) {
      if (!mountedRef.current) {
        return;
      }
      if (err instanceof ApiError) {
        setError(err.message);
      } else {
        setError(it.stations.loadError);
      }
    } finally {
      if (mountedRef.current) {
        setLoading(false);
      }
    }
  }, []);

  useEffect(() => {
    let cancelled = false;
    void Promise.all([
      listStations(),
      listOpenAlerts().catch(() => null),
      getDailyReport().catch(() => null),
    ])
      .then(([stationsData, alertsResult, reportResult]) => {
        if (cancelled || !mountedRef.current) {
          return;
        }
        const now = Date.now();
        const sorted = sortStationsByNumber(stationsData);
        const nextSynced: Record<string, number> = {};
        for (const s of sorted) {
          nextSynced[s.id] = now;
        }
        setError(null);
        setStations(sorted);
        setSyncedAtByStation(nextSynced);
        setHubRequests(extractPendingRequestsFromStations(sorted));
        if (alertsResult !== null) {
          setAlerts(alertsResult);
        }
        if (reportResult !== null) {
          setDailyReport(reportResult);
        }
        setNowMs(now);
        setLoading(false);
      })
      .catch((err: unknown) => {
        if (cancelled || !mountedRef.current) {
          return;
        }
        setError(err instanceof ApiError ? err.message : it.stations.loadError);
        setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, []);

  useEffect(() => {
    const offStation = subscribe('StationChanged', (updated) => {
      const now = Date.now();
      setStations((prev) => {
        const exists = prev.some((s) => s.id === updated.id);
        const next = exists
          ? prev.map((s) => (s.id === updated.id ? updated : s))
          : [...prev, updated];
        return sortStationsByNumber(next);
      });
      setSyncedAtByStation((prev) => ({ ...prev, [updated.id]: now }));
      setNowMs(now);

      setHubRequests((prev) => {
        const filtered = prev.filter((r) => r.stationId !== updated.id);
        if (
          updated.state === StationState.AccessRequested &&
          updated.pendingAccessRequest !== null
        ) {
          filtered.push({
            id: updated.pendingAccessRequest.id,
            stationId: updated.id,
            stationNumber: updated.number,
            stationDisplayName: updated.displayName,
            requestedAt: updated.pendingAccessRequest.requestedAt,
            expiresAt: updated.pendingAccessRequest.expiresAt,
            status: AccessRequestStatus.Pending,
            handledBy: null,
            handledAt: null,
            sessionId: null,
          });
        }
        return filtered.sort(
          (a, b) => new Date(a.requestedAt).getTime() - new Date(b.requestedAt).getTime(),
        );
      });
    });

    const offReqCreated = subscribe('AccessRequestCreated', (req) => {
      playAccessRequest();
      setHubRequests((prev) => {
        if (prev.some((r) => r.id === req.id)) {
          return prev;
        }
        return [...prev, req].sort(
          (a, b) => new Date(a.requestedAt).getTime() - new Date(b.requestedAt).getTime(),
        );
      });
    });

    const offReqResolved = subscribe('AccessRequestResolved', (resolution) => {
      setHubRequests((prev) => prev.filter((r) => r.id !== resolution.id));
    });

    const offSessionClosed = subscribe('SessionClosed', (bill) => {
      onSessionClosedRef.current?.(bill);
      void refreshDailyReport({ background: true });
    });

    const offAlertRaised = subscribe('AlertRaised', (alert) => {
      if (SOUND_ALERT_TYPES.has(alert.type)) {
        playCriticalAlert();
      }
      setAlerts((prev) => {
        if (prev.some((a) => a.id === alert.id)) {
          return prev;
        }
        return [alert, ...prev];
      });
    });

    const offAlertAck = subscribe('AlertAcknowledged', (ack) => {
      setAlerts((prev) => prev.filter((a) => a.id !== ack.alertId));
    });

    const offReconnected = onReconnected(() => {
      void refreshAll({ background: true });
    });

    return () => {
      offStation();
      offReqCreated();
      offReqResolved();
      offSessionClosed();
      offAlertRaised();
      offAlertAck();
      offReconnected();
    };
  }, [subscribe, onReconnected, refreshAll, refreshDailyReport]);

  const hasLiveTickNeed = useMemo(() => {
    if (hubRequests.length > 0) {
      return true;
    }
    return stations.some(
      (s) =>
        s.activeSession?.timeStartedAt != null &&
        !s.activeSession.isPaused &&
        (s.state === StationState.InGame || s.state === StationState.SessionOpen),
    );
  }, [hubRequests.length, stations]);

  useEffect(() => {
    if (!hasLiveTickNeed) {
      return;
    }
    const timer = setInterval(() => {
      setNowMs(Date.now());
    }, 1000);
    return () => {
      clearInterval(timer);
    };
  }, [hasLiveTickNeed]);

  const removeAlertLocal = useCallback((alertId: string) => {
    setAlerts((prev) => prev.filter((a) => a.id !== alertId));
  }, []);

  const removeRequestLocal = useCallback((requestId: string) => {
    setHubRequests((prev) => prev.filter((r) => r.id !== requestId));
  }, []);

  return {
    stations,
    pendingRequests: hubRequests,
    alerts,
    dailyReport,
    syncedAtByStation,
    nowMs,
    loading,
    error,
    refreshAll,
    refreshDailyReport,
    removeAlertLocal,
    removeRequestLocal,
  };
}
