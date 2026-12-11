import { useEffect, useId, useRef, type MouseEvent, type ReactNode } from 'react';
import { IconClose } from './Icons';
import { SectionHeading } from './SectionHeading';
import { cx } from './cx';

export type ModalSize = 'sm' | 'md' | 'lg';

export interface ModalProps {
  open: boolean;
  title: string;
  closeLabel: string;
  onClose: () => void;
  footer?: ReactNode;
  size?: ModalSize;
  closeOnBackdrop?: boolean;
  closeOnEscape?: boolean;
  className?: string;
  children: ReactNode;
}

export function Modal({
  open,
  title,
  closeLabel,
  onClose,
  footer,
  size = 'md',
  closeOnBackdrop = true,
  closeOnEscape = true,
  className,
  children,
}: ModalProps) {
  const titleId = useId();
  const dialogRef = useRef<HTMLDivElement>(null);
  const onCloseRef = useRef(onClose);

  useEffect(() => {
    onCloseRef.current = onClose;
  }, [onClose]);

  useEffect(() => {
    if (!open) {
      return;
    }

    const previousActive =
      document.activeElement instanceof HTMLElement ? document.activeElement : null;

    dialogRef.current?.focus();

    const handleKeyDown = (event: KeyboardEvent) => {
      if (closeOnEscape && event.key === 'Escape') {
        event.preventDefault();
        onCloseRef.current();
      }
    };

    document.addEventListener('keydown', handleKeyDown);
    return () => {
      document.removeEventListener('keydown', handleKeyDown);
      if (previousActive?.isConnected) {
        previousActive.focus();
      }
    };
  }, [open, closeOnEscape]);

  if (!open) {
    return null;
  }

  const handleBackdropMouseDown = (event: MouseEvent<HTMLDivElement>) => {
    if (closeOnBackdrop && event.target === event.currentTarget) {
      onClose();
    }
  };

  return (
    <div className="ud-modal-backdrop" role="presentation" onMouseDown={handleBackdropMouseDown}>
      <div
        ref={dialogRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className={cx('ud-modal', `ud-modal--${size}`, className)}
      >
        <div className="ud-modal__bar" aria-hidden="true" />
        <div className="ud-modal__header">
          <SectionHeading level="h2" glow id={titleId}>
            {title}
          </SectionHeading>
          <button
            type="button"
            className="ud-modal__close"
            aria-label={closeLabel}
            onClick={onClose}
          >
            <IconClose size={22} />
          </button>
        </div>
        <div className="ud-modal__body">{children}</div>
        {footer !== undefined ? <div className="ud-modal__footer">{footer}</div> : null}
      </div>
    </div>
  );
}
