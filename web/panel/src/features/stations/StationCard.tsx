// Card singola postazione fedele a Gestore.dc.html (PN-01, PN-16, piano 024 par. 5.2; motivo del blocco piano 075, SC-10).

import { Button, Card, IconMore, StatusBadge } from '@underdome/design-system';
import type { CardBorder, StatusTone } from '@underdome/design-system';
import { ConnectivityState, StationState } from '../../api/types';
import type { PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatCents, formatDuration } from '../../lib/format';
import { estimateLiveSession, formatStationNumber } from './liveEstimate';

export type StationPrimaryActionKind =
  | 'endSession'
  | 'acceptRequest'
  | 'openSession'
  | 'settleBill'
  | 'exitMaintenance'
  | 'retryCleanup'
  | 'wake'
  | 'details';

export interface StationPresentation {
  tone: StatusTone;
  label: string;
  detail: string;
  primaryAction: StationPrimaryActionKind;
  primaryLabel: string;
  primaryDisabled: boolean;
  border: CardBorder;
  pulseRing: boolean;
}

function getStationPresentation(
  station: PanelStationView,
  blockedReason: string | null,
): StationPresentation {
  const isOnline = station.connectivity === ConnectivityState.Online;
  const isOffline = station.connectivity === ConnectivityState.Offline;
  const isWakingUp = station.connectivity === ConnectivityState.WakingUp;
  const isPaused = station.activeSession?.isPaused === true;
  const canWake = !isOnline && station.macAddress !== null && station.isEnabled;

  switch (station.state) {
    case StationState.InGame: {
      const gameLabel =
        station.runningCatalogItemName ??
        station.foregroundApp ??
        (station.profileName.length > 0
          ? `${station.profileName} · ${it.stations.ratePerHour(formatCents(station.rateCentsPerHour))}`
          : it.stations.ratePerHour(formatCents(station.rateCentsPerHour)));
      return {
        tone: 'phosphor',
        label: isPaused ? it.stations.states.paused : it.stations.states.inGame,
        detail: gameLabel,
        primaryAction: 'endSession',
        primaryLabel: it.stations.primaryActions.endSession,
        primaryDisabled: station.activeSession === null,
        border: 'standard',
        pulseRing: false,
      };
    }

    case StationState.SessionOpen:
      return {
        tone: 'muted',
        label: isPaused ? it.stations.states.paused : it.stations.states.sessionOpen,
        detail: it.stations.details.waitingFirstGame,
        primaryAction: 'endSession',
        primaryLabel: it.stations.primaryActions.endSession,
        primaryDisabled: station.activeSession === null,
        border: 'standard',
        pulseRing: false,
      };

    case StationState.AccessRequested:
      return {
        tone: 'yellow',
        label: it.stations.states.accessRequested,
        detail: it.stations.details.accessRequested,
        primaryAction: 'acceptRequest',
        primaryLabel: it.stations.primaryActions.acceptRequest,
        primaryDisabled: !isOnline || station.pendingAccessRequest === null,
        border: 'alert',
        pulseRing: true,
      };

    case StationState.Ready: {
      if (isWakingUp) {
        return {
          tone: 'hazard',
          label: it.stations.states.wakingUp,
          detail: it.stations.details.wakingUp,
          primaryAction: 'details',
          primaryLabel: it.stations.primaryActions.details,
          primaryDisabled: false,
          border: 'standard',
          pulseRing: false,
        };
      }
      if (isOffline) {
        return {
          tone: 'slate',
          label: it.stations.states.offline,
          detail: it.stations.details.offline,
          primaryAction: 'wake',
          primaryLabel: it.stations.primaryActions.wake,
          primaryDisabled: !canWake,
          border: 'standard',
          pulseRing: false,
        };
      }
      return {
        tone: 'accent',
        label: it.stations.states.ready,
        detail: it.stations.details.lockScreen,
        primaryAction: 'openSession',
        primaryLabel: it.stations.primaryActions.openSession,
        primaryDisabled: !station.isEnabled,
        border: 'standard',
        pulseRing: false,
      };
    }

    case StationState.Closing:
      return {
        tone: 'yellow',
        label: it.stations.states.closing,
        detail: it.stations.details.closingSession,
        primaryAction: 'settleBill',
        primaryLabel: it.stations.primaryActions.settleBill,
        primaryDisabled: station.activeSession === null,
        border: 'alert',
        pulseRing: false,
      };

    case StationState.Cleaning:
      return {
        tone: 'muted',
        label: it.stations.states.cleaning,
        detail: it.stations.details.cleaningSession,
        primaryAction: 'details',
        primaryLabel: it.stations.primaryActions.details,
        primaryDisabled: false,
        border: 'standard',
        pulseRing: false,
      };

    case StationState.Maintenance:
      return {
        tone: 'hazard',
        label: it.stations.states.maintenance,
        detail: it.stations.details.maintenanceMode,
        primaryAction: 'exitMaintenance',
        primaryLabel: it.stations.primaryActions.exitMaintenance,
        primaryDisabled: !isOnline,
        border: 'hazard',
        pulseRing: false,
      };

    case StationState.Blocked:
      return {
        tone: 'hazard',
        label: it.stations.states.blocked,
        detail:
          blockedReason !== null
            ? it.stations.details.blockedCleanupReason(blockedReason)
            : it.stations.details.blockedCleanup,
        primaryAction: 'retryCleanup',
        primaryLabel: it.stations.primaryActions.retryCleanup,
        primaryDisabled: !isOnline,
        border: 'hazard',
        pulseRing: false,
      };

    case StationState.Booting:
      return {
        tone: 'hazard',
        label: isWakingUp ? it.stations.states.wakingUp : it.stations.states.booting,
        detail: isWakingUp ? it.stations.details.wakingUp : it.stations.details.booting,
        primaryAction: 'details',
        primaryLabel: it.stations.primaryActions.details,
        primaryDisabled: false,
        border: 'standard',
        pulseRing: false,
      };

    case StationState.Off:
    default:
      if (isWakingUp) {
        return {
          tone: 'hazard',
          label: it.stations.states.wakingUp,
          detail: it.stations.details.wakingUp,
          primaryAction: 'details',
          primaryLabel: it.stations.primaryActions.details,
          primaryDisabled: false,
          border: 'standard',
          pulseRing: false,
        };
      }
      return {
        tone: 'slate',
        label: it.stations.states.off,
        detail: it.stations.details.off,
        primaryAction: 'wake',
        primaryLabel: it.stations.primaryActions.wake,
        primaryDisabled: !canWake,
        border: 'standard',
        pulseRing: false,
      };
  }
}

