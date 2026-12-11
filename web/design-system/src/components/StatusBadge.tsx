import { cx } from './cx';

export type StatusTone = 'phosphor' | 'accent' | 'muted' | 'yellow' | 'hazard' | 'slate';

export interface StatusBadgeProps {
  tone: StatusTone;
  label: string;
  className?: string;
}

export function StatusBadge({ tone, label, className }: StatusBadgeProps) {
  return <span className={cx('ud-badge', `ud-badge--${tone}`, className)}>{label}</span>;
}
