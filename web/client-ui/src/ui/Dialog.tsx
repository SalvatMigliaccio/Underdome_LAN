// Cornice comune delle finestre modali della postazione: ambito di navigazione del 059 (la navigazione resta
// dentro, alla chiusura il focus torna dove era), B = gestore `back` (piano 060, par. 5.5).
// Req: FE-05, FE-01
import { useId, type ReactNode } from 'react';
import { useFocusable, useNavAction } from '../navigation/hooks';
import { NavigationScope } from '../navigation/NavigationProvider';
import './ui.css';

export type DialogTone = 'primary' | 'danger';

export interface DialogFrameProps {
  /** Id dell'ambito di navigazione (unico tra le finestre aperte). */
  scopeId: string;
  title: string;
  text: string;
  tone?: DialogTone;
  /** B / Esc. */
  onBack: () => void;
  children: ReactNode;
}

function DialogBody({
  title,
  text,
  tone = 'primary',
  onBack,
  children,
}: Omit<DialogFrameProps, 'scopeId'>) {
  const titleId = useId();
  useNavAction('back', onBack);
  return (
    <div
      role="dialog"
      aria-modal="true"
      aria-labelledby={titleId}
      className={tone === 'danger' ? 'ud-dialog ud-dialog--danger' : 'ud-dialog'}
    >
      <div className="ud-dialog__bar" aria-hidden="true" />
      <div className="ud-dialog__body">
        <h2 id={titleId} className="ud-dialog__title">
          {title}
        </h2>
        <p className="ud-dialog__text">{text}</p>
        <div className="ud-dialog__actions">{children}</div>
      </div>
    </div>
  );
}

export function DialogFrame({ scopeId, ...rest }: DialogFrameProps) {
  return (
    <div className="ud-dialog-backdrop">
      <NavigationScope id={scopeId}>
        <DialogBody {...rest} />
      </NavigationScope>
    </div>
  );
}

export type DialogButtonVariant = 'primary' | 'danger' | 'neutral';

export interface DialogButtonProps {
  id: string;
  label: string;
  variant?: DialogButtonVariant;
  /** Focus iniziale nella finestra (opzione `autoFocus` di useFocusable). */
  initialFocus?: boolean;
  onConfirm: () => void;
}

/** Pulsante navigabile della finestra: A, Invio o clic lo confermano. */
export function DialogButton({
  id,
  label,
  variant = 'neutral',
  initialFocus = false,
  onConfirm,
}: DialogButtonProps) {
  const { ref } = useFocusable({ id, section: 'dialog', onConfirm, autoFocus: initialFocus });
  const className =
    variant === 'neutral' ? 'ud-dialog__button' : `ud-dialog__button ud-dialog__button--${variant}`;
  return (
    <button ref={ref} type="button" className={className} data-nav-id={id}>
      {label}
    </button>
  );
}
