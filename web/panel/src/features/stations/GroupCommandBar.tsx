// Barra comandi di gruppo della scheda POSTAZIONI (PN-04, WL-02, Q41 — nessuna voce Fase 2).

import { Button, IconBolt, IconPower, IconWrench, Modal } from '@underdome/design-system';
import { useState } from 'react';
import type { GroupCommandAction } from '../../api/types';
import { it } from '../../i18n/it';

export interface GroupCommandBarProps {
  busyAction: GroupCommandAction | null;
  onExecute: (action: GroupCommandAction) => void;
}

type ConfirmableGroupAction = 'ShutdownIdle' | 'MaintenanceIdle';

export function GroupCommandBar({ busyAction, onExecute }: GroupCommandBarProps) {
  const [confirmAction, setConfirmAction] = useState<ConfirmableGroupAction | null>(null);

  const handleConfirm = () => {
    if (confirmAction === null) {
      return;
    }
    const target = confirmAction;
    setConfirmAction(null);
    onExecute(target);
  };

  const confirmTitle =
    confirmAction === 'ShutdownIdle'
      ? it.stations.groupCommands.confirmShutdownTitle
      : it.stations.groupCommands.confirmMaintenanceTitle;

  const confirmBody =
    confirmAction === 'ShutdownIdle'
      ? it.stations.groupCommands.confirmShutdownBody
      : it.stations.groupCommands.confirmMaintenanceBody;

  return (
    <>
      <div className="stations-group-bar">
        <Button
          variant="secondary"
          loading={busyAction === 'WakeAll'}
          disabled={busyAction !== null}
          onClick={() => {
            onExecute('WakeAll');
          }}
        >
          <IconBolt size={18} />
          <span>{it.stations.groupCommands.wakeAll}</span>
        </Button>

        <Button
          variant="ghost"
          loading={busyAction === 'MaintenanceIdle'}
          disabled={busyAction !== null}
          onClick={() => {
            setConfirmAction('MaintenanceIdle');
          }}
        >
          <IconWrench size={18} />
          <span>{it.stations.groupCommands.maintenanceIdle}</span>
        </Button>

        <Button
          variant="danger"
          loading={busyAction === 'ShutdownIdle'}
          disabled={busyAction !== null}
          onClick={() => {
            setConfirmAction('ShutdownIdle');
          }}
        >
          <IconPower size={18} />
          <span>{it.stations.groupCommands.shutdownIdle}</span>
        </Button>
      </div>

      <Modal
        open={confirmAction !== null}
        title={confirmTitle}
        closeLabel={it.stations.closeModal}
        onClose={() => {
          setConfirmAction(null);
        }}
        size="sm"
        footer={
          <>
            <Button
              variant="ghost"
              onClick={() => {
                setConfirmAction(null);
              }}
            >
              {it.stations.cancel}
            </Button>
            <Button variant="danger" onClick={handleConfirm}>
              {it.stations.confirm}
            </Button>
          </>
        }
      >
        <p className="stations-modal-copy">{confirmBody}</p>
      </Modal>
    </>
  );
}
