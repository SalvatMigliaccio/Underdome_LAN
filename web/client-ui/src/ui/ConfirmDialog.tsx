// Finestra di conferma: focus iniziale su "Annulla", B = Annulla (piano 060, par. 5.5).
// Req: FE-05, NF-10
import { it } from '../i18n/it';
import { DialogButton, DialogFrame, type DialogTone } from './Dialog';

export interface ConfirmDialogProps {
  /** Id dell'ambito di navigazione; predefinito `confirm-dialog`. */
  id?: string;
  title: string;
  text: string;
  /** `danger` per le azioni distruttive (es. "Termina sessione"). */
  tone?: DialogTone;
  confirmLabel?: string;
  cancelLabel?: string;
  onConfirm: () => void;
  onCancel: () => void;
}

export function ConfirmDialog({
  id = 'confirm-dialog',
  title,
  text,
  tone = 'primary',
  confirmLabel = it.dialog.confirm,
  cancelLabel = it.dialog.cancel,
  onConfirm,
  onCancel,
}: ConfirmDialogProps) {
  return (
    <DialogFrame scopeId={id} title={title} text={text} tone={tone} onBack={onCancel}>
      <DialogButton
        id={`${id}-confirm`}
        label={confirmLabel}
        variant={tone}
        onConfirm={onConfirm}
      />
      <DialogButton id={`${id}-cancel`} label={cancelLabel} initialFocus onConfirm={onCancel} />
    </DialogFrame>
  );
}
