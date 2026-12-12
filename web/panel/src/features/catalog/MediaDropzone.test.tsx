// Test MediaDropzone: validazione client-side PNG/JPEG/WebP <= 5 MB, upload multipart POST /api/media, errori server (piano 026, criteri 2 e 3; PN-10, FE-11).

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient, CSRF_HEADER_NAME } from '../../api/client';
import { it } from '../../i18n/it';
import { MAX_MEDIA_BYTES } from './catalogApi';
import { MediaDropzone } from './MediaDropzone';

const VALID_SHA = 'a'.repeat(64);

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

describe('MediaDropzone (PN-10, FE-11)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('rifiuta file .svg e file > 5 MB lato client senza inviare richieste HTTP', () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
    const onUploaded = vi.fn();

    render(
      <MediaDropzone
        label={it.catalog.modal.coverDropzoneLabel}
        mediaSha256={null}
        previewAlt={it.catalog.modal.coverPreviewAlt}
        onUploaded={onUploaded}
        onRemove={vi.fn()}
      />,
    );

    const input = screen.getByLabelText(
      it.catalog.media.chooseFileAria(it.catalog.modal.coverDropzoneLabel),
    );

    const svgFile = new File(['<svg></svg>'], 'logo.svg', { type: 'image/svg+xml' });
    fireEvent.change(input, { target: { files: [svgFile] } });
    expect(screen.getByRole('alert')).toHaveTextContent(it.catalog.media.invalidFormat);

    const bigFile = new File([new Uint8Array(MAX_MEDIA_BYTES + 1)], 'huge.png', {
      type: 'image/png',
    });
    fireEvent.change(input, { target: { files: [bigFile] } });
    expect(screen.getByRole('alert')).toHaveTextContent(it.catalog.media.tooLarge);

    expect(fetchSpy).not.toHaveBeenCalled();
    expect(onUploaded).not.toHaveBeenCalled();
  });

  test('carica PNG valido via POST /api/media con FormData e X-CSRF-TOKEN senza Content-Type manuale', async () => {
    apiClient.setCsrfToken('csrf-media-123');
    const captured: { headers: Headers | null; body: BodyInit | null | undefined } = {
      headers: null,
      body: null,
    };

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/media' && init?.method === 'POST') {
        captured.headers = new Headers(init.headers);
        captured.body = init.body;
        return Promise.resolve(
          jsonResponse(
            {
              id: 'media-1',
              sha256: VALID_SHA,
              contentType: 'image/png',
              width: 1280,
              height: 720,
              url: `/api/media/${VALID_SHA}`,
            },
            201,
          ),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    const onUploaded = vi.fn();
    render(
      <MediaDropzone
        label={it.catalog.modal.coverDropzoneLabel}
        mediaSha256={null}
        previewAlt={it.catalog.modal.coverPreviewAlt}
        onUploaded={onUploaded}
        onRemove={vi.fn()}
      />,
    );

    const input = screen.getByLabelText(
      it.catalog.media.chooseFileAria(it.catalog.modal.coverDropzoneLabel),
    );
    const pngFile = new File([new Uint8Array([137, 80, 78, 71])], 'cover.png', {
      type: 'image/png',
    });
    fireEvent.change(input, { target: { files: [pngFile] } });

    await waitFor(() => {
      expect(onUploaded).toHaveBeenCalledWith(
        expect.objectContaining({ id: 'media-1', sha256: VALID_SHA }),
      );
    });

    expect(captured.body).toBeInstanceOf(FormData);
    expect((captured.body as FormData).get('file')).toBe(pngFile);
    expect(captured.headers).not.toBeNull();
    if (captured.headers === null) {
      throw new Error('Header richiesta non catturati');
    }
    expect(captured.headers.get(CSRF_HEADER_NAME)).toBe('csrf-media-123');
    expect(captured.headers.has('Content-Type')).toBe(false);
  });

  test('mostra anteprima da /api/media/{sha256} e consente rimozione', async () => {
    const user = userEvent.setup();
    const onRemove = vi.fn();

    render(
      <MediaDropzone
        label={it.catalog.modal.coverDropzoneLabel}
        mediaSha256={VALID_SHA}
        previewAlt={it.catalog.modal.coverPreviewAlt}
        onUploaded={vi.fn()}
        onRemove={onRemove}
      />,
    );

    const img = screen.getByRole('img', { name: it.catalog.modal.coverPreviewAlt });
    expect(img).toHaveAttribute('src', `/api/media/${VALID_SHA}`);

    await user.click(screen.getByRole('button', { name: it.catalog.media.remove }));
    expect(onRemove).toHaveBeenCalledTimes(1);
  });

  test('mostra errore server 413 durante upload', async () => {
    apiClient.setCsrfToken('csrf-413');
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      jsonResponse({ error: 'Il file supera la dimensione massima consentita.' }, 413),
    );

    render(
      <MediaDropzone
        label={it.catalog.modal.coverDropzoneLabel}
        mediaSha256={null}
        previewAlt={it.catalog.modal.coverPreviewAlt}
        onUploaded={vi.fn()}
        onRemove={vi.fn()}
      />,
    );

    const input = screen.getByLabelText(
      it.catalog.media.chooseFileAria(it.catalog.modal.coverDropzoneLabel),
    );
    const pngFile = new File([new Uint8Array([137, 80, 78, 71])], 'cover.png', {
      type: 'image/png',
    });
    fireEvent.change(input, { target: { files: [pngFile] } });

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Il file supera la dimensione massima consentita.',
    );
  });
});
