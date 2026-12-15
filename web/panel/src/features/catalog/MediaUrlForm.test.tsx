// Test MediaUrlForm: validazione senza chiamate, messaggi per codice d'errore, stato di scaricamento, Invio/Esc
// (piano 049, criteri 3, 4, 5; D-35, NF-10).

import { act, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { describe, expect, it as test, vi } from 'vitest';
import type { MediaUploadResponse } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
import { MediaUrlForm } from './MediaUrlForm';

const LABEL = it.catalog.modal.coverDropzoneLabel;
const m = it.catalog.media;

const MEDIA: MediaUploadResponse = {
  id: 'm1',
  sha256: 'ab'.repeat(32),
  contentType: 'image/png',
  width: 1280,
  height: 720,
  url: `/api/media/${'ab'.repeat(32)}`,
};

function renderForm(fetchFn: (url: string) => Promise<MediaUploadResponse>) {
  const onFetched = vi.fn();
  const onCancel = vi.fn();
  const onBusyChange = vi.fn();
  render(
    <MediaUrlForm
      label={LABEL}
      fetchFn={fetchFn}
      onFetched={onFetched}
      onCancel={onCancel}
      onBusyChange={onBusyChange}
    />,
  );
  return { onFetched, onCancel, onBusyChange, input: screen.getByLabelText(m.urlAria(LABEL)) };
}

describe('D-35 MediaUrlForm', () => {
  test('il campo riceve il focus ed e di tipo url', () => {
    const { input } = renderForm(vi.fn());
    expect(input).toHaveFocus();
    expect(input).toHaveAttribute('type', 'url');
    expect(input).toHaveAttribute('inputmode', 'url');
    expect(input).toHaveAttribute('placeholder', m.urlPlaceholder);
  });

  test.each([
    ['', m.urlEmpty],
    ['ciao', m.urlInvalid],
    ['http://a.com/x.png', m.urlHttpsRequired],
    ['https://u:p@a.com/x.png', m.urlCredentials],
  ])('indirizzo non valido %j: errore e nessuna chiamata', async (raw, expected) => {
    const user = userEvent.setup();
    const fetchFn = vi.fn<(url: string) => Promise<MediaUploadResponse>>();
    const { input } = renderForm(fetchFn);
    if (raw.length > 0) {
      await user.type(input, raw);
    }
    await user.click(screen.getByRole('button', { name: m.urlSubmit }));
    expect(screen.getByRole('alert')).toHaveTextContent(expected);
    expect(fetchFn).not.toHaveBeenCalled();
  });

  test('Invio scarica, successo chiama onFetched e svuota il campo', async () => {
    const user = userEvent.setup();
    const fetchFn = vi.fn().mockResolvedValue(MEDIA);
    const { input, onFetched, onBusyChange } = renderForm(fetchFn);
    await user.type(input, 'https://cdn.example.com/x.jpg{Enter}');
    await waitFor(() => {
      expect(onFetched).toHaveBeenCalledWith(MEDIA);
    });
    expect(fetchFn).toHaveBeenCalledWith('https://cdn.example.com/x.jpg');
    expect(onBusyChange).toHaveBeenNthCalledWith(1, true);
    expect(onBusyChange).toHaveBeenLastCalledWith(false);
    expect(input).toHaveValue('');
  });

  test('Esc annulla', async () => {
    const user = userEvent.setup();
    const { onCancel } = renderForm(vi.fn());
    await user.keyboard('{Escape}');
    expect(onCancel).toHaveBeenCalledTimes(1);
  });

  test('durante lo scaricamento campo e pulsanti disabilitati e testo di avanzamento', async () => {
    const user = userEvent.setup();
    let resolve: (value: MediaUploadResponse) => void = () => undefined;
    const fetchFn = vi.fn(
      () =>
        new Promise<MediaUploadResponse>((r) => {
          resolve = r;
        }),
    );
    const { input } = renderForm(fetchFn);
    await user.type(input, 'https://a.com/x.png');
    await user.click(screen.getByRole('button', { name: m.urlSubmit }));

    expect(screen.getByText(m.urlDownloading)).toBeInTheDocument();
    expect(input).toBeDisabled();
    expect(screen.getByRole('button', { name: m.urlSubmit })).toBeDisabled();
    expect(screen.getByRole('button', { name: m.urlCancel })).toBeDisabled();

    await act(async () => {
      resolve(MEDIA);
      await Promise.resolve();
    });
    expect(screen.queryByText(m.urlDownloading)).not.toBeInTheDocument();
    expect(input).toBeEnabled();
  });

  const failures: [string, unknown, string][] = [
    [
      'no-internet',
      new ApiError({ status: 503, message: 'srv', code: 'no-internet', detail: 'srv' }),
      m.remoteErrors['no-internet'] ?? '',
    ],
    [
      'address-not-allowed',
      new ApiError({ status: 400, message: 'srv', code: 'address-not-allowed', detail: 'srv' }),
      m.remoteErrors['address-not-allowed'] ?? '',
    ],
    [
      'not-an-image',
      new ApiError({ status: 422, message: 'srv', code: 'not-an-image', detail: 'srv' }),
      m.remoteErrors['not-an-image'] ?? '',
    ],
    [
      'unsupported-format',
      new ApiError({ status: 422, message: 'srv', code: 'unsupported-format', detail: 'srv' }),
      m.remoteErrors['unsupported-format'] ?? '',
    ],
    [
      'timeout',
      new ApiError({ status: 504, message: 'srv', code: 'timeout', detail: 'srv' }),
      m.remoteErrors.timeout ?? '',
    ],
    [
      'rate-limited',
      new ApiError({ status: 429, message: 'srv', code: 'rate-limited', detail: 'srv' }),
      m.remoteErrors['rate-limited'] ?? '',
    ],
    [
      'xyz',
      new ApiError({
        status: 400,
        message: 'Messaggio dal server',
        code: 'xyz',
        detail: 'Messaggio dal server',
      }),
      'Messaggio dal server',
    ],
    ['rete', new ApiError({ status: 0, message: 'Network error' }), m.urlFetchFailed],
  ];

  test.each(failures)(
    'errore %s: messaggio in role=alert e il campo conserva il testo',
    async (_name, err, expected) => {
      const user = userEvent.setup();
      const fetchFn = vi.fn().mockRejectedValue(err);
      const { input, onFetched } = renderForm(fetchFn);
      await user.type(input, 'https://a.com/x.png');
      await user.click(screen.getByRole('button', { name: m.urlSubmit }));

      expect(await screen.findByRole('alert')).toHaveTextContent(expected);
      expect(expected.length).toBeGreaterThan(0);
      expect(input).toHaveValue('https://a.com/x.png');
      expect(input).toBeEnabled();
      expect(onFetched).not.toHaveBeenCalled();
    },
  );
});
