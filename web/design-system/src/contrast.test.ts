// Contrasto del testo secondario sugli sfondi principali (decisione dell'utente, piano 064; rilavoro dopo QA M5).
// I colori si leggono solo da tokens.css: questo file non contiene colori letterali.
// Req: FE-01, PN-16
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

const tokens = readFileSync(fileURLToPath(new URL('./tokens.css', import.meta.url)), 'utf8');

const WCAG_AA = 4.5;

function tokenColor(name: string): [number, number, number] {
  const match = new RegExp(`${name}\\s*:\\s*#([0-9a-fA-F]{6})\\s*;`).exec(tokens);
  if (match?.[1] === undefined) {
    throw new Error(`Token ${name} non trovato o non in formato esadecimale a 6 cifre`);
  }
  const hex = match[1];
  return [0, 2, 4].map((i) => parseInt(hex.slice(i, i + 2), 16)) as [number, number, number];
}

/** Luminanza relativa WCAG 2.x. */
function relativeLuminance([r, g, b]: [number, number, number]): number {
  const [lr, lg, lb] = [r, g, b].map((channel) => {
    const c = channel / 255;
    return c <= 0.03928 ? c / 12.92 : ((c + 0.055) / 1.055) ** 2.4;
  }) as [number, number, number];
  return 0.2126 * lr + 0.7152 * lg + 0.0722 * lb;
}

function contrastRatio(foreground: string, background: string): number {
  const a = relativeLuminance(tokenColor(foreground));
  const b = relativeLuminance(tokenColor(background));
  return (Math.max(a, b) + 0.05) / (Math.min(a, b) + 0.05);
}

const backgrounds = [
  '--ud-green-military',
  '--ud-green-night',
  '--ud-black',
  '--ud-black-raised',
] as const;

describe('FE-01 / PN-16 contrasto di --ud-text-muted (WCAG AA)', () => {
  it('la formula riproduce i valori di riferimento WCAG (bianco su nero 21:1)', () => {
    expect(relativeLuminance([255, 255, 255])).toBeCloseTo(1, 10);
    expect(relativeLuminance([0, 0, 0])).toBe(0);
    expect((1 + 0.05) / (0 + 0.05)).toBeCloseTo(21, 10);
  });

  it.each(backgrounds)('--ud-text-muted su %s ha contrasto >= 4.5:1', (background) => {
    expect(contrastRatio('--ud-text-muted', background)).toBeGreaterThanOrEqual(WCAG_AA);
  });

  it.each(backgrounds)('--ud-text su %s ha contrasto >= 4.5:1', (background) => {
    expect(contrastRatio('--ud-text', background)).toBeGreaterThanOrEqual(WCAG_AA);
  });

  it('il nero su --ud-text-muted (badge muted) ha contrasto >= 4.5:1', () => {
    expect(contrastRatio('--ud-black', '--ud-text-muted')).toBeGreaterThanOrEqual(WCAG_AA);
  });

  it('--ud-text-muted resta più tenue di --ud-text (ruolo di testo secondario)', () => {
    expect(relativeLuminance(tokenColor('--ud-text-muted'))).toBeLessThan(
      relativeLuminance(tokenColor('--ud-text')),
    );
    for (const background of backgrounds) {
      expect(contrastRatio('--ud-text-muted', background)).toBeLessThan(
        contrastRatio('--ud-text', background),
      );
    }
  });
});
