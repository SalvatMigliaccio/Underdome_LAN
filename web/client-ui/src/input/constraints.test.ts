// Piano 059, criterio 8: solo API del browser e nessun testo visibile fuori da i18n nei moduli di input.
import { readdirSync, readFileSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { describe, expect, it } from 'vitest';

// I test girano dalla cartella del workspace (web/client-ui): in jsdom import.meta.url non è un file://.
const srcDir = resolve(process.cwd(), 'src');
const dirs = ['input', 'navigation', 'audio'];

function sources(): { file: string; text: string }[] {
  return dirs.flatMap((dir) =>
    readdirSync(join(srcDir, dir))
      .filter((f) => /\.(ts|tsx)$/.test(f) && !/\.test\.(ts|tsx)$/.test(f))
      .map((f) => ({ file: `${dir}/${f}`, text: readFileSync(join(srcDir, dir, f), 'utf8') })),
  );
}

describe('AG-11 / NF-10 vincoli dei moduli di input, navigazione e audio', () => {
  it('ci sono sorgenti da controllare', () => {
    expect(sources().length).toBeGreaterThanOrEqual(8);
  });

  it('nessun accesso al ponte della shell, alla rete o a API fuori dal browser', () => {
    const forbidden = [
      /chrome\.webview/,
      /\bfetch\s*\(/,
      /XMLHttpRequest/,
      /WebSocket/,
      /\brequire\s*\(/,
      /from 'node:/,
    ];
    for (const { file, text } of sources()) {
      for (const pattern of forbidden) {
        expect(pattern.test(text), `${file} usa ${String(pattern)}`).toBe(false);
      }
    }
  });

  it('nessun testo visibile nel JSX (i testi stanno in i18n)', () => {
    for (const { file, text } of sources().filter((s) => s.file.endsWith('.tsx'))) {
      const code = text.replace(/\/\/.*$/gm, '').replace(/\/\*[\s\S]*?\*\//g, '');
      expect(/>\s*[A-Za-zÀ-ÿ][^<>{}]*</.test(code), `${file} contiene testo nel JSX`).toBe(false);
    }
  });
});
