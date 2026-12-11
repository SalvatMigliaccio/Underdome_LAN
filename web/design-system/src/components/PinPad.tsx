import { useCallback, useEffect, useRef, useState } from 'react';
import { cx } from './cx';

export interface PinPadLabels {
  groupLabel: string;
  statusLabel: (entered: number, max: number) => string;
  backspace: string;
  submit: string;
}

export interface PinPadProps {
  minLength?: number;
  maxLength?: number;
  disabled?: boolean;
  resetKey?: number | string;
  labels: PinPadLabels;
  onSubmit: (pin: string) => void;
  onChangeLength?: (length: number) => void;
  className?: string;
}

type PinPadInnerProps = Omit<PinPadProps, 'resetKey'>;

const KEYPAD_TOP_DIGITS = ['1', '2', '3', '4', '5', '6', '7', '8', '9'] as const;

function isEditableElement(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) {
    return false;
  }
  const tag = target.tagName;
  return tag === 'INPUT' || tag === 'TEXTAREA' || tag === 'SELECT' || target.isContentEditable;
}

function PinPadInner({
  minLength = 1,
  maxLength = 8,
  disabled = false,
  labels,
  onSubmit,
  onChangeLength,
  className,
}: PinPadInnerProps) {
  const [digits, setDigits] = useState('');

  const digitsRef = useRef(digits);
  const onSubmitRef = useRef(onSubmit);
  const onChangeLengthRef = useRef(onChangeLength);

  useEffect(() => {
    digitsRef.current = digits;
    onChangeLengthRef.current?.(digits.length);
  }, [digits]);

  useEffect(() => {
    onSubmitRef.current = onSubmit;
  }, [onSubmit]);

  useEffect(() => {
    onChangeLengthRef.current = onChangeLength;
  }, [onChangeLength]);

  const appendDigit = useCallback(
    (digit: string) => {
      if (disabled) {
        return;
      }
      setDigits((current) => (current.length < maxLength ? `${current}${digit}` : current));
    },
    [disabled, maxLength],
  );

  const removeLastDigit = useCallback(() => {
    if (disabled) {
      return;
    }
    setDigits((current) => (current.length > 0 ? current.slice(0, -1) : current));
  }, [disabled]);

  const submitCurrent = useCallback(() => {
    if (disabled) {
      return;
    }
    const current = digitsRef.current;
    if (current.length >= minLength) {
      onSubmitRef.current(current);
    }
  }, [disabled, minLength]);

  useEffect(() => {
    if (disabled) {
      return;
    }

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.ctrlKey || event.metaKey || event.altKey || isEditableElement(event.target)) {
        return;
      }

      if (event.key >= '0' && event.key <= '9') {
        event.preventDefault();
        appendDigit(event.key);
        return;
      }

      if (event.key === 'Backspace') {
        event.preventDefault();
        removeLastDigit();
        return;
      }

      if (event.key === 'Enter') {
        event.preventDefault();
        submitCurrent();
      }
    };

    window.addEventListener('keydown', handleKeyDown);
    return () => {
      window.removeEventListener('keydown', handleKeyDown);
    };
  }, [disabled, appendDigit, removeLastDigit, submitCurrent]);

  const canSubmit = !disabled && digits.length >= minLength;
  const canBackspace = !disabled && digits.length > 0;
  const dots = Array.from({ length: maxLength }, (_, index) => index < digits.length);

  return (
    <div className={cx('ud-pinpad', className)} role="group" aria-label={labels.groupLabel}>
      <div className="ud-pinpad__dots" aria-hidden="true">
        {dots.map((filled, index) => (
          <span key={index} className={cx('ud-pinpad__dot', filled && 'ud-pinpad__dot--filled')} />
        ))}
      </div>
      <span className="ud-sr-only" aria-live="polite">
        {labels.statusLabel(digits.length, maxLength)}
      </span>

      <div className="ud-pinpad__grid">
        {KEYPAD_TOP_DIGITS.map((digit) => (
          <button
            key={digit}
            type="button"
            className="ud-pinpad__key"
            disabled={disabled || digits.length >= maxLength}
            onClick={() => {
              appendDigit(digit);
            }}
          >
            {digit}
          </button>
        ))}

        <button
          type="button"
          className="ud-pinpad__key ud-pinpad__key--action"
          disabled={!canBackspace}
          onClick={removeLastDigit}
        >
          {labels.backspace}
        </button>

        <button
          type="button"
          className="ud-pinpad__key"
          disabled={disabled || digits.length >= maxLength}
          onClick={() => {
            appendDigit('0');
          }}
        >
          0
        </button>

        <button
          type="button"
          className="ud-pinpad__key ud-pinpad__key--submit"
          disabled={!canSubmit}
          onClick={submitCurrent}
        >
          {labels.submit}
        </button>
      </div>
    </div>
  );
}

export function PinPad({ resetKey, ...props }: PinPadProps) {
  return <PinPadInner key={resetKey} {...props} />;
}
