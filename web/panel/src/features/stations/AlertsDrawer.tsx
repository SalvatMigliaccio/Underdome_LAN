// Pannello/drawer avvisi aperti con riconoscimento, motivo dal codice e link diretto risoluzione buchi (PN-05, TR-06, SC-10).

import { Button, IconAlert, IconBell, Modal } from '@underdome/design-system';
import { AlertType } from '../../api/types';
import type { AlertView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatTimeRome } from '../../lib/format';
import { getAlertReason, getAlertTypeDescription } from './alertDetails';
import { formatStationNumber } from './liveEstimate';

export interface AlertsDrawerProps {
  open: boolean;
  alerts: readonly AlertView[];
  busyAlertId: string | null;
  onClose: () => void;
  onAcknowledge: (alert: AlertView) => void;
  onOpenSessionBill?: (sessionId: string) => void;
}

export function AlertsDrawer({
  open,
  alerts,
  busyAlertId,
  onClose,
  onAcknowledge,
  onOpenSessionBill,
}: AlertsDrawerProps) {
  return (
    <Modal
      open={open}
      title={`${it.stations.alerts.title} (${String(alerts.length)})`}
      closeLabel={it.stations.closeModal}
      onClose={onClose}
      size="md"
    >
      {alerts.length === 0 ? (
        <p className="stations-alerts__empty">{it.stations.alerts.empty}</p>
      ) : (
        <ul className="stations-alerts__list">
          {alerts.map((alert) => {
            const isStaffCall = alert.type === AlertType.StaffCall;
            const gapSessionId = alert.type === AlertType.SessionGap ? alert.sessionId : null;
            const isBusy = busyAlertId === alert.id;
            const stationTag =
              alert.stationNumber !== null
                ? it.stations.alerts.stationPrefix(formatStationNumber(alert.stationNumber))
                : null;
            const reason = getAlertReason(alert);

            return (
              <li key={alert.id} className="stations-alerts__item">
                <div className="stations-alerts__icon" aria-hidden="true">
                  {isStaffCall ? <IconBell size={20} /> : <IconAlert size={20} />}
                </div>
                <div className="stations-alerts__content">
                  <div className="stations-alerts__meta">
                    {stationTag !== null ? (
                      <span className="stations-alerts__station">{stationTag}</span>
                    ) : null}
                    <span className="stations-alerts__time">{formatTimeRome(alert.createdAt)}</span>
                  </div>
                  <p className="stations-alerts__message">{getAlertTypeDescription(alert.type)}</p>
                  {reason !== null ? <p className="stations-alerts__reason">{reason}</p> : null}
                </div>
                <div className="stations-alerts__actions">
                  {gapSessionId !== null && onOpenSessionBill !== undefined ? (
                    <Button
                      variant="secondary"
                      size="sm"
                      onClick={() => {
                        onOpenSessionBill(gapSessionId);
                      }}
                    >
                      {it.stations.alerts.resolveGapButton}
                    </Button>
                  ) : null}
                  <Button
                    variant="subtle"
                    size="sm"
                    loading={isBusy}
                    disabled={busyAlertId !== null}
                    onClick={() => {
                      onAcknowledge(alert);
                    }}
                  >
                    {it.stations.alerts.ackButton}
                  </Button>
                </div>
              </li>
            );
          })}
        </ul>
      )}
    </Modal>
  );
}
