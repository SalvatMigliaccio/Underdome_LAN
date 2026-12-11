import type { ButtonHTMLAttributes, Ref } from 'react';
import { cx } from './cx';

export type ButtonVariant =
  'primary' | 'secondary' | 'ghost' | 'danger' | 'subtle' | 'chip' | 'chip-active';

export type ButtonSize = 'md' | 'sm' | 'icon';

export interface ButtonProps extends Omit<ButtonHTMLAttributes<HTMLButtonElement>, 'style'> {
  variant?: ButtonVariant;
  size?: ButtonSize;
  loading?: boolean;
  fullWidth?: boolean;
  ref?: Ref<HTMLButtonElement>;
}

export function Button({
  variant = 'primary',
  size = 'md',
  loading = false,
  fullWidth = false,
  type = 'button',
  disabled = false,
  className,
  children,
  ref,
  ...rest
}: ButtonProps) {
  return (
    <button
      ref={ref}
      type={type}
      disabled={disabled || loading}
      aria-busy={loading || undefined}
      className={cx(
        'ud-btn',
        `ud-btn--${variant}`,
        size !== 'md' && `ud-btn--${size}`,
        fullWidth && 'ud-btn--full-width',
        className,
      )}
      {...rest}
    >
      {loading ? <span className="ud-btn__spinner" aria-hidden="true" /> : null}
      {children}
    </button>
  );
}
