import { describe, expect, it } from 'vitest';
import { isPaused } from './usePause';

const fg = (gameInForeground: boolean, shellInForeground: boolean) => ({
  type: 'foregroundChanged' as const,
  gameInForeground,
  shellInForeground,
  catalogItemId: null,
});

describe('FE-04 regola della pausa', () => {
  it('in pausa con gioco in primo piano, shell non in primo piano o documento nascosto', () => {
    expect(isPaused(null, false)).toBe(false);
    expect(isPaused(null, true)).toBe(true);
    expect(isPaused(fg(true, false), false)).toBe(true);
    expect(isPaused(fg(true, true), false)).toBe(true);
    expect(isPaused(fg(false, false), false)).toBe(true);
    expect(isPaused(fg(false, true), false)).toBe(false);
  });
});
