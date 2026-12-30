// Barra indeterminata a strisce di pericolo per la manutenzione (piano 064, par. 5.3; Q98): nessuna percentuale,
// animata solo con `transform`.
// Req: MN-01, FE-01, FE-04
import './ui.css';

export interface HazardBarProps {
  className?: string;
}

export function HazardBar({ className }: HazardBarProps) {
  return (
    <div
      className={className === undefined ? 'ud-hazard-bar' : `ud-hazard-bar ${className}`}
      aria-hidden="true"
    >
      <div className="ud-hazard-bar__stripes" />
    </div>
  );
}
