import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

const readBinary = (relative: string): Buffer =>
  readFileSync(fileURLToPath(new URL(relative, import.meta.url)));

const packageLogo = readBinary('./assets/underdome-logo.png');
const sourceLogo = readBinary('../../../docs/design/assets/underdome-logo.png');

describe('FE-01 logo Underdome condiviso', () => {
  it('src/assets/underdome-logo.png coincide byte-per-byte con docs/design/assets/underdome-logo.png', () => {
    expect(packageLogo.byteLength).toBeGreaterThan(0);
    expect(packageLogo.equals(sourceLogo)).toBe(true);
  });

  it('ha firma PNG valida', () => {
    const pngMagic = Buffer.from([0x89, 0x50, 0x4e, 0x47, 0x0d, 0x0a, 0x1a, 0x0a]);
    expect(packageLogo.subarray(0, 8).equals(pngMagic)).toBe(true);
  });
});
