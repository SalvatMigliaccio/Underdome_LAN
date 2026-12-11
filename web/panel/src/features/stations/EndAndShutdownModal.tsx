// Modale conferma esplicita D-20 "Termina sessione e spegni" con scelta Pagato / Da pagare dopo (D-19).

import { Button, Modal } from '@underdome/design-system';
import { useState } from 'react';
import type { PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { formatStationNumber } from './liveEstimate';

export interface EndAndShutdownModalProps {
  station: PanelStationView | null;
  submitting: boolean;
  error: string | null;
  onClose: () => void;
  onConfirm: (station: PanelStationView, paid: boolean) => void;
}

export function EndAndShutdownModal({
  station,
  submitting,
  error,
  onClose,
  onConfirm,
}: EndAndShutdownModalProps) {
  const [paid, setPaid] = useState<boolean>(true);

  if (station === null) {
    return null;
  }

  const num = formatStationNumber(station.number);

  return (
    <Modal
      open
      title={it.stations.endAndShutdownModal.title(num)}
      closeLabel={it.stations.closeModal}
      onClose={onClose}
      size="sm"
      footer={
        <>
          <Button variant="ghost" disabled={submitting} onClick={onClose}>
            {it.stations.cancel}
          </Button>
          <Button
            variant="danger"
            loading={submitting}
            onClick={() => {
              onConfirm(station, paid);
            }}
          >
            {it.stations.endAndShutdownModal.confirmButton}
          </Button>
        </>
      }
    >
      <div className="stations-modal-stack">
        <p className="stations-modal-copy">{it.stations.endAndShutdownModal.warning(num)}</p>

        <div
          className="stations-choice-group"
          role="radiogroup"
          aria-label={it.stations.endAndShutdownModal.paymentChoiceLabel}
        >
          <Button
            variant={paid ? 'chip-active' : 'chip'}
            role="radio"
            aria-checked={paid}
            onClick={() => {
              setPaid(true);
            }}
          >
            {it.stations.endAndShutdownModal.paidOption}
          </Button>
          <Button
            variant={!paid ? 'chip-active' : 'chip'}
            role="radio"
            aria-checked={!paid}
            onClick={() => {
              setPaid(false);
            }}
          >
            {it.stations.endAndShutdownModal.unpaidOption}
          </Button>
        </div>

        {error !== null ? (
          <p className="stations-inline-error" role="alert">
            {error}
          </p>
        ) : null}
      </div>
    </Modal>
  );
}
