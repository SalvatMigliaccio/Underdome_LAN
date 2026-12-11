import type { HTMLAttributes, ReactNode } from 'react';
import type { StatusTone } from './StatusBadge';
import { cx } from './cx';

export type CardBorder = 'standard' | 'alert' | 'hazard' | 'none';

export interface CardProps extends Omit<HTMLAttributes<HTMLDivElement>, 'style'> {
  topBarTone?: StatusTone;
  border?: CardBorder;
  pulseRing?: boolean;
  padded?: boolean;
  children: ReactNode;
}

export function Card({
  topBarTone,
  border = 'standard',
  pulseRing = false,
  padded = true,
  className,
  children,
  ...rest
}: CardProps) {
  return (
    <div
      className={cx('ud-card', `ud-card--border-${border}`, pulseRing && 'ud-ring', className)}
      {...rest}
    >
      {topBarTone ? (
        <div className={cx('ud-card__bar', `ud-card__bar--${topBarTone}`)} aria-hidden="true" />
      ) : null}
      <div className={cx('ud-card__body', padded && 'ud-card__body--padded')}>{children}</div>
    </div>
  );
}
