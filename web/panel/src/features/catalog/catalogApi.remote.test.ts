// Test API media da indirizzo web: chiamata, validazione client, messaggi per codice, lettura del trascinamento
// (piano 049, criteri 1, 3, 4, 6; D-35, FE-11, NF-10).

import { describe, expect, it as test, vi } from 'vitest';
import type { ApiClient } from '../../api/client';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import {
  fetchMediaFromUrl,
  MAX_REMOTE_URL_LENGTH,
  readDroppedUrl,
  remoteFetchErrorMessage,
  validateRemoteUrl,
} from './catalogApi';

const m = it.catalog.media;

describe('D-35 fetchMediaFromUrl', () => {
  test('chiama POST /api/media/from-url con { url }', async () => {
    const response = { id: 'm1', sha256: 'ab', contentType: 'image/png', width: 1, height: 1 };
    const post = vi.fn().mockResolvedValue(response);
    const client = { post } as unknown as ApiClient;

    await expect(fetchMediaFromUrl('https://a.com/x.png', client)).resolves.toEqual(response);
    expect(post).toHaveBeenCalledWith('/api/media/from-url', { url: 'https://a.com/x.png' });
  });
});

describe('D-35 validateRemoteUrl', () => {
  const longUrl = `https://a.com/${'x'.repeat(MAX_REMOTE_URL_LENGTH + 1 - 'https://a.com/'.length)}`;

  test.each([
    ['', m.urlEmpty],
    ['   ', m.urlEmpty],
    ['ciao', m.urlInvalid],
    ['http://a.com/x.png', m.urlHttpsRequired],
    ['https://u:p@a.com/x.png', m.urlCredentials],
    [longUrl, m.urlTooLong],
    ['javascript:alert(1)', m.urlHttpsRequired],
  ])('%j -> messaggio atteso', (raw, expected) => {
    expect(validateRemoteUrl(raw, m)).toBe(expected);
  });

  test('indirizzo di 2049 caratteri', () => {
    expect(longUrl).toHaveLength(MAX_REMOTE_URL_LENGTH + 1);
  });

  test('https valido (anche con spazi attorno) -> null', () => {
    expect(validateRemoteUrl('https://a.com/x.png', m)).toBeNull();
    expect(validateRemoteUrl('  https://a.com/x.png  ', m)).toBeNull();
  });
});

describe('D-35 NF-10 remoteFetchErrorMessage', () => {
  const codes = [
    'invalid-url',
    'https-required',
    'credentials-in-url',
    'port-not-allowed',
    'host-not-allowed',
    'address-not-allowed',
    'remote-fetch-disabled',
    'not-an-image',
    'unsupported-format',
    'rate-limited',
    'busy',
    'too-many-redirects',
    'dns-failed',
    'tls-failed',
    'connection-failed',
    'no-internet',
    'timeout',
  ];

  test.each(codes)('codice %s -> testo locale di it.ts', (code) => {
    const err = new ApiError({ status: 400, message: 'server', code, detail: 'server' });
    const text = remoteFetchErrorMessage(err);
    expect(text).toBe(m.remoteErrors[code]);
    expect(text.length).toBeGreaterThan(0);
  });

  test('no-internet e dns-failed invitano a caricare da file', () => {
    for (const code of ['no-internet', 'dns-failed']) {
      expect(m.remoteErrors[code]).toMatch(/carica l’immagine da file/);
    }
  });

  test.each([
    ['http-error', 'Il sito ha risposto con un errore (404). Controlla l’indirizzo.'],
    ['too-large', 'L’immagine supera la dimensione massima consentita di 5 MB.'],
  ])('codice %s -> messaggio del server', (code, detail) => {
    const err = new ApiError({ status: 502, message: detail, code, detail });
    expect(remoteFetchErrorMessage(err)).toBe(detail);
  });

  test('codice sconosciuto -> messaggio del server, poi testo generico', () => {
    expect(
      remoteFetchErrorMessage(
        new ApiError({
          status: 400,
          message: 'Messaggio server',
          code: 'xyz',
          detail: 'Messaggio server',
        }),
      ),
    ).toBe('Messaggio server');
    expect(
      remoteFetchErrorMessage(new ApiError({ status: 400, message: 'HTTP 400', code: 'xyz' })),
    ).toBe(m.urlFetchFailed);
  });

  test('errore di rete o non ApiError -> testo generico', () => {
    expect(remoteFetchErrorMessage(new ApiError({ status: 0, message: 'Network error' }))).toBe(
      m.urlFetchFailed,
    );
    expect(remoteFetchErrorMessage(new Error('boom'))).toBe(m.urlFetchFailed);
  });
});

describe('D-35 readDroppedUrl', () => {
  function data(map: Record<string, string>) {
    return { getData: (type: string) => map[type] ?? '' };
  }

  test('prima riga di text/uri-list che non e un commento', () => {
    expect(
      readDroppedUrl(data({ 'text/uri-list': '# commento\r\nhttps://a.com/x.png\nhttps://b.com' })),
    ).toBe('https://a.com/x.png');
  });

  test('ripiego su text/plain, mai text/html', () => {
    expect(readDroppedUrl(data({ 'text/plain': ' https://a.com/y.png ' }))).toBe(
      'https://a.com/y.png',
    );
    expect(readDroppedUrl(data({ 'text/html': '<img src="https://a.com/z.png">' }))).toBe('');
  });
});
