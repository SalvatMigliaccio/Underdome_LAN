// Test CatalogItemModal: creazione Fortnite + upload PNG + selezione chip dinamici + validazione Game senza matcher + errori server (piano 026, criteri 2, 3 e 6; PN-10, FE-11, TR-03, NF-09).

import { fireEvent, render, screen, waitFor } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import type { CatalogItemMutationRequest, PanelCatalogItemView } from '../../api/types';
import { it } from '../../i18n/it';
import { makeStation } from '../stations/testFixtures';
import { CatalogItemModal } from './CatalogItemModal';

const COVER_SHA = 'b'.repeat(64);

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function makeStationsList(count: number) {
  return Array.from({ length: count }, (_, idx) =>
    makeStation(idx + 1, {
      displayName: `PC ${String(idx + 1).padStart(2, '0')}`,
    }),
  );
}

describe('CatalogItemModal (PN-10, FE-11, TR-03, NF-09)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('compila Fortnite, carica copertina PNG via POST /api/media, deseleziona chip 11 e invia POST /api/catalog con 10 postazioni', async () => {
    const user = userEvent.setup({ delay: null });
    apiClient.setCsrfToken('csrf-create');
    const stations = makeStationsList(11);
    const captured: { mediaFormData: boolean; postedBody: CatalogItemMutationRequest | null } = {
      mediaFormData: false,
      postedBody: null,
    };

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/media' && init?.method === 'POST') {
        captured.mediaFormData = init.body instanceof FormData;
        return Promise.resolve(
          jsonResponse(
            {
              id: 'media-cover-1',
              sha256: COVER_SHA,
              contentType: 'image/png',
              width: 1280,
              height: 720,
              url: `/api/media/${COVER_SHA}`,
            },
            201,
          ),
        );
      }
      if (url === '/api/catalog' && init?.method === 'POST') {
        const rawBody = typeof init.body === 'string' ? init.body : '';
        const parsed = JSON.parse(rawBody) as CatalogItemMutationRequest;
        captured.postedBody = parsed;
        const created: PanelCatalogItemView = {
          id: 'cat-fortnite',
          name: parsed.name,
          kind: 0,
          launcher: 2,
          launchCommand: parsed.launchCommand,
          launchArguments: parsed.launchArguments ?? null,
          executableMatchers: parsed.executableMatchers,
          description: parsed.description,
          coverMediaId: parsed.coverMediaId,
          coverSha256: COVER_SHA,
          logoMediaId: null,
          logoSha256: null,
          row: 'games',
          sortOrder: 0,
          version: 1,
          stationIds: parsed.stationIds ?? [],
          installedCount: 0,
        };
        return Promise.resolve(jsonResponse(created, 201));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    const onSaved = vi.fn();
    render(
      <CatalogItemModal open item={null} stations={stations} onClose={vi.fn()} onSaved={onSaved} />,
    );

    fireEvent.change(screen.getByLabelText(/NOME/i), { target: { value: 'Fortnite' } });
    fireEvent.change(screen.getByLabelText(/LAUNCHER/i), { target: { value: 'Epic' } });
    fireEvent.change(screen.getByLabelText(/COMANDO DI AVVIO/i), {
      target: { value: 'com.epicgames.launcher://apps/Fortnite' },
    });
    fireEvent.change(screen.getByLabelText(/ESEGUIBILE DEL GIOCO/i), {
      target: { value: 'FortniteClient-Win64-Shipping.exe' },
    });
    fireEvent.change(screen.getByLabelText(/DESCRIZIONE BREVE/i), {
      target: { value: 'Battle royale' },
    });

    const coverInput = screen.getByLabelText(
      it.catalog.media.chooseFileAria(it.catalog.modal.coverDropzoneLabel),
    );
    const pngFile = new File([new Uint8Array([137, 80, 78, 71])], 'fortnite.png', {
      type: 'image/png',
    });
    fireEvent.change(coverInput, { target: { files: [pngFile] } });

    await screen.findByRole('img', { name: it.catalog.modal.coverPreviewAlt });
    expect(captured.mediaFormData).toBe(true);

    // Deseleziona la postazione 11 (restano 10 postazioni)
    await user.click(screen.getByRole('button', { name: 'Postazione 11 (PC 11)' }));

    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1);
    });

    expect(captured.postedBody).not.toBeNull();
    if (captured.postedBody === null) {
      throw new Error('Payload POST /api/catalog non catturato');
    }
    const body = captured.postedBody;
    expect(body.name).toBe('Fortnite');
    expect(body.kind).toBe('Game');
    expect(body.launcher).toBe('Epic');
    expect(body.coverMediaId).toBe('media-cover-1');
    expect(body.executableMatchers).toEqual(['FortniteClient-Win64-Shipping.exe']);
    expect(body.stationIds).toHaveLength(10);
    expect(body.stationIds).not.toContain('st-11');
  });

  test('blocca salvataggio Gioco senza eseguibile con messaggio di validazione in italiano', async () => {
    const user = userEvent.setup({ delay: null });
    const fetchSpy = vi.spyOn(globalThis, 'fetch');

    render(
      <CatalogItemModal
        open
        item={null}
        stations={makeStationsList(3)}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    fireEvent.change(screen.getByLabelText(/NOME/i), { target: { value: 'Counter-Strike 2' } });
    fireEvent.change(screen.getByLabelText(/COMANDO DI AVVIO/i), {
      target: { value: 'steam://rungameid/730' },
    });
    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));

    expect(screen.getByRole('alert')).toHaveTextContent(
      it.catalog.modal.validation.matchersRequired,
    );
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  test('mostra errore restituito dal server (es. LaunchCommand non ammesso)', async () => {
    const user = userEvent.setup({ delay: null });
    apiClient.setCsrfToken('csrf-err');
    vi.spyOn(globalThis, 'fetch').mockResolvedValue(
      jsonResponse({ error: "Schema URI non consentito in 'launchCommand'." }, 400),
    );

    render(
      <CatalogItemModal
        open
        item={null}
        stations={makeStationsList(2)}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    fireEvent.change(screen.getByLabelText(/NOME/i), { target: { value: 'App test' } });
    await user.click(screen.getByRole('button', { name: it.catalog.kindLabels.App }));
    fireEvent.change(screen.getByLabelText(/COMANDO DI AVVIO/i), {
      target: { value: 'javascript:alert(1)' },
    });
    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));

    expect(await screen.findByRole('alert')).toHaveTextContent(
      "Schema URI non consentito in 'launchCommand'.",
    );
  });

  test('renderizza dinamicamente esattamente 3 chip quando il server restituisce 3 postazioni (NF-09)', () => {
    render(
      <CatalogItemModal
        open
        item={null}
        stations={makeStationsList(3)}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    const group = screen.getByRole('group', { name: it.catalog.modal.stationsLabel });
    const chips = group.querySelectorAll('button');
    expect(chips).toHaveLength(3);
    expect(chips[0]).toHaveTextContent('01');
    expect(chips[1]).toHaveTextContent('02');
    expect(chips[2]).toHaveTextContent('03');
  });
});