export interface StationCardProps {
  station: PanelStationView;
  syncedAtMs: number;
  nowMs: number;
  busy: boolean;
  onPrimaryAction: (station: PanelStationView, action: StationPrimaryActionKind) => void;
  onOpenActions: (station: PanelStationView) => void;
  /** Motivo del più recente avviso CleanupFailed aperto, mostrato solo se la postazione è Bloccata (piano 075). */
  blockedReason?: string | null;
}

export function StationCard({
  station,
  syncedAtMs,
  nowMs,
  busy,
  onPrimaryAction,
  onOpenActions,
  blockedReason = null,
}: StationCardProps) {
  const num = formatStationNumber(station.number);
  const presentation = getStationPresentation(station, blockedReason);

  const isOfflineInActiveState =
    station.connectivity === ConnectivityState.Offline &&
    station.state !== StationState.Off &&
    station.state !== StationState.Ready;
  const isWakingInOtherState =
    station.connectivity === ConnectivityState.WakingUp &&
    station.state !== StationState.Off &&
    station.state !== StationState.Ready &&
    station.state !== StationState.Booting;
  const unresolvedGaps = station.activeSession?.unresolvedGaps ?? 0;

  let timeText = '';
  let amountText = '';
  if (station.activeSession !== null) {
    const estimate = estimateLiveSession(station.activeSession, syncedAtMs, nowMs);
    timeText = formatDuration(estimate.effectiveSeconds);
    const formattedAmount = formatCents(estimate.amountCents);
    amountText =
      station.activeSession.timeStartedAt === null
        ? it.stations.minAmountPrefix(formattedAmount)
        : formattedAmount;
  }

  return (
    <Card
      topBarTone={presentation.tone}
      border={presentation.border}
      pulseRing={presentation.pulseRing}
      padded={false}
      className="station-card"
      data-station-number={num}
    >
      <div className="station-card__content">
        <div className="station-card__header">
          <span className="station-card__number">{num}</span>
          <StatusBadge tone={presentation.tone} label={presentation.label} />
        </div>

        {isOfflineInActiveState ||
        isWakingInOtherState ||
        unresolvedGaps > 0 ||
        station.openAlertsCount > 0 ? (
          <div className="station-card__subbadges">
            {isOfflineInActiveState ? (
              <StatusBadge tone="slate" label={it.stations.badges.offline} />
            ) : null}
            {isWakingInOtherState ? (
              <StatusBadge tone="hazard" label={it.stations.badges.wakingUp} />
            ) : null}
            {unresolvedGaps > 0 ? (
              <StatusBadge tone="hazard" label={it.stations.badges.gap(unresolvedGaps)} />
            ) : null}
            {station.openAlertsCount > 0 ? (
              <StatusBadge
                tone="yellow"
                label={it.stations.badges.alerts(station.openAlertsCount)}
              />
            ) : null}
          </div>
        ) : null}

        <p className="station-card__detail" title={presentation.detail}>
          {presentation.detail}
        </p>

        <div className="station-card__metrics">
          <span className="station-card__time">{timeText}</span>
          <span className="station-card__amount">{amountText}</span>
        </div>

        <div className="station-card__actions">
          <Button
            variant="subtle"
            size="sm"
            fullWidth
            loading={busy}
            disabled={busy || presentation.primaryDisabled}
            onClick={() => {
              onPrimaryAction(station, presentation.primaryAction);
            }}
          >
            {presentation.primaryLabel}
          </Button>
          <Button
            variant="subtle"
            size="icon"
            aria-label={it.stations.moreActionsAria(num)}
            onClick={() => {
              onOpenActions(station);
            }}
          >
            <IconMore size={18} />
          </Button>
        </div>
      </div>
    </Card>
  );
}
