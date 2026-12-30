// Riga di avviso temporanea: hazard per gli errori, fosforo per le conferme (piano 060, par. 5.5).
// Req: FE-01, NF-10
import type { NoticeData } from './useNotice';
import './ui.css';

export interface NoticeProps {
  notice: NoticeData | null;
}

export function Notice({ notice }: NoticeProps) {
  if (notice === null) {
    return null;
  }
  return (
    <div
      key={notice.id}
      role={notice.tone === 'error' ? 'alert' : 'status'}
      className={`ud-notice ud-notice--${notice.tone}`}
    >
      {notice.text}
    </div>
  );
}
