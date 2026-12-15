import { describe, expect, it } from 'vitest';
import config, { buildCsp, validateMediaOrigin } from '../vite.config';

describe('D-03 build caricabile da disco locale', () => {
  it('usa percorsi relativi (base ./)', () => {
    expect(config.base).toBe('./');
  });

  it('usa la porta 5173 senza ripiegare su un’altra (Q20)', () => {
    expect(config.server?.port).toBe(5173);
    expect(config.server?.strictPort).toBe(true);
  });
});

describe('SC-11 / SC-12 Content-Security-Policy della postazione', () => {
  it('compone la CSP del piano 043 con l’origine delle immagini', () => {
    expect(buildCsp('https://media.underdome.example')).toBe(
      "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self' https://media.underdome.example; " +
        "font-src 'self'; connect-src 'none'; base-uri 'none'; form-action 'none'; object-src 'none'",
    );
  });

  it('accetta solo un’origine https:// senza percorso', () => {
    expect(validateMediaOrigin('https://media.underdome.example')).toBe(
      'https://media.underdome.example',
    );
    expect(validateMediaOrigin('https://media.underdome.example/')).toBe(
      'https://media.underdome.example',
    );
    expect(() => validateMediaOrigin(undefined)).toThrow(/VITE_MEDIA_ORIGIN mancante/);
    expect(() => validateMediaOrigin('')).toThrow(/VITE_MEDIA_ORIGIN mancante/);
    expect(() => validateMediaOrigin('http://media.underdome.example')).toThrow(/https/);
    expect(() => validateMediaOrigin('https://media.underdome.example/img')).toThrow(/https/);
    expect(() => validateMediaOrigin('non un url')).toThrow(/non valida/);
  });

  it('il plugin CSP è attivo solo nella build', () => {
    const plugins = (config.plugins ?? []).flat();
    const csp = plugins.find(
      (p) =>
        typeof p === 'object' && p !== null && 'name' in p && p.name === 'underdome-client-csp',
    );
    expect(csp).toMatchObject({ apply: 'build' });
  });
});
