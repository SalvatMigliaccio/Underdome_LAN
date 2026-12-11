import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

const read = (relative: string): string =>
  readFileSync(fileURLToPath(new URL(relative, import.meta.url)), 'utf8').replace(/\r\n/g, '\n');

const packageTokens = read('./tokens.css');
const sourceTokens = read('../../../docs/design/tokens.css');

const requiredVariables = [
  '--ud-green-phosphor',
  '--ud-green-accent',
  '--ud-green-military',
  '--ud-green-night',
  '--ud-black',
  '--ud-yellow',
  '--ud-hazard',
  '--ud-text',
  '--ud-font-mono',
  '--ud-font-sans',
  '--ud-dur',
  '--ud-touch-min',
  '--ud-backdrop',
  '--ud-ring-yellow',
  '--ud-ring-yellow-fade',
] as const;

describe('FE-01 / PN-16 token condivisi', () => {
  it('src/tokens.css coincide con docs/design/tokens.css', () => {
    expect(packageTokens).toBe(sourceTokens);
  });

  it.each(requiredVariables)('definisce la variabile %s', (name) => {
    expect(packageTokens).toMatch(new RegExp(`${name}\\s*:`));
  });
});
