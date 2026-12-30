// Scheda principale POSTAZIONI live (piano 024; PN-01..06, PN-09, TR-05, TR-06, WL-02, D-19, D-20, D-22, D-28).

import { Button, Modal, SectionHeading } from '@underdome/design-system';
import { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import { StationState } from '../../api/types';
import type {
  AccessRequestView,
  AlertView,
  BillView,
  GroupCommandAction,
  PanelStationView,
  SingleCommandType,
} from '../../api/types';
import type { PanelTabId } from '../../components/PanelShell';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { AccessRequestBanner } from './AccessRequestBanner';
import { AlertsDrawer } from './AlertsDrawer';
import { BillModal } from './BillModal';
import { DailyKpiStrip } from './DailyKpiStrip';
import { EndAndShutdownModal } from './EndAndShutdownModal';
import { GroupCommandBar } from './GroupCommandBar';
import { getLatestCleanupFailedCode, getLatestCleanupFailedReason } from './alertDetails';
import { StationActionsModal } from './StationActionsModal';
import { StationCard } from './StationCard';
import type { StationPrimaryActionKind } from './StationCard';
import { formatStationNumber } from './liveEstimate';
import {
  acceptAccessRequest,
  acknowledgeAlert,
  closeStationApp,
  endAndShutdownStation,
  endSession,
  issueGroupCommand,
  issueStationCommand,
  openStationSession,
  pauseSession,
  rejectAccessRequest,
  resumeSession,
  retryCleanupSkippingRedirectionCheck,
  sendStationMessage,
  wakeStation,
} from './stationsApi';
import { useStationsLive } from './useStationsLive';
import './StationsPage.css';

export interface StationsPageProps {
  onNavigateTab: (tab: PanelTabId) => void;
  onBadgeCountChange?: (count: number) => void;
}

interface ToastState {
  tone: 'info' | 'error';
  message: string;
}

export function StationsPage({ onNavigateTab, onBadgeCountChange }: StationsPageProps) {
  const [billSessionId, setBillSessionId] = useState<string | null>(null);
  const [billInitial, setBillInitial] = useState<BillView | null>(null);
  const [billOpenedAutomatically, setBillOpenedAutomatically] = useState(false);
  const [selectedStationId, setSelectedStationId] = useState<string | null>(null);
  const [endConfirmStationId, setEndConfirmStationId] = useState<string | null>(null);
  const [endShutdownStationId, setEndShutdownStationId] = useState<string | null>(null);
  const [alertsOpen, setAlertsOpen] = useState<boolean>(false);

  const [busyStationId, setBusyStationId] = useState<string | null>(null);
  const [busyRequestId, setBusyRequestId] = useState<string | null>(null);
  const [busyGroupAction, setBusyGroupAction] = useState<GroupCommandAction | null>(null);
  const [busyAlertId, setBusyAlertId] = useState<string | null>(null);
  const [modalError, setModalError] = useState<string | null>(null);
  const [toast, setToast] = useState<ToastState | null>(null);

  // Evita di riaprire BillModal su SessionClosed dopo un D-20 end-and-shutdown gia' chiuso.
  const settledByShutdownIdsRef = useRef<Set<string>>(new Set());

  const handleSessionClosed = useCallback((bill: BillView) => {
    if (settledByShutdownIdsRef.current.has(bill.sessionId)) {
      settledByShutdownIdsRef.current.delete(bill.sessionId);
      return;
    }
    setBillInitial(bill);
    setBillOpenedAutomatically(true);
    setBillSessionId(bill.sessionId);
  }, []);

  const {
    stations,
    pendingRequests,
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
  } = useStationsLive({ onSessionClosed: handleSessionClosed });

  useEffect(() => {
    onBadgeCountChange?.(pendingRequests.length + alerts.length);
  }, [pendingRequests.length, alerts.length, onBadgeCountChange]);

  const inUseCount = useMemo(
    () =>
      stations.filter(
        (s) => s.state === StationState.InGame || s.state === StationState.SessionOpen,
      ).length,
    [stations],
  );

  const selectedStation = useMemo(
    () => stations.find((s) => s.id === selectedStationId) ?? null,
    [stations, selectedStationId],
  );

  const endConfirmStation = useMemo(
    () => stations.find((s) => s.id === endConfirmStationId) ?? null,
    [stations, endConfirmStationId],
  );

  const endShutdownStation = useMemo(
    () => stations.find((s) => s.id === endShutdownStationId) ?? null,
    [stations, endShutdownStationId],
  );

  const showInfo = useCallback((message: string) => {
    setToast({ tone: 'info', message });
  }, []);

  const showError = useCallback((err: unknown) => {
    const message = err instanceof ApiError ? err.message : it.errors.generic;
    setToast({ tone: 'error', message });
  }, []);

  const handleAcceptRequest = useCallback(
    async (request: AccessRequestView) => {
      setBusyRequestId(request.id);
      try {
        await acceptAccessRequest(request.id);
        removeRequestLocal(request.id);
        showInfo(
          it.stations.accessRequests.acceptedFeedback(formatStationNumber(request.stationNumber)),
        );
      } catch (err: unknown) {
        showError(err);
      } finally {
        setBusyRequestId(null);
      }
    },
    [removeRequestLocal, showInfo, showError],
  );

  const handleRejectRequest = useCallback(
    async (request: AccessRequestView) => {
      setBusyRequestId(request.id);
      try {
        await rejectAccessRequest(request.id);
        removeRequestLocal(request.id);
        showInfo(
          it.stations.accessRequests.rejectedFeedback(formatStationNumber(request.stationNumber)),
        );
      } catch (err: unknown) {
        showError(err);
      } finally {
        setBusyRequestId(null);
      }
    },
    [removeRequestLocal, showInfo, showError],
  );

  const handleOpenSession = useCallback(
    async (station: PanelStationView) => {
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await openStationSession(station.id);
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.commandSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handlePauseSession = useCallback(
    async (station: PanelStationView) => {
      if (station.activeSession === null) {
        return;
      }
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await pauseSession(station.activeSession.sessionId);
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.commandSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handleResumeSession = useCallback(
    async (station: PanelStationView) => {
      if (station.activeSession === null) {
        return;
      }
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await resumeSession(station.activeSession.sessionId);
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.commandSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handleEndSessionConfirmed = useCallback(
    async (station: PanelStationView) => {
      if (station.activeSession === null) {
        return;
      }
      setBusyStationId(station.id);
      setModalError(null);
      try {
        const bill = await endSession(station.activeSession.sessionId);
        setEndConfirmStationId(null);
        setSelectedStationId(null);
        setBillInitial(bill);
        setBillOpenedAutomatically(false);
        setBillSessionId(bill.sessionId);
        void refreshDailyReport();
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [refreshDailyReport, showError],
  );

  const handleSingleCommand = useCallback(
    async (station: PanelStationView, type: SingleCommandType) => {
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await issueStationCommand(station.id, { type });
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.commandSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        if (err instanceof ApiError && err.code === 'session_open_confirm_required') {
          setSelectedStationId(null);
          setEndShutdownStationId(station.id);
          return;
        }
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  // Piano 081 (SC-06, D-22, NF-10): salto del controllo cartelle; il 409 skip_not_applicable usa il testo delle risorse.
  const handleRetryCleanupSkipRedirection = useCallback(
    async (station: PanelStationView) => {
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await retryCleanupSkippingRedirectionCheck(station.id);
        setSelectedStationId(null);
        showInfo(
          it.stations.actionsModal.retryCleanupSkipSent(formatStationNumber(station.number)),
        );
      } catch (err: unknown) {
        if (err instanceof ApiError && err.code === 'skip_not_applicable') {
          setModalError(it.stations.actionsModal.retryCleanupSkipNotApplicable);
          return;
        }
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handleSendMessage = useCallback(
    async (station: PanelStationView, text: string) => {
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await sendStationMessage(station.id, text);
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.sendMessageSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handleCloseApp = useCallback(
    async (station: PanelStationView) => {
      if (station.runningCatalogItemId === null) {
        return;
      }
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await closeStationApp(station.id, station.runningCatalogItemId);
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.commandSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handleWake = useCallback(
    async (station: PanelStationView) => {
      setBusyStationId(station.id);
      setModalError(null);
      try {
        await wakeStation(station.id);
        setSelectedStationId(null);
        showInfo(it.stations.actionsModal.wakeSent(formatStationNumber(station.number)));
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [showInfo, showError],
  );

  const handleEndAndShutdownConfirm = useCallback(
    async (station: PanelStationView, paid: boolean) => {
      setBusyStationId(station.id);
      setModalError(null);
      try {
        const response = await endAndShutdownStation(station.id, paid);
        settledByShutdownIdsRef.current.add(response.bill.sessionId);
        setEndShutdownStationId(null);
        showInfo(
          it.stations.endAndShutdownModal.successFeedback(formatStationNumber(station.number)),
        );
        void refreshDailyReport();
      } catch (err: unknown) {
        const message = err instanceof ApiError ? err.message : it.errors.generic;
        setModalError(message);
        showError(err);
      } finally {
        setBusyStationId(null);
      }
    },
    [refreshDailyReport, showInfo, showError],
  );

  const handleGroupCommand = useCallback(
    async (action: GroupCommandAction) => {
      setBusyGroupAction(action);
      try {
        const response = await issueGroupCommand(action);
        if (action === 'WakeAll') {
          const sent = response.results.filter((r) => r.outcome === 'Sent').length;
          showInfo(it.stations.groupCommands.summaryWakeAll(sent, response.results.length));
        } else if (action === 'ShutdownIdle') {
          const issued = response.results.filter((r) => r.outcome === 'Issued').length;
          showInfo(it.stations.groupCommands.summaryShutdownIdle(issued));
        } else {
          const issued = response.results.filter((r) => r.outcome === 'Issued').length;
          showInfo(it.stations.groupCommands.summaryMaintenanceIdle(issued));
        }
      } catch (err: unknown) {
        showError(err);
      } finally {
        setBusyGroupAction(null);
      }
    },
    [showInfo, showError],
  );

  const handleAcknowledgeAlert = useCallback(
    async (alert: AlertView) => {
      setBusyAlertId(alert.id);
      try {
        await acknowledgeAlert(alert.id);
        removeAlertLocal(alert.id);
      } catch (err: unknown) {
        showError(err);
      } finally {
        setBusyAlertId(null);
      }
    },
    [removeAlertLocal, showError],
  );

  const handlePrimaryAction = useCallback(
    (station: PanelStationView, action: StationPrimaryActionKind) => {
      switch (action) {
        case 'endSession':
          setEndConfirmStationId(station.id);
          break;
        case 'acceptRequest':
          if (station.pendingAccessRequest !== null) {
            void handleAcceptRequest({
              id: station.pendingAccessRequest.id,
              stationId: station.id,
              stationNumber: station.number,
              stationDisplayName: station.displayName,
              requestedAt: station.pendingAccessRequest.requestedAt,
              expiresAt: station.pendingAccessRequest.expiresAt,
              status: 0,
              handledBy: null,
              handledAt: null,
              sessionId: null,
            });
          }
          break;
        case 'openSession':
          void handleOpenSession(station);
          break;
        case 'settleBill':
          if (station.activeSession !== null) {
            setBillInitial(null);
            setBillOpenedAutomatically(false);
            setBillSessionId(station.activeSession.sessionId);
          }
          break;
        case 'exitMaintenance':
          void handleSingleCommand(station, 'ExitMaintenance');
          break;
        case 'retryCleanup':
          void handleSingleCommand(station, 'RetryCleanup');
          break;
        case 'wake':
          void handleWake(station);
          break;
        case 'details':
        default:
          setModalError(null);
          setSelectedStationId(station.id);
          break;
      }
    },
    [handleAcceptRequest, handleOpenSession, handleSingleCommand, handleWake],
  );

  return (
    <div className="stations-page">
      <AccessRequestBanner
        requests={pendingRequests}
        nowMs={nowMs}
        busyRequestId={busyRequestId}
        onAccept={(req) => {
          void handleAcceptRequest(req);
        }}
        onReject={(req) => {
          void handleRejectRequest(req);
        }}
      />

      {toast !== null ? (
        <div
          className={
            toast.tone === 'error'
              ? 'stations-toast stations-toast--error'
              : 'stations-toast stations-toast--info'
          }
          role={toast.tone === 'error' ? 'alert' : 'status'}
        >
          <span>{toast.message}</span>
          <Button
            variant="ghost"
            size="sm"
            onClick={() => {
              setToast(null);
            }}
          >
            {it.stations.dismiss}
          </Button>
        </div>
      ) : null}

      <div className="stations-toolbar">
        <SectionHeading level="h1">
          {it.stations.heading(inUseCount, stations.length)}
        </SectionHeading>
        <GroupCommandBar
          busyAction={busyGroupAction}
          onExecute={(action) => {
            void handleGroupCommand(action);
          }}
        />
      </div>

      {loading && stations.length === 0 ? (
        <p className="stations-state-message" role="status">
          {it.stations.loading}
        </p>
      ) : error !== null && stations.length === 0 ? (
        <div className="stations-error-box" role="alert">
          <p>{error}</p>
          <Button
            variant="secondary"
            onClick={() => {
              void refreshAll();
            }}
          >
            {it.stations.retry}
          </Button>
        </div>
      ) : stations.length === 0 ? (
        <p className="stations-state-message">{it.stations.empty}</p>
      ) : (
        <div className="stations-grid">
          {stations.map((station) => (
            <StationCard
              key={station.id}
              station={station}
              syncedAtMs={syncedAtByStation[station.id] ?? nowMs}
              nowMs={nowMs}
              busy={busyStationId === station.id}
              blockedReason={getLatestCleanupFailedReason(alerts, station.id)}
              onPrimaryAction={handlePrimaryAction}
              onOpenActions={(target) => {
                setModalError(null);
                setSelectedStationId(target.id);
              }}
            />
          ))}
        </div>
      )}

      <DailyKpiStrip
        dailyReport={dailyReport}
        openAlertsCount={alerts.length}
        onGoToCashier={() => {
          onNavigateTab('cassa');
        }}
        onOpenAlerts={() => {
          setAlertsOpen(true);
        }}
      />

      <StationActionsModal
        station={selectedStation}
        blockedReason={
          selectedStation !== null ? getLatestCleanupFailedReason(alerts, selectedStation.id) : null
        }
        lastCleanupFailedCode={
          selectedStation !== null ? getLatestCleanupFailedCode(alerts, selectedStation.id) : null
        }
        onRetryCleanupSkipRedirection={(s) => {
          void handleRetryCleanupSkipRedirection(s);
        }}
        busy={selectedStation !== null && busyStationId === selectedStation.id}
        error={modalError}
        onClose={() => {
          setSelectedStationId(null);
          setModalError(null);
        }}
        onOpenSession={(s) => {
          void handleOpenSession(s);
        }}
        onPauseSession={(s) => {
          void handlePauseSession(s);
        }}
        onResumeSession={(s) => {
          void handleResumeSession(s);
        }}
        onEndSession={(s) => {
          void handleEndSessionConfirmed(s);
        }}
        onOpenBill={(s) => {
          if (s.activeSession !== null) {
            setSelectedStationId(null);
            setBillInitial(null);
            setBillOpenedAutomatically(false);
            setBillSessionId(s.activeSession.sessionId);
          }
        }}
        onSendMessage={(s, text) => {
          void handleSendMessage(s, text);
        }}
        onCloseApp={(s) => {
          void handleCloseApp(s);
        }}
        onSingleCommand={(s, type) => {
          void handleSingleCommand(s, type);
        }}
        onWake={(s) => {
          void handleWake(s);
        }}
        onRequestEndAndShutdown={(s) => {
          setSelectedStationId(null);
          setModalError(null);
          setEndShutdownStationId(s.id);
        }}
      />

      <Modal
        open={endConfirmStation !== null}
        title={it.stations.actionsModal.confirmEndTitle}
        closeLabel={it.stations.closeModal}
        onClose={() => {
          setEndConfirmStationId(null);
        }}
        size="sm"
        footer={
          <>
            <Button
              variant="ghost"
              disabled={busyStationId !== null}
              onClick={() => {
                setEndConfirmStationId(null);
              }}
            >
              {it.stations.cancel}
            </Button>
            <Button
              variant="danger"
              loading={endConfirmStation !== null && busyStationId === endConfirmStation.id}
              onClick={() => {
                if (endConfirmStation !== null) {
                  void handleEndSessionConfirmed(endConfirmStation);
                }
              }}
            >
              {it.stations.actionsModal.confirmEndSubmit}
            </Button>
          </>
        }
      >
        {endConfirmStation !== null ? (
          <p className="stations-modal-copy">
            {it.stations.actionsModal.confirmEndBody(formatStationNumber(endConfirmStation.number))}
          </p>
        ) : null}
      </Modal>

      <EndAndShutdownModal
        station={endShutdownStation}
        submitting={endShutdownStation !== null && busyStationId === endShutdownStation.id}
        error={modalError}
        onClose={() => {
          setEndShutdownStationId(null);
          setModalError(null);
        }}
        onConfirm={(s, paid) => {
          void handleEndAndShutdownConfirm(s, paid);
        }}
      />

      <BillModal
        sessionId={billSessionId}
        initialBill={billInitial}
        openedAutomatically={billOpenedAutomatically}
        onClose={() => {
          setBillSessionId(null);
          setBillInitial(null);
        }}
        onSettled={(bill, paid) => {
          setBillSessionId(null);
          setBillInitial(null);
          showInfo(
            it.stations.billModal.settledFeedback(formatStationNumber(bill.stationNumber), paid),
          );
          void refreshDailyReport();
        }}
      />

      <AlertsDrawer
        open={alertsOpen}
        alerts={alerts}
        busyAlertId={busyAlertId}
        onClose={() => {
          setAlertsOpen(false);
        }}
        onAcknowledge={(alert) => {
          void handleAcknowledgeAlert(alert);
        }}
        onOpenSessionBill={(sessionId) => {
          setAlertsOpen(false);
          setBillInitial(null);
          setBillOpenedAutomatically(false);
          setBillSessionId(sessionId);
        }}
      />
    </div>
  );
}
