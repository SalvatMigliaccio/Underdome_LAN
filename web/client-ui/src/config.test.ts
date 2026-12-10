import { describe, expect, it } from 'vitest';
import config from '../vite.config';

describe('D-03 build caricabile da disco locale', () => {
  it('usa percorsi relativi (base ./)', () => {
    expect(config.base).toBe('./');
  });

  it('usa la porta 5173 senza ripiegare su un’altra (Q20)', () => {
    expect(config.server?.port).toBe(5173);
    expect(config.server?.strictPort).toBe(true);
  });
});
