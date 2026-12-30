// Barra indeterminata con il "runner" del mockup Avvio: animata solo con `transform` (piano 060, par. 5.4; Q106).
// Req: FE-01, FE-12
import './ui.css';

export interface IndeterminateBarProps {
  className?: string;
}

export function IndeterminateBar({ className }: IndeterminateBarProps) {
  return (
    <div
      className={className === undefined ? 'ud-runbar' : `ud-runbar ${className}`}
      aria-hidden="true"
    >
      <div className="ud-runbar__runner" />
    </div>
  );
}
