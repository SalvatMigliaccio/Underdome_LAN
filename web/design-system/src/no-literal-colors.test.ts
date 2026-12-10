import { readdirSync, readFileSync } from 'node:fs';
import { extname, join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import { describe, expect, it } from 'vitest';

// Q16: al posto di Stylelint, scansione dei sorgenti (vede anche gli stili inline nel TSX).
const webRoot = fileURLToPath(new URL('../../', import.meta.url));
const scannedDirs = ['client-ui/src', 'panel/src', 'design-system/src'];
const scannedExtensions = new Set(['.ts', '.tsx', '.css']);
const excludedFiles = new Set(['design-system/src/tokens.css']);

const hexColor = /#(?:[0-9a-fA-F]{8}|[0-9a-fA-F]{6}|[0-9a-fA-F]{3,4})\b/;
const colorFunction = /\b(?:rgba?|hsla?)\(/;

const listFiles = (dir: string): string[] =>
  readdirSync(dir, { withFileTypes: true }).flatMap((entry) => {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      return listFiles(path);
    }
    return scannedExtensions.has(extname(entry.name)) ? [path] : [];
  });

const toWebPath = (path: string): string => relative(webRoot, path).replaceAll(sep, '/');

const findViolations = (): string[] =>
  scannedDirs
    .flatMap((dir) => listFiles(join(webRoot, dir)))
    .filter((path) => !excludedFiles.has(toWebPath(path)))
    .flatMap((path) =>
      readFileSync(path, 'utf8')
        .split(/\r?\n/)
        .map((line, index) => ({ line, number: index + 1 }))
        .filter(({ line }) => hexColor.test(line) || colorFunction.test(line))
        .map(({ line, number }) => `${toWebPath(path)}:${String(number)}: ${line.trim()}`),
    );

describe('FE-01 / PN-16 nessun colore fuori dai token', () => {
  it('i sorgenti di client-ui, panel e design-system usano solo var(--ud-…)', () => {
    expect(findViolations()).toEqual([]);
  });
});