// Piano 049: copertina da indirizzo web e logo da file nella stessa voce (D-35, PN-10, FE-11).
describe('D-35 PN-10 CatalogItemModal copertina da indirizzo web', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('copertina da indirizzo e logo da file: POST /api/catalog con coverMediaId e logoMediaId ricevuti', async () => {
    const user = userEvent.setup({ delay: null });
    apiClient.setCsrfToken('csrf-remote');
    const LOGO_SHA = 'c'.repeat(64);
    const fetchMediaFn = vi.fn().mockResolvedValue({
      id: 'm1',
      sha256: COVER_SHA,
      contentType: 'image/jpeg',
      width: 1280,
      height: 720,
      url: `/api/media/${COVER_SHA}`,
    });
    const uploadFn = vi.fn().mockResolvedValue({
      id: 'logo-1',
      sha256: LOGO_SHA,
      contentType: 'image/png',
      width: 512,
      height: 512,
      url: `/api/media/${LOGO_SHA}`,
    });
    const captured: { postedBody: CatalogItemMutationRequest | null } = { postedBody: null };

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/catalog' && init?.method === 'POST') {
        const parsed = JSON.parse(
          typeof init.body === 'string' ? init.body : '',
        ) as CatalogItemMutationRequest;
        captured.postedBody = parsed;
        const created: PanelCatalogItemView = {
          id: 'cat-x',
          name: parsed.name,
          kind: 2,
          launcher: 0,
          launchCommand: parsed.launchCommand,
          launchArguments: null,
          executableMatchers: [],
          description: parsed.description,
          coverMediaId: parsed.coverMediaId,
          coverSha256: COVER_SHA,
          logoMediaId: parsed.logoMediaId,
          logoSha256: LOGO_SHA,
          row: 'apps',
          sortOrder: 0,
          version: 1,
          stationIds: parsed.stationIds ?? [],
          installedCount: 0,
        };
        return Promise.resolve(jsonResponse(created, 201));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    const onSaved = vi.fn();
    render(
      <CatalogItemModal
        open
        item={null}
        stations={makeStationsList(2)}
        onClose={vi.fn()}
        onSaved={onSaved}
        uploadFn={uploadFn}
        fetchMediaFn={fetchMediaFn}
      />,
    );

    fireEvent.change(screen.getByLabelText(/NOME/i), { target: { value: 'Fortnite' } });
    fireEvent.change(screen.getByLabelText(/LAUNCHER/i), { target: { value: 'Epic' } });
    fireEvent.change(screen.getByLabelText(/COMANDO DI AVVIO/i), {
      target: { value: 'com.epicgames.launcher://apps/Fortnite' },
    });
    fireEvent.change(screen.getByLabelText(/ESEGUIBILE DEL GIOCO/i), {
      target: { value: 'FortniteClient-Win64-Shipping.exe' },
    });

    const [coverFromUrl] = screen.getAllByRole('button', { name: it.catalog.media.fromUrl });
    if (coverFromUrl === undefined) {
      throw new Error('Pulsante "Da indirizzo web" della copertina assente');
    }
    expect(screen.getAllByRole('button', { name: it.catalog.media.fromUrl })).toHaveLength(2);
    await user.click(coverFromUrl);
    await user.type(
      screen.getByLabelText(it.catalog.media.urlAria(it.catalog.modal.coverDropzoneLabel)),
      'https://cdn.example.com/cover.jpg',
    );
    await user.click(screen.getByRole('button', { name: it.catalog.media.urlSubmit }));
    await screen.findByRole('img', { name: it.catalog.modal.coverPreviewAlt });
    expect(fetchMediaFn).toHaveBeenCalledWith('https://cdn.example.com/cover.jpg');

    const logoInput = screen.getByLabelText(
      it.catalog.media.chooseFileAria(it.catalog.modal.logoDropzoneLabel),
    );
    fireEvent.change(logoInput, {
      target: {
        files: [new File([new Uint8Array([137, 80, 78, 71])], 'logo.png', { type: 'image/png' })],
      },
    });
    await screen.findByRole('img', { name: it.catalog.modal.logoPreviewAlt });

    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));
    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1);
    });

    expect(captured.postedBody?.coverMediaId).toBe('m1');
    expect(captured.postedBody?.logoMediaId).toBe('logo-1');
    for (const img of Array.from(document.querySelectorAll('img'))) {
      expect(img.getAttribute('src') ?? '').toMatch(/^\/api\/media\//);
    }
  });
});
