// Palco 1920×1080 scalato nella finestra con `transform: scale` (piano 060, par. 5.2). A 2560×1440 il testo
// minimo di 18 px diventa 24 px; il resto della finestra ha lo sfondo verde militare con le scanlines.
// Req: FE-03, FE-01
import { useEffect, useState, type ReactNode } from 'react';
import { stageTransform, transformCss } from './stageScale';
import './Stage.css';

function currentTransform(): string {
  return transformCss(stageTransform(window.innerWidth, window.innerHeight));
}

export interface StageProps {
  children: ReactNode;
}

export function Stage({ children }: StageProps) {
  const [transform, setTransform] = useState(currentTransform);

  useEffect(() => {
    const onResize = () => {
      setTransform(currentTransform());
    };
    window.addEventListener('resize', onResize);
    onResize();
    return () => {
      window.removeEventListener('resize', onResize);
    };
  }, []);

  return (
    <div className="stage">
      <div className="stage__canvas" data-testid="stage-canvas" style={{ transform }}>
        {children}
      </div>
    </div>
  );
}
