// Messaggio del gestore (`showMessage`/`pendingMessage`): A o B chiudono (piano 060, par. 5.5).
// Req: AG-03, NF-10
import type { PendingMessage } from '../bridge/protocol';
import { it } from '../i18n/it';
import { DialogButton, DialogFrame } from './Dialog';

export interface MessageDialogProps {
  message: PendingMessage;
  onClose: () => void;
}

export function MessageDialog({ message, onClose }: MessageDialogProps) {
  return (
    <DialogFrame
      scopeId="staff-message"
      title={it.dialog.staffMessageTitle}
      text={message.text}
      onBack={onClose}
    >
      <DialogButton
        id="staff-message-ok"
        label={it.dialog.ok}
        variant="primary"
        initialFocus
        onConfirm={onClose}
      />
    </DialogFrame>
  );
}
