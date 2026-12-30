import { readdirSync, readFileSync, statSync } from 'node:fs';
import { join, resolve } from 'node:path';
import { describe, expect, it as test } from 'vitest';
import { ERROR_CODES } from '../bridge/protocol';
import { errorText, it } from './it';

describe('NF-10 testi degli errori', () => {
  test.each(Object.values(ERROR_CODES))(
    '"%s" ha un testo italiano senza il codice tecnico',
    (code) => {
      const text = errorText(code);
      expect(text.length).toBeGreaterThan(5);
      expect(text).not.toContain(code);
      expect(text).not.toBe(errorText('boh'));
    },
  );

  test('codici sconosciuti o assenti hanno il testo generico', () => {
    expect(errorText('boh')).toBe(errorText(null));
    expect(errorText(undefined)).toBe(errorText(null));
    expect(errorText('toString')).toBe(errorText(null));
  });

  test('testi richiesti dal piano 060', () => {
    expect(errorText('not-allowed-in-state')).toBe('Operazione non disponibile in questo momento');
    expect(errorText('server-offline')).toBe('Server non raggiungibile: riprova tra poco');
    expect(errorText('rate-limited')).toBe('Troppe richieste: attendi qualche secondo');
    expect(errorText('agent-unavailable')).toBe(
      'Postazione non collegata al servizio: rivolgiti al banco',
    );
    expect(errorText('timeout')).toBe('Nessuna risposta: riprova');
    expect(it.stationLabel(4)).toBe('POSTAZIONE 04');
    expect(it.stationLabel(11)).toBe('POSTAZIONE 11');
  });
});

// I test girano dalla cartella del workspace (web/client-ui).
const srcDir = resolve(process.cwd(), 'src');

function sources(dir: string): string[] {
  return readdirSync(dir).flatMap((name) => {
    const path = join(dir, name);
    if (statSync(path).isDirectory()) {
      return sources(path);
    }
    return /\.(ts|tsx)$/.test(name) && !/\.test\.(ts|tsx)$/.test(name) ? [path] : [];
  });
}

describe('TR-02 nessun calcolo d’importo nel frontend (piano 060, criterio 7)', () => {
  test('nessuna moltiplicazione per la tariffa, divisione per 60 o arrotondamento', () => {
    const offending = sources(srcDir).filter((path) =>
      /\* *rate|\/ *60|Math\.round/.test(readFileSync(path, 'utf8')),
    );
    expect(offending).toEqual([]);
  });
});
