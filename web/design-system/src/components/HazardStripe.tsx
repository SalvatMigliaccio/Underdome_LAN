import { cx } from './cx';

export type HazardStripeSize = 'sm' | 'lg';

export interface HazardStripeProps {
  size?: HazardStripeSize;
  className?: string;
}

export function HazardStripe({ size = 'sm', className }: HazardStripeProps) {
  return (
    <div
      className={cx('ud-hazard-stripe', `ud-hazard-stripe--${size}`, className)}
      aria-hidden="true"
    />
  );
}
