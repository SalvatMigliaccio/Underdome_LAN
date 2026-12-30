// Icone a tratto della postazione (piano 062, par. 5.4): colore dal testo (currentColor), nessun colore letterale.
export interface IconProps {
  size?: number;
  className?: string;
}

/** Monitor, come nel mockup Main per i riquadri di launcher e app. */
export function IconMonitor({ size = 32, className }: IconProps) {
  return (
    <svg
      width={size}
      height={size}
      viewBox="0 0 24 24"
      fill="none"
      stroke="currentColor"
      strokeWidth={1.8}
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      focusable="false"
      className={className}
    >
      <rect x="3" y="4" width="18" height="14" rx="2" />
      <path d="M8 21h8M12 18v3" />
    </svg>
  );
}
