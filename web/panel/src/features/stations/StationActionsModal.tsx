// Menu azioni touch-friendly per singola postazione (PN-03, TR-05, D-20, D-22, D-28; motivo del blocco piano 075, SC-10;
// "Riprova senza controllo cartelle" con conferma piano 081, SC-06).

import {
  Button,
  FormField,
  IconBolt,
  IconLock,
  IconPause,
  IconPlay,
  IconPower,
  IconStop,
  IconWifiOff,
  IconWrench,
  Modal,
  TextArea,
} from '@underdome/design-system';
import { useState } from 'react';
import { ConnectivityState, StationState } from '../../api/types';
import type { PanelStationView, SingleCommandType } from '../../api/types';
import { it } from '../../i18n/it';
import { formatCents, formatTimeRome } from '../../lib/format';
import { formatStationNumber } from './liveEstimate';

export interface StationActionsModalProps {
  station: PanelStationView | null;
  busy: boolean;
  error: string | null;
  onClose: () => void;
  onOpenSession: (station: PanelStationView) => void;
  onPauseSession: (station: PanelStationView) => void;
  onResumeSession: (station: PanelStationView) => void;
  onEndSession: (station: PanelStationView) => void;
  onOpenBill: (station: PanelStationView) => void;
  onSendMessage: (station: PanelStationView, text: string) => void;
  onCloseApp: (station: PanelStationView) => void;
  onSingleCommand: (station: PanelStationView, type: SingleCommandType) => void;
  onWake: (station: PanelStationView) => void;
  onRequestEndAndShutdown: (station: PanelStationView) => void;
  /** Motivo del più recente avviso CleanupFailed aperto, mostrato solo se la postazione è Bloccata (piano 075). */
  blockedReason?: string | null;
  /** Codice del più recente avviso CleanupFailed, riconosciuto o no (piano 081 par. 5.1). */
  lastCleanupFailedCode?: string | null;
  /**
   * Invocata solo dopo la conferma esplicita del salto del controllo cartelle (piano 081, SC-06).
   * Senza callback il pulsante non compare.
   */
  onRetryCleanupSkipRedirection?: (station: PanelStationView) => void;
}

type PendingConfirmation = 'endSession' | 'shutdown' | 'restart' | 'retryCleanupSkip' | null;

const PROFILE_REDIRECTED_CODE = 'profile-redirected';

const MAX_MESSAGE_LENGTH = 500;

