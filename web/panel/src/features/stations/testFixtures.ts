// Fixture tipizzate per i test della scheda POSTAZIONI (piano 024).

import {
  AccessRequestStatus,
  ConnectivityState,
  PaymentStatus,
  SessionStatus,
  StationState,
} from '../../api/types';
import type {
  AccessRequestView,
  ActiveSessionView,
  BillView,
  DailyReportView,
  PanelStationView,
  SessionDetailView,
} from '../../api/types';
import type { RealtimeContextValue } from '../../state/useRealtime';

export function makeSession(overrides: Partial<ActiveSessionView> = {}): ActiveSessionView {
  return {
    sessionId: 'sess-1',
    status: SessionStatus.Open,
    openedAt: '2026-12-11T15:00:00Z',
    timeStartedAt: '2026-12-11T15:05:00Z',
    closedAt: null,
    isPaused: false,
    effectiveSeconds: 4320,
    billedSeconds: 4320,
    amountCents: 360,
    rateCentsPerHour: 300,
    minimumMinutes: 30,
    minimumApplied: false,
    unresolvedGaps: 0,
    paymentStatus: PaymentStatus.Unpaid,
    ...overrides,
  };
}

export function makeStation(
  number: number,
  overrides: Partial<PanelStationView> = {},
): PanelStationView {
  return {
    id: `st-${String(number)}`,
    number,
    displayName: `PC ${String(number).padStart(2, '0')}`,
    profileId: 'prof-standard',
    profileName: 'Standard',
    isEnabled: true,
    rateCentsPerHour: number === 11 ? 400 : 300,
    minimumMinutes: 30,
    hasAgentToken: true,
    macAddress: `AA:BB:CC:DD:EE:${String(number).padStart(2, '0')}`,
    lastIp: `192.168.1.${String(100 + number)}`,
    agentVersion: '1.0.0',
    state: StationState.Ready,
    connectivity: ConnectivityState.Online,
    lastSeenAt: '2026-12-11T15:20:00Z',
    wakeExpiresAt: null,
    foregroundApp: null,
    runningCatalogItemId: null,
    runningCatalogItemName: null,
    pendingAccessRequest: null,
    activeSession: null,
    openAlertsCount: 0,
    ...overrides,
  };
}

export function makeAccessRequest(overrides: Partial<AccessRequestView> = {}): AccessRequestView {
  return {
    id: 'req-7',
    stationId: 'st-7',
    stationNumber: 7,
    stationDisplayName: 'PC 07',
    requestedAt: '2026-12-11T15:20:00Z',
    expiresAt: '2026-12-11T15:25:00Z',
    status: AccessRequestStatus.Pending,
    handledBy: null,
    handledAt: null,
    sessionId: null,
    ...overrides,
  };
}

export function makeBill(overrides: Partial<BillView> = {}): BillView {
  return {
    sessionId: 'sess-1',
    stationNumber: 1,
    openedAt: '2026-12-11T14:00:00Z',
    timeStartedAt: '2026-12-11T14:05:00Z',
    closedAt: '2026-12-11T15:17:00Z',
    effectiveSeconds: 4320,
    billedSeconds: 4320,
    minimumApplied: false,
    pausedSeconds: 0,
    rateCentsPerHour: 300,
    minimumMinutes: 30,
    amountCents: 360,
    paymentStatus: PaymentStatus.Unpaid,
    unresolvedGaps: 0,
    isOverridden: false,
    ...overrides,
  };
}

export function makeSessionDetail(overrides: Partial<SessionDetailView> = {}): SessionDetailView {
  return {
    bill: makeBill(),
    stationId: 'st-1',
    stationDisplayName: 'PC 01',
    status: SessionStatus.Closed,
    openedVia: 0,
    openedBy: 'op-max',
    openedByName: 'Max',
    paidAt: null,
    paidBy: null,
    paidByName: null,
    gaps: [],
    adjustments: [],
    events: [],
    ...overrides,
  };
}

export function makeDailyReport(overrides: Partial<DailyReportView> = {}): DailyReportView {
  return {
    date: '2026-12-11',
    timeZone: 'Europe/Rome',
    totalClosedSessions: 4,
    paidSessionsCount: 3,
    unpaidSessionsCount: 1,
    openSessionsCount: 2,
    paidTotalCents: 1850,
    unpaidTotalCents: 360,
    grandTotalCents: 2210,
    byStation: [],
    unpaidSessions: [makeBill()],
    ...overrides,
  };
}

export interface FakeRealtimeController {
  value: RealtimeContextValue;
  emit: <K extends keyof import('../../api/types').PanelHubEventMap>(
    event: K,
    payload: import('../../api/types').PanelHubEventMap[K],
  ) => void;
  triggerReconnected: () => void;
}

export function createFakeRealtime(): FakeRealtimeController {
  const listeners = new Map<string, Set<(payload: unknown) => void>>();
  const reconnectedListeners = new Set<() => void>();

  const subscribe: RealtimeContextValue['subscribe'] = (event, listener) => {
    let set = listeners.get(event);
    if (set === undefined) {
      set = new Set();
      listeners.set(event, set);
    }
    const wrapped = listener as (payload: unknown) => void;
    set.add(wrapped);
    return () => {
      listeners.get(event)?.delete(wrapped);
    };
  };

  const onReconnected: RealtimeContextValue['onReconnected'] = (listener) => {
    reconnectedListeners.add(listener);
    return () => {
      reconnectedListeners.delete(listener);
    };
  };

  return {
    value: {
      connectionStatus: 'connected',
      subscribe,
      onReconnected,
    },
    emit: (event, payload) => {
      const set = listeners.get(event);
      if (set !== undefined) {
        for (const fn of set) {
          fn(payload);
        }
      }
    },
    triggerReconnected: () => {
      for (const fn of reconnectedListeners) {
        fn();
      }
    },
  };
}
