// Avviso temporaneo: scompare dopo NOTICE_VISIBLE_MS; un avviso nuovo sostituisce il precedente (piano 060, par. 5.5).
import { useCallback, useEffect, useRef, useState } from 'react';
import { NOTICE_VISIBLE_MS } from '../config';

export type NoticeTone = 'error' | 'ok';

export interface NoticeData {
  id: number;
  tone: NoticeTone;
  text: string;
}

export function useNotice(): {
  notice: NoticeData | null;
  showNotice: (tone: NoticeTone, text: string) => void;
} {
  const [notice, setNotice] = useState<NoticeData | null>(null);
  const counter = useRef(0);

  const showNotice = useCallback((tone: NoticeTone, text: string) => {
    counter.current += 1;
    setNotice({ id: counter.current, tone, text });
  }, []);

  useEffect(() => {
    if (notice === null) {
      return;
    }
    const timer = setTimeout(() => {
      setNotice((current) => (current?.id === notice.id ? null : current));
    }, NOTICE_VISIBLE_MS);
    return () => {
      clearTimeout(timer);
    };
  }, [notice]);

  return { notice, showNotice };
}