export function StationActionsModal({
  station,
  busy,
  error,
  onClose,
  onOpenSession,
  onPauseSession,
  onResumeSession,
  onEndSession,
  onOpenBill,
  onSendMessage,
  onCloseApp,
  onSingleCommand,
  onWake,
  onRequestEndAndShutdown,
  blockedReason = null,
  lastCleanupFailedCode = null,
  onRetryCleanupSkipRedirection,
}: StationActionsModalProps) {
  const [showMessageForm, setShowMessageForm] = useState(false);
  const [messageText, setMessageText] = useState('');
  const [messageError, setMessageError] = useState<string | null>(null);
  const [confirmation, setConfirmation] = useState<PendingConfirmation>(null);

  if (station === null) {
    return null;
  }

  const num = formatStationNumber(station.number);
  const isOnline = station.connectivity === ConnectivityState.Online;
  const isOffline = station.connectivity === ConnectivityState.Offline;
  const hasOpenSession =
    station.state === StationState.SessionOpen || station.state === StationState.InGame;
  const activeSession = station.activeSession;
  const isPaused = activeSession?.isPaused === true;
  const unresolvedGaps = activeSession?.unresolvedGaps ?? 0;

  const canOpenSession = isOnline && station.state === StationState.Ready && station.isEnabled;
  const canPause = hasOpenSession && activeSession !== null && !isPaused;
  const canResume = hasOpenSession && activeSession !== null && isPaused;
  const canEndSession = hasOpenSession && activeSession !== null;
  const canSettleBill = station.state === StationState.Closing && activeSession !== null;
  const canSendMessage =
    isOnline && station.state !== StationState.Off && station.state !== StationState.Booting;
  const canCloseApp = isOnline && station.runningCatalogItemId !== null;
  const canLock =
    isOnline &&
    (station.state === StationState.Ready || station.state === StationState.AccessRequested);
  const canWake = !isOnline && station.macAddress !== null && station.isEnabled;
  const isPowerControlState =
    station.state === StationState.Ready ||
    station.state === StationState.Maintenance ||
    station.state === StationState.Blocked;
  const canRestart = isOnline && isPowerControlState;
  const canShutdownIdle = !hasOpenSession && isOnline && isPowerControlState;
  const canEnterMaintenance =
    isOnline && (station.state === StationState.Ready || station.state === StationState.Blocked);
  const canExitMaintenance = isOnline && station.state === StationState.Maintenance;
  const canRetryCleanup = isOnline && station.state === StationState.Blocked;
  const canRetryCleanupSkip =
    onRetryCleanupSkipRedirection !== undefined &&
    canRetryCleanup &&
    lastCleanupFailedCode === PROFILE_REDIRECTED_CODE;

  const handleClose = () => {
    setShowMessageForm(false);
    setMessageText('');
    setMessageError(null);
    setConfirmation(null);
    onClose();
  };

  const handleSubmitMessage = () => {
    const trimmed = messageText.trim();
    if (trimmed.length === 0 || trimmed.length > MAX_MESSAGE_LENGTH) {
      setMessageError(it.stations.actionsModal.sendMessageRequired);
      return;
    }
    setMessageError(null);
    onSendMessage(station, trimmed);
    setMessageText('');
    setShowMessageForm(false);
  };

  const handleConfirmPending = () => {
    const target = confirmation;
    setConfirmation(null);
    if (target === 'endSession') {
      onEndSession(station);
    } else if (target === 'shutdown') {
      onSingleCommand(station, 'Shutdown');
    } else if (target === 'restart') {
      onSingleCommand(station, 'Restart');
    } else if (target === 'retryCleanupSkip') {
      onRetryCleanupSkipRedirection?.(station);
    }
  };

  const confirmTexts = (() => {
    const texts = it.stations.actionsModal;
    switch (confirmation) {
      case 'endSession':
        return {
          title: texts.confirmEndTitle,
          body: texts.confirmEndBody(num),
          submit: texts.confirmEndSubmit,
        };
      case 'shutdown':
        return {
          title: texts.confirmShutdownTitle,
          body: texts.confirmShutdownBody(num),
          submit: texts.confirmShutdownSubmit,
        };
      case 'retryCleanupSkip':
        return {
          title: texts.confirmRetryCleanupSkipTitle,
          body: texts.confirmRetryCleanupSkipBody(num),
          submit: texts.confirmRetryCleanupSkipSubmit,
        };
      default:
        return {
          title: texts.confirmRestartTitle,
          body: texts.confirmRestartBody(num),
          submit: texts.confirmRestartSubmit,
        };
    }
  })();

  return (
    <Modal
      open
      title={it.stations.actionsModal.title(num, station.displayName)}
      closeLabel={it.stations.closeModal}
      onClose={handleClose}
      size="md"
    >
      <div className="stations-modal-stack">
        {isOffline && station.state !== StationState.Off ? (
          <div className="stations-offline-notice" role="status">
            <IconWifiOff size={18} />
            <span>{it.stations.actionsModal.offlineNotice}</span>
          </div>
        ) : null}

        {station.state === StationState.Blocked && blockedReason !== null ? (
          <p className="stations-blocked-reason" role="status">
            {it.stations.details.blockedCleanupReason(blockedReason)}
          </p>
        ) : null}

        {error !== null ? (
          <p className="stations-inline-error" role="alert">
            {error}
          </p>
        ) : null}

        {confirmation !== null ? (
          <div className="stations-confirm-box" role="region" aria-live="polite">
            <h3 className="stations-confirm-box__title">{confirmTexts.title}</h3>
            <p className="stations-modal-copy">{confirmTexts.body}</p>
            <div className="stations-confirm-box__actions">
              <Button
                variant="ghost"
                disabled={busy}
                onClick={() => {
                  setConfirmation(null);
                }}
              >
                {it.stations.cancel}
              </Button>
              <Button variant="danger" loading={busy} onClick={handleConfirmPending}>
                {confirmTexts.submit}
              </Button>
            </div>
          </div>
        ) : null}

        <section className="stations-actions-section">
          <h3 className="stations-actions-section__title">
            {it.stations.actionsModal.sessionSection}
          </h3>
          <div className="stations-actions-grid">
            <Button
              variant="primary"
              disabled={busy || !canOpenSession}
              onClick={() => {
                onOpenSession(station);
              }}
            >
              <IconPlay size={18} />
              <span>{it.stations.actionsModal.openSession}</span>
            </Button>

            {isPaused ? (
              <Button
                variant="secondary"
                disabled={busy || !canResume}
                onClick={() => {
                  onResumeSession(station);
                }}
              >
                <IconPlay size={18} />
                <span>{it.stations.actionsModal.resumeSession}</span>
              </Button>
            ) : (
              <Button
                variant="secondary"
                disabled={busy || !canPause}
                onClick={() => {
                  onPauseSession(station);
                }}
              >
                <IconPause size={18} />
                <span>{it.stations.actionsModal.pauseSession}</span>
              </Button>
            )}

            <Button
              variant="danger"
              disabled={busy || !canEndSession}
              onClick={() => {
                setConfirmation('endSession');
              }}
            >
              <IconStop size={18} />
              <span>{it.stations.actionsModal.endSession}</span>
            </Button>

            <Button
              variant="secondary"
              disabled={busy || !canSettleBill}
              onClick={() => {
                onOpenBill(station);
              }}
            >
              {it.stations.actionsModal.settleBill}
            </Button>

            {unresolvedGaps > 0 && activeSession !== null ? (
              <Button
                variant="danger"
                disabled={busy}
                onClick={() => {
                  onOpenBill(station);
                }}
              >
                {it.stations.actionsModal.resolveGaps(unresolvedGaps)}
              </Button>
            ) : null}
          </div>
        </section>

        <section className="stations-actions-section">
          <h3 className="stations-actions-section__title">
            {it.stations.actionsModal.controlSection}
          </h3>
          <div className="stations-actions-grid">
            <Button
              variant="subtle"
              disabled={busy || !canSendMessage}
              onClick={() => {
                setShowMessageForm((prev) => !prev);
                setMessageError(null);
              }}
            >
              {it.stations.actionsModal.sendMessage}
            </Button>

            <Button
              variant="subtle"
              disabled={busy || !canCloseApp}
              onClick={() => {
                onCloseApp(station);
              }}
            >
              {it.stations.actionsModal.closeApp}
            </Button>

            <Button
              variant="subtle"
              disabled={busy || !canLock}
              onClick={() => {
                onSingleCommand(station, 'Lock');
              }}
            >
              <IconLock size={16} />
              <span>{it.stations.actionsModal.lock}</span>
            </Button>

            <Button
              variant="secondary"
              disabled={busy || !canWake}
              onClick={() => {
                onWake(station);
              }}
            >
              <IconBolt size={18} />
              <span>{it.stations.actionsModal.wake}</span>
            </Button>

            {station.state === StationState.Maintenance ? (
              <Button
                variant="secondary"
                disabled={busy || !canExitMaintenance}
                onClick={() => {
                  onSingleCommand(station, 'ExitMaintenance');
                }}
              >
                <IconWrench size={16} />
                <span>{it.stations.actionsModal.exitMaintenance}</span>
              </Button>
            ) : (
              <Button
                variant="subtle"
                disabled={busy || !canEnterMaintenance}
                onClick={() => {
                  onSingleCommand(station, 'EnterMaintenance');
                }}
              >
                <IconWrench size={16} />
                <span>{it.stations.actionsModal.enterMaintenance}</span>
              </Button>
            )}

            <Button
              variant="secondary"
              disabled={busy || !canRetryCleanup}
              onClick={() => {
                onSingleCommand(station, 'RetryCleanup');
              }}
            >
              {it.stations.actionsModal.retryCleanup}
            </Button>

            {canRetryCleanupSkip ? (
              <Button
                variant="danger"
                disabled={busy}
                onClick={() => {
                  setConfirmation('retryCleanupSkip');
                }}
              >
                {it.stations.actionsModal.retryCleanupSkip}
              </Button>
            ) : null}

            <Button
              variant="subtle"
              disabled={busy || !canRestart}
              onClick={() => {
                setConfirmation('restart');
              }}
            >
              {it.stations.actionsModal.restart}
            </Button>

            {hasOpenSession ? (
              <Button
                variant="danger"
                disabled={busy}
                onClick={() => {
                  onRequestEndAndShutdown(station);
                }}
              >
                <IconPower size={18} />
                <span>{it.stations.actionsModal.shutdown}</span>
              </Button>
            ) : (
              <Button
                variant="danger"
                disabled={busy || !canShutdownIdle}
                onClick={() => {
                  setConfirmation('shutdown');
                }}
              >
                <IconPower size={18} />
                <span>{it.stations.actionsModal.shutdown}</span>
              </Button>
            )}
          </div>

          {showMessageForm ? (
            <div className="stations-message-form">
              <FormField
                label={it.stations.actionsModal.sendMessageLabel}
                error={messageError ?? undefined}
                required
              >
                <TextArea
                  rows={3}
                  maxLength={MAX_MESSAGE_LENGTH}
                  placeholder={it.stations.actionsModal.sendMessagePlaceholder}
                  value={messageText}
                  onChange={(event) => {
                    setMessageText(event.target.value);
                    if (messageError !== null) {
                      setMessageError(null);
                    }
                  }}
                />
              </FormField>
              <div className="stations-message-form__actions">
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => {
                    setShowMessageForm(false);
                    setMessageError(null);
                  }}
                >
                  {it.stations.cancel}
                </Button>
                <Button variant="primary" size="sm" loading={busy} onClick={handleSubmitMessage}>
                  {it.stations.actionsModal.sendMessageSubmit}
                </Button>
              </div>
            </div>
          ) : null}
        </section>

        <section className="stations-actions-section">
          <h3 className="stations-actions-section__title">
            {it.stations.actionsModal.detailsSection}
          </h3>
          <dl className="stations-tech-grid">
            <div>
              <dt>{it.stations.actionsModal.techProfile}</dt>
              <dd>{station.profileName || it.stations.actionsModal.techNotAvailable}</dd>
            </div>
            <div>
              <dt>{it.stations.actionsModal.techRate}</dt>
              <dd>{it.stations.ratePerHour(formatCents(station.rateCentsPerHour))}</dd>
            </div>
            <div>
              <dt>{it.stations.actionsModal.techMinimum}</dt>
              <dd>{it.stations.actionsModal.techMinimumValue(station.minimumMinutes)}</dd>
            </div>
            <div>
              <dt>{it.stations.actionsModal.techIp}</dt>
              <dd>{station.lastIp ?? it.stations.actionsModal.techNotAvailable}</dd>
            </div>
            <div>
              <dt>{it.stations.actionsModal.techMac}</dt>
              <dd>{station.macAddress ?? it.stations.actionsModal.techNotAvailable}</dd>
            </div>
            <div>
              <dt>{it.stations.actionsModal.techAgent}</dt>
              <dd>{station.agentVersion ?? it.stations.actionsModal.techNotAvailable}</dd>
            </div>
            <div>
              <dt>{it.stations.actionsModal.techLastSeen}</dt>
              <dd>
                {station.lastSeenAt !== null
                  ? formatTimeRome(station.lastSeenAt)
                  : it.stations.actionsModal.techNotAvailable}
              </dd>
            </div>
          </dl>
        </section>
      </div>
    </Modal>
  );
}
