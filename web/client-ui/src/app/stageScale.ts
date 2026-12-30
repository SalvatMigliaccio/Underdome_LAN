// Scala del palco 1920×1080 nella finestra (piano 060, par. 5.2): funzione pura.
// Req: FE-03

export const STAGE_WIDTH = 1920;
export const STAGE_HEIGHT = 1080;

export interface StageTransform {
  scale: number;
  /** Spostamento in px dell'angolo in alto a sinistra, per centrare il palco. */
  x: number;
  y: number;
}

const round = (value: number, digits: number): number => Number(value.toFixed(digits));

/** `s = min(w / 1920, h / 1080)`, palco centrato; scala arrotondata a 4 decimali. */
export function stageTransform(width: number, height: number): StageTransform {
  const scale = round(Math.min(width / STAGE_WIDTH, height / STAGE_HEIGHT), 4);
  return {
    scale,
    x: round((width - STAGE_WIDTH * scale) / 2, 2),
    y: round((height - STAGE_HEIGHT * scale) / 2, 2),
  };
}

export function transformCss({ scale, x, y }: StageTransform): string {
  return `translate(${String(x)}px, ${String(y)}px) scale(${String(scale)})`;
}
