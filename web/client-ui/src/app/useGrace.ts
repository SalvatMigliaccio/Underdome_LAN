// Vero quando `active` resta vero da almeno `ms` millisecondi (piano 067: ritardo prima di "Collegamento in corso").
import { useEffect, useState } from 'react';

export function useGrace(active: boolean, ms: number): boolean {
  const [elapsed, setElapsed] = useState(false);
  const [wasActive, setWasActive] = useState(active);
  // Fine dell'episodio: si azzera subito (aggiustamento durante il rendering, senza effetti).
  if (wasActive !== active) {
    setWasActive(active);
    if (!active) {
      setElapsed(false);
    }
  }
  useEffect(() => {
    if (!active) {
      return;
    }
    const timer = setTimeout(() => {
      setElapsed(true);
    }, ms);
    return () => {
      clearTimeout(timer);
    };
  }, [active, ms]);
  return active && elapsed;
}
