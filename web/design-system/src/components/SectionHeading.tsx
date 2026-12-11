import type { ReactNode } from 'react';
import { cx } from './cx';

export type HeadingLevel = 'h1' | 'h2' | 'h3';

export interface SectionHeadingProps {
  level?: HeadingLevel;
  glow?: boolean;
  id?: string;
  className?: string;
  children: ReactNode;
}

export function SectionHeading({
  level = 'h2',
  glow = false,
  id,
  className,
  children,
}: SectionHeadingProps) {
  const Tag = level;
  return (
    <Tag
      id={id}
      className={cx(
        'ud-section-heading',
        `ud-section-heading--${level}`,
        glow && 'ud-section-heading--glow',
        className,
      )}
    >
      <span aria-hidden="true">{'❯ ❯ '}</span>
      {children}
    </Tag>
  );
}
