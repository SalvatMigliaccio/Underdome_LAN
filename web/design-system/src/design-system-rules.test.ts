import { readdirSync, readFileSync } from 'node:fs';
import { extname, join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

const webRoot = fileURLToPath(new URL('../../', import.meta.url));
const scannedDirs = ['design-system/src', 'panel/src'];
const tsxExtensions = new Set(['.tsx']);
const sourceExtensions = new Set(['.ts', '.tsx', '.css']);

const inlineStylePattern = /\bstyle\s*=\s*\{/;
const emojiPattern = /\p{Extended_Pictographic}/u;

const listFiles = (dir: string, extensions: ReadonlySet<string>): string[] =>
  readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const fullPath = join(dir, entry.name);
    if (entry.isDirectory()) {
      return listFiles(fullPath, extensions);
    }
    return extensions.has(extname(entry.name)) ? [fullPath] : [];
  });

const toWebPath = (filePath: string): string => relative(webRoot, filePath).replaceAll(sep, '/');

const isTestFile = (filePath: string): boolean =>
  filePath.endsWith('.test.ts') || filePath.endsWith('.test.tsx');

describe('PN-16 / SC-13 regole CSP e design system', () => {
  it('nessun attributo style inline nei componenti TSX di design-system e panel', () => {
    const violations = scannedDirs
      .flatMap((dir) => listFiles(join(webRoot, dir), tsxExtensions))
      .filter((filePath) => !isTestFile(filePath))
      .flatMap((filePath) =>
        readFileSync(filePath, 'utf8')
          .split(/\r?\n/)
          .map((line, index) => ({ line, number: index + 1 }))
          .filter(({ line }) => inlineStylePattern.test(line))
          .map(({ line, number }) => `${toWebPath(filePath)}:${String(number)}: ${line.trim()}`),
      );

    expect(violations).toEqual([]);
  });

  it('nessuna emoji nei sorgenti di design-system e panel', () => {
    const violations = scannedDirs
      .flatMap((dir) => listFiles(join(webRoot, dir), sourceExtensions))
      .filter((filePath) => !isTestFile(filePath))
      .flatMap((filePath) =>
        readFileSync(filePath, 'utf8')
          .split(/\r?\n/)
          .map((line, index) => ({ line, number: index + 1 }))
          .filter(({ line }) => emojiPattern.test(line))
          .map(({ line, number }) => `${toWebPath(filePath)}:${String(number)}: ${line.trim()}`),
      );

    expect(violations).toEqual([]);
  });

  it('components.css impone target touch >= var(--ud-touch-min) e rispetta prefers-reduced-motion', () => {
    const css = readFileSync(fileURLToPath(new URL('./components.css', import.meta.url)), 'utf8');
    expect(css).toContain('min-height: var(--ud-touch-min)');
    expect(css).toContain('@media (prefers-reduced-motion: reduce)');
  });
});
