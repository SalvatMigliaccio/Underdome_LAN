import type { ReactNode } from 'react';
import { cx } from './cx';

export interface DataTableProps {
  caption?: string;
  captionHidden?: boolean;
  className?: string;
  children: ReactNode;
}

export function DataTable({ caption, captionHidden = false, className, children }: DataTableProps) {
  return (
    <div className={cx('ud-table-wrap', className)}>
      <table className="ud-table">
        {caption !== undefined ? (
          <caption className={captionHidden ? 'ud-sr-only' : 'ud-table__caption'}>
            {caption}
          </caption>
        ) : null}
        {children}
      </table>
    </div>
  );
}
