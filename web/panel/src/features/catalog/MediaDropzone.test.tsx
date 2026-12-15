// Test MediaDropzone: validazione client-side PNG/JPEG/WebP <= 5 MB, upload multipart POST /api/media, errori server (piano 026, criteri 2 e 3; PN-10, FE-11).

import { act, fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { useState } from 'react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient, CSRF_HEADER_NAME } from '../../api/client';
import type { MediaUploadResponse } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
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

// Piano 049: copertina e logo da indirizzo web (D-35, PN-10, FE-11, PN-14).
const REMOTE_SHA = 'ab'.repeat(32);
const REMOTE_MEDIA: MediaUploadResponse = {
  id: 'm1',
  sha256: REMOTE_SHA,
  contentType: 'image/jpeg',
  width: 1280,
  height: 720,
  url: `/api/media/${REMOTE_SHA}`,
};
const m = it.catalog.media;
const LABEL = it.catalog.modal.coverDropzoneLabel;

type FetchFn = (url: string) => Promise<MediaUploadResponse>;

/** Wrapper con stato: come CatalogItemModal, aggiorna l'anteprima con lo sha ricevuto. */
function StatefulDropzone(props: {
  fetchFn: FetchFn;
  uploadFn?: (file: File) => Promise<MediaUploadResponse>;
  onUploaded?: (media: MediaUploadResponse) => void;
  onUploadingChange?: (uploading: boolean) => void;
  disabled?: boolean;
}) {
  const [sha, setSha] = useState<string | null>(null);
  return (
    <MediaDropzone
      label={LABEL}
      mediaSha256={sha}
      previewAlt={it.catalog.modal.coverPreviewAlt}
      disabled={props.disabled}
      fetchFn={props.fetchFn}
      uploadFn={props.uploadFn}
      onUploadingChange={props.onUploadingChange}
      onUploaded={(media) => {
        setSha(media.sha256);
        props.onUploaded?.(media);
      }}
      onRemove={() => {
        setSha(null);
      }}
    />
  );
}

function expectNoExternalImages() {
  for (const img of Array.from(document.querySelectorAll('img'))) {
    expect(img.getAttribute('src') ?? '').toMatch(/^\/api\/media\//);
  }
  expect(document.querySelector('img[src^="https://"]')).toBeNull();
  expect(document.querySelector('img[src^="http://"]')).toBeNull();
}

function dropData(map: Record<string, string>, files: File[] = []) {
  return {
    dataTransfer: {
      files,
      types: Object.keys(map),
      getData: (type: string) => map[type] ?? '',
    },
  };
}

function getDropTarget(): HTMLElement {
  const target = document.querySelector('.catalog-dropzone');
  if (!(target instanceof HTMLElement)) {
    throw new Error('Riquadro non trovato');
  }
  return target;
}

describe('D-35 PN-10 MediaDropzone da indirizzo web', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('"Da indirizzo web" apre il campo, "Scarica" chiama fetchFn e l\'anteprima arriva da /api/media/{sha}', async () => {
    const user = userEvent.setup();
    const fetchFn = vi.fn<FetchFn>().mockResolvedValue(REMOTE_MEDIA);
    const onUploaded = vi.fn();
    render(<StatefulDropzone fetchFn={fetchFn} onUploaded={onUploaded} />);

    expect(screen.getByText(m.dropHint)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: m.fromUrl }));
    const input = screen.getByLabelText(m.urlAria(LABEL));
    expect(input).toHaveFocus();
    await user.type(input, 'https://cdn.example.com/x.jpg');
    await user.click(screen.getByRole('button', { name: m.urlSubmit }));

    await waitFor(() => {
      expect(onUploaded).toHaveBeenCalledWith(REMOTE_MEDIA);
    });
    expect(fetchFn).toHaveBeenCalledWith('https://cdn.example.com/x.jpg');
    const img = screen.getByRole('img', { name: it.catalog.modal.coverPreviewAlt });
    expect(img).toHaveAttribute('src', `/api/media/${REMOTE_SHA}`);
    expect(screen.queryByLabelText(m.urlAria(LABEL))).not.toBeInTheDocument();
    // Il pulsante resta disponibile tra le azioni dell'anteprima e riceve il focus.
    await waitFor(() => {
      expect(screen.getByRole('button', { name: m.fromUrl })).toHaveFocus();
    });
    expectNoExternalImages();
  });

  test('dopo uno scaricamento fallito nessuna immagine esterna nel DOM e il campo resta aperto', async () => {
    const user = userEvent.setup();
    const fetchFn = vi
      .fn<FetchFn>()
      .mockRejectedValue(
        new ApiError({ status: 422, message: 'srv', code: 'not-an-image', detail: 'srv' }),
      );
    render(<StatefulDropzone fetchFn={fetchFn} />);

    await user.click(screen.getByRole('button', { name: m.fromUrl }));
    await user.type(screen.getByLabelText(m.urlAria(LABEL)), 'https://evil.example.com/x.jpg');
    await user.click(screen.getByRole('button', { name: m.urlSubmit }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      m.remoteErrors['not-an-image'] ?? '',
    );
    expect(screen.getByLabelText(m.urlAria(LABEL))).toHaveValue('https://evil.example.com/x.jpg');
    expect(screen.queryByRole('img')).not.toBeInTheDocument();
    expectNoExternalImages();
  });

  test('"Annulla" chiude il campo e riporta il focus su "Da indirizzo web"', async () => {
    const user = userEvent.setup();
    const fetchFn = vi.fn<FetchFn>();
    render(<StatefulDropzone fetchFn={fetchFn} />);

    await user.click(screen.getByRole('button', { name: m.fromUrl }));
    await user.click(screen.getByRole('button', { name: m.urlCancel }));

    expect(screen.queryByLabelText(m.urlAria(LABEL))).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: m.fromUrl })).toHaveFocus();
    expect(fetchFn).not.toHaveBeenCalled();
  });

  test.each(['resolve', 'reject'] as const)(
    'durante lo scaricamento controlli disabilitati e stato visibile, poi riattivati (%s)',
    async (outcome) => {
      const user = userEvent.setup();
      let settle: (ok: boolean) => void = () => undefined;
      const fetchFn = vi.fn<FetchFn>(
        () =>
          new Promise<MediaUploadResponse>((resolve, reject) => {
            settle = (ok) => {
              if (ok) {
                resolve(REMOTE_MEDIA);
              } else {
                reject(
                  new ApiError({ status: 504, message: 'srv', code: 'timeout', detail: 'srv' }),
                );
              }
            };
          }),
      );
      const onUploadingChange = vi.fn();
      render(<StatefulDropzone fetchFn={fetchFn} onUploadingChange={onUploadingChange} />);

      await user.click(screen.getByRole('button', { name: m.fromUrl }));
      await user.type(screen.getByLabelText(m.urlAria(LABEL)), 'https://a.com/x.png');
      await user.click(screen.getByRole('button', { name: m.urlSubmit }));

      expect(onUploadingChange).toHaveBeenLastCalledWith(true);
      expect(screen.getByText(m.urlDownloading)).toBeInTheDocument();
      expect(screen.getByLabelText(m.chooseFileAria(LABEL))).toBeDisabled();
      expect(screen.getByRole('button', { name: LABEL })).toBeDisabled();
      expect(screen.getByRole('button', { name: m.urlSubmit })).toBeDisabled();

      await act(async () => {
        settle(outcome === 'resolve');
        await Promise.resolve();
      });

      await waitFor(() => {
        expect(onUploadingChange).toHaveBeenLastCalledWith(false);
      });
      expect(screen.queryByText(m.urlDownloading)).not.toBeInTheDocument();
      expect(screen.getByLabelText(m.chooseFileAria(LABEL))).toBeEnabled();
      if (outcome === 'resolve') {
        expect(screen.getByRole('button', { name: m.replace })).toBeEnabled();
      } else {
        expect(screen.getByRole('button', { name: LABEL })).toBeEnabled();
        expect(screen.getByRole('button', { name: m.urlSubmit })).toBeEnabled();
      }
    },
  );

  test('trascinamento di un link https (text/uri-list con commento) avvia lo scaricamento dal server', async () => {
    const fetchFn = vi.fn<FetchFn>().mockResolvedValue(REMOTE_MEDIA);
    const uploadFn = vi.fn();
    render(<StatefulDropzone fetchFn={fetchFn} uploadFn={uploadFn} />);

    fireEvent.drop(
      getDropTarget(),
      dropData({ 'text/uri-list': '# commento\nhttps://a.com/x.png' }),
    );

    expect(screen.getByText(m.urlDownloading)).toBeInTheDocument();
    await screen.findByRole('img', { name: it.catalog.modal.coverPreviewAlt });
    expect(fetchFn).toHaveBeenCalledWith('https://a.com/x.png');
    expect(uploadFn).not.toHaveBeenCalled();
    expectNoExternalImages();
  });

  test('trascinamento di text/plain "javascript:alert(1)" mostra l\'errore senza chiamate', () => {
    const fetchFn = vi.fn<FetchFn>();
    render(<StatefulDropzone fetchFn={fetchFn} />);

    fireEvent.drop(getDropTarget(), dropData({ 'text/plain': 'javascript:alert(1)' }));

    expect(screen.getByRole('alert')).toHaveTextContent(m.urlHttpsRequired);
    expect(fetchFn).not.toHaveBeenCalled();
  });

  test('il link in text/html viene ignorato', () => {
    const fetchFn = vi.fn<FetchFn>();
    render(<StatefulDropzone fetchFn={fetchFn} />);

    fireEvent.drop(getDropTarget(), dropData({ 'text/html': '<img src="https://a.com/x.png">' }));

    expect(fetchFn).not.toHaveBeenCalled();
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  test('un file PNG trascinato continua a usare uploadFn', async () => {
    const fetchFn = vi.fn<FetchFn>();
    const uploadFn = vi.fn().mockResolvedValue(REMOTE_MEDIA);
    render(<StatefulDropzone fetchFn={fetchFn} uploadFn={uploadFn} />);

    const png = new File([new Uint8Array([137, 80, 78, 71])], 'cover.png', { type: 'image/png' });
    fireEvent.drop(getDropTarget(), dropData({ 'text/uri-list': 'https://a.com/x.png' }, [png]));

    await waitFor(() => {
      expect(uploadFn).toHaveBeenCalledWith(png);
    });
    expect(fetchFn).not.toHaveBeenCalled();
  });

  test('PN-14 con disabled il pulsante "Da indirizzo web" non e utilizzabile e il trascinamento e ignorato', () => {
    const fetchFn = vi.fn<FetchFn>();
    render(<StatefulDropzone fetchFn={fetchFn} disabled />);

    expect(screen.queryByRole('button', { name: m.fromUrl })).not.toBeInTheDocument();
    expect(screen.queryByLabelText(m.urlAria(LABEL))).not.toBeInTheDocument();
    fireEvent.drop(getDropTarget(), dropData({ 'text/uri-list': 'https://a.com/x.png' }));
    expect(fetchFn).not.toHaveBeenCalled();
  });
});
