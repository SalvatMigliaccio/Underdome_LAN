// Verifica QA indipendente Piano 026: casi limite e prove negative su CatalogPage, CatalogItemModal, MediaDropzone e catalogApi (PN-10, FE-11, PN-14, PN-15, PN-16, TR-03, NF-09, NF-10).

import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient, CSRF_HEADER_NAME } from '../../api/client';
import { CatalogItemKind, CatalogLauncher } from '../../api/types';
import type {
  CatalogItemMutationRequest,
  OperatorRole,
  PanelCatalogItemView,
  PanelStationView,
} from '../../api/types';
import { it } from '../../i18n/it';
import { AuthContext } from '../../state/useAuth';
import type { AuthContextValue } from '../../state/useAuth';
import { RealtimeContext } from '../../state/useRealtime';
import { createFakeRealtime, makeStation } from '../stations/testFixtures';
import {
  MAX_MEDIA_BYTES,
  normalizeCatalogKind,
  normalizeCatalogLauncher,
  validateMediaFile,
} from './catalogApi';
import { CatalogItemModal } from './CatalogItemModal';
import { CatalogPage } from './CatalogPage';
import { MediaDropzone } from './MediaDropzone';

const COVER_SHA = 'd'.repeat(64);
const LOGO_SHA = 'e'.repeat(64);

function jsonResponse(body: unknown, status = 200): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { 'Content-Type': 'application/json' },
  });
}

function makeAuthValue(role: OperatorRole): AuthContextValue {
  return {
    status: 'authenticated',
    operator: {
      id: role === 'Admin' ? 'op-admin' : 'op-staff',
      name: role === 'Admin' ? 'Max' : 'Staff',
      role,
    },
    inactivityMinutes: 30,
    lockReason: null,
    login: vi.fn(),
    lock: vi.fn(),
    clearLockReason: vi.fn(),
  };
}

function makeStations(count: number): PanelStationView[] {
  return Array.from({ length: count }, (_, idx) =>
    makeStation(idx + 1, {
      displayName: `PC ${String(idx + 1).padStart(2, '0')}`,
    }),
  );
}

function makeCatalogItem(
  overrides: Partial<PanelCatalogItemView> & { id: string; name: string },
): PanelCatalogItemView {
  return {
    kind: CatalogItemKind.Game,
    launcher: CatalogLauncher.Steam,
    launchCommand: 'steam://rungameid/730',
    launchArguments: null,
    executableMatchers: ['game.exe'],
    description: '',
    coverMediaId: null,
    coverSha256: null,
    logoMediaId: null,
    logoSha256: null,
    row: 'games',
    sortOrder: 0,
    version: 1,
    stationIds: [],
    installedCount: 0,
    ...overrides,
  };
}

describe('QA Piano 026 - catalogApi helpers (PN-10, FE-11)', () => {
  test('normalizza enum numerici e stringa per kind e launcher', () => {
    expect(normalizeCatalogKind(CatalogItemKind.Game)).toBe('Game');
    expect(normalizeCatalogKind('Game')).toBe('Game');
    expect(normalizeCatalogKind(CatalogItemKind.Launcher)).toBe('Launcher');
    expect(normalizeCatalogKind('Launcher')).toBe('Launcher');
    expect(normalizeCatalogKind(CatalogItemKind.App)).toBe('App');
    expect(normalizeCatalogKind('App')).toBe('App');

    expect(normalizeCatalogLauncher(CatalogLauncher.None)).toBe('None');
    expect(normalizeCatalogLauncher('None')).toBe('None');
    expect(normalizeCatalogLauncher(CatalogLauncher.Steam)).toBe('Steam');
    expect(normalizeCatalogLauncher('Steam')).toBe('Steam');
    expect(normalizeCatalogLauncher(CatalogLauncher.Epic)).toBe('Epic');
    expect(normalizeCatalogLauncher('Epic')).toBe('Epic');
    expect(normalizeCatalogLauncher(CatalogLauncher.Riot)).toBe('Riot');
    expect(normalizeCatalogLauncher('Riot')).toBe('Riot');
    expect(normalizeCatalogLauncher(CatalogLauncher.BattleNet)).toBe('BattleNet');
    expect(normalizeCatalogLauncher('BattleNet')).toBe('BattleNet');
  });

  test('validateMediaFile controlla MIME, estensione fallback, file vuoto e soglia esatta 5 MB', () => {
    const msgs = it.catalog.media;

    const emptyPng = new File([], 'empty.png', { type: 'image/png' });
    expect(validateMediaFile(emptyPng, msgs)).toBe(msgs.emptyFile);

    const exactLimit = new File([new Uint8Array(MAX_MEDIA_BYTES)], 'exact.webp', {
      type: 'image/webp',
    });
    expect(validateMediaFile(exactLimit, msgs)).toBeNull();

    const overLimit = new File([new Uint8Array(MAX_MEDIA_BYTES + 1)], 'over.jpg', {
      type: 'image/jpeg',
    });
    expect(validateMediaFile(overLimit, msgs)).toBe(msgs.tooLarge);

    const noMimeJpeg = new File([new Uint8Array([255, 216, 255])], 'photo.jpeg', { type: '' });
    expect(validateMediaFile(noMimeJpeg, msgs)).toBeNull();

    const noMimeSvg = new File(['<svg/>'], 'vector.svg', { type: '' });
    expect(validateMediaFile(noMimeSvg, msgs)).toBe(msgs.invalidFormat);

    const gifFile = new File([new Uint8Array([71, 73, 70])], 'anim.gif', { type: 'image/gif' });
    expect(validateMediaFile(gifFile, msgs)).toBe(msgs.invalidFormat);
  });
});

describe('QA Piano 026 - MediaDropzone casi limite e errori server (PN-10, FE-11)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('supporta upload via drag-and-drop e gestisce errore server 400 (magic byte non valido)', async () => {
    apiClient.setCsrfToken('csrf-dnd');
    vi.spyOn(globalThis, 'fetch').mockResolvedValueOnce(
      jsonResponse({ error: 'Formato immagine non valido (magic byte).' }, 400),
    );

    const onUploaded = vi.fn();
    const { container } = render(
      <MediaDropzone
        label={it.catalog.modal.logoDropzoneLabel}
        mediaSha256={null}
        previewAlt={it.catalog.modal.logoPreviewAlt}
        onUploaded={onUploaded}
        onRemove={vi.fn()}
      />,
    );

    const dropzone = container.querySelector('.catalog-dropzone');
    if (dropzone === null) {
      throw new Error('Dropzone non trovata');
    }

    const fakePng = new File([new Uint8Array([1, 2, 3, 4])], 'fake.png', { type: 'image/png' });
    fireEvent.dragOver(dropzone, { dataTransfer: { files: [fakePng] } });
    expect(dropzone).toHaveClass('catalog-dropzone--dragover');

    fireEvent.drop(dropzone, { dataTransfer: { files: [fakePng] } });
    expect(dropzone).not.toHaveClass('catalog-dropzone--dragover');

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Formato immagine non valido (magic byte).',
    );
    expect(onUploaded).not.toHaveBeenCalled();
  });

  test('rifiuta file vuoto client-side senza inviare POST /api/media', () => {
    const fetchSpy = vi.spyOn(globalThis, 'fetch');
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
    const emptyFile = new File([], 'empty.png', { type: 'image/png' });
    fireEvent.change(input, { target: { files: [emptyFile] } });

    expect(screen.getByRole('alert')).toHaveTextContent(it.catalog.media.emptyFile);
    expect(fetchSpy).not.toHaveBeenCalled();
  });
});

describe('QA Piano 026 - CatalogItemModal copertura completa (PN-10, FE-11, TR-03, NF-09, NF-10)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('valida nome obbligatorio, comando obbligatorio e limite massimo 10 eseguibili', async () => {
    const user = userEvent.setup({ delay: null });
    const fetchSpy = vi.spyOn(globalThis, 'fetch');

    render(
      <CatalogItemModal
        open
        item={null}
        stations={makeStations(2)}
        onClose={vi.fn()}
        onSaved={vi.fn()}
      />,
    );

    // Invio completamente vuoto
    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));
    expect(screen.getByText(it.catalog.modal.validation.nameRequired)).toBeInTheDocument();
    expect(screen.getByText(it.catalog.modal.validation.launchCommandRequired)).toBeInTheDocument();
    expect(screen.getByText(it.catalog.modal.validation.matchersRequired)).toBeInTheDocument();
    expect(fetchSpy).not.toHaveBeenCalled();

    // 11 eseguibili distinti -> errore maxMatchers
    fireEvent.change(screen.getByLabelText(/NOME/i), { target: { value: 'Gioco test' } });
    fireEvent.change(screen.getByLabelText(/COMANDO DI AVVIO/i), {
      target: { value: 'steam://rungameid/10' },
    });
    const elevenMatchers = Array.from({ length: 11 }, (_, i) => `exe${String(i + 1)}.exe`).join(
      ', ',
    );
    fireEvent.change(screen.getByLabelText(/ESEGUIBILE DEL GIOCO/i), {
      target: { value: elevenMatchers },
    });
    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));

    expect(screen.getByText(it.catalog.modal.validation.maxMatchers)).toBeInTheDocument();
    expect(fetchSpy).not.toHaveBeenCalled();
  });

  test('carica anche logo PNG, usa pulsanti rapidi Nessuna/Tutte e invia launchArguments per Launcher senza eseguibile', async () => {
    const user = userEvent.setup({ delay: null });
    apiClient.setCsrfToken('csrf-logo');
    const stations = makeStations(4);

    const captured: {
      mediaHeaders: Headers | null;
      payload: CatalogItemMutationRequest | null;
    } = {
      mediaHeaders: null,
      payload: null,
    };

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/media' && init?.method === 'POST') {
        captured.mediaHeaders = new Headers(init.headers);
        return Promise.resolve(
          jsonResponse(
            {
              id: 'media-logo-1',
              sha256: LOGO_SHA,
              contentType: 'image/png',
              width: 512,
              height: 512,
              url: `/api/media/${LOGO_SHA}`,
            },
            201,
          ),
        );
      }
      if (url === '/api/catalog' && init?.method === 'POST') {
        const parsed = JSON.parse(
          typeof init.body === 'string' ? init.body : '{}',
        ) as CatalogItemMutationRequest;
        captured.payload = parsed;
        return Promise.resolve(
          jsonResponse(
            makeCatalogItem({
              id: 'cat-steam',
              name: parsed.name,
              kind: CatalogItemKind.Launcher,
              launcher: CatalogLauncher.Steam,
              launchCommand: parsed.launchCommand,
              launchArguments: parsed.launchArguments ?? null,
              executableMatchers: [],
              logoMediaId: parsed.logoMediaId,
              logoSha256: LOGO_SHA,
              stationIds: parsed.stationIds ?? [],
            }),
            201,
          ),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    const onSaved = vi.fn();
    render(
      <CatalogItemModal open item={null} stations={stations} onClose={vi.fn()} onSaved={onSaved} />,
    );

    fireEvent.change(screen.getByLabelText(/NOME/i), { target: { value: 'Steam' } });
    await user.click(screen.getByRole('button', { name: it.catalog.kindLabels.Launcher }));
    fireEvent.change(screen.getByLabelText(/COMANDO DI AVVIO/i), {
      target: { value: 'C:\\Program Files (x86)\\Steam\\steam.exe' },
    });
    fireEvent.change(screen.getByLabelText(/ARGOMENTI OPZIONALI/i), {
      target: { value: '-silent' },
    });

    // Upload logo nella seconda dropzone
    const logoInput = screen.getByLabelText(
      it.catalog.media.chooseFileAria(it.catalog.modal.logoDropzoneLabel),
    );
    const logoFile = new File([new Uint8Array([137, 80, 78, 71])], 'steam-logo.png', {
      type: 'image/png',
    });
    fireEvent.change(logoInput, { target: { files: [logoFile] } });
    const logoImg = await screen.findByRole('img', { name: it.catalog.modal.logoPreviewAlt });
    expect(logoImg).toHaveAttribute('src', `/api/media/${LOGO_SHA}`);

    expect(captured.mediaHeaders).not.toBeNull();
    if (captured.mediaHeaders === null) {
      throw new Error('Header upload logo non catturati');
    }
    expect(captured.mediaHeaders.get(CSRF_HEADER_NAME)).toBe('csrf-logo');
    expect(captured.mediaHeaders.has('Content-Type')).toBe(false);

    // Pulsante rapido "Nessuna" -> poi seleziona solo postazione 02
    await user.click(screen.getByRole('button', { name: it.catalog.modal.stationsSelectNone }));
    await user.click(screen.getByRole('button', { name: 'Postazione 02 (PC 02)' }));

    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));

    await waitFor(() => {
      expect(onSaved).toHaveBeenCalledTimes(1);
    });
    expect(captured.payload).toEqual({
      name: 'Steam',
      kind: 'Launcher',
      launcher: 'Steam',
      launchCommand: 'C:\\Program Files (x86)\\Steam\\steam.exe',
      launchArguments: '-silent',
      executableMatchers: [],
      description: '',
      coverMediaId: null,
      logoMediaId: 'media-logo-1',
      stationIds: ['st-2'],
    });
  });

  test('mostra messaggio stationsEmpty quando il database non ha postazioni configurate', () => {
    render(<CatalogItemModal open item={null} stations={[]} onClose={vi.fn()} onSaved={vi.fn()} />);
    expect(screen.getByText(it.catalog.modal.stationsEmpty)).toBeInTheDocument();
  });
});

describe('QA Piano 026 - CatalogPage placeholder SVG, range complessi, sposta su, annulla elimina e gestione errori (PN-10, PN-14, NF-09)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('mostra placeholder SVG quando coverSha256 è null, range "01–02, 04–05, 11", "Nessuna", sposta su e annulla eliminazione', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-qa');
    const realtime = createFakeRealtime();
    const stations = makeStations(11);
    const nonContiguousIds = [
      stations[0]?.id ?? '',
      stations[1]?.id ?? '',
      stations[3]?.id ?? '',
      stations[4]?.id ?? '',
      stations[10]?.id ?? '',
    ];

    const itemA = makeCatalogItem({
      id: 'a',
      name: 'Valorant',
      kind: CatalogItemKind.Game,
      launcher: CatalogLauncher.Riot,
      description: 'Tactical shooter',
      coverMediaId: 'm-a',
      coverSha256: COVER_SHA,
      stationIds: nonContiguousIds,
      installedCount: 3,
      sortOrder: 0,
    });
    const itemB = makeCatalogItem({
      id: 'b',
      name: 'OBS Studio',
      kind: CatalogItemKind.App,
      launcher: CatalogLauncher.None,
      description: 'Streaming locale',
      coverMediaId: null,
      coverSha256: null,
      stationIds: [],
      installedCount: 0,
      sortOrder: 1,
    });

    const mutatingCalls: { method: string; url: string; body: unknown }[] = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      const method = init?.method ?? 'GET';
      if (method !== 'GET') {
        mutatingCalls.push({
          method,
          url,
          body: typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined,
        });
      }
      if (url === '/api/catalog' && method === 'GET') {
        return Promise.resolve(jsonResponse({ catalogVersion: 1, items: [itemA, itemB] }));
      }
      if (url === '/api/stations' && method === 'GET') {
        return Promise.resolve(jsonResponse(stations));
      }
      if (url === '/api/catalog/order' && method === 'PUT') {
        return Promise.resolve(jsonResponse({ catalogVersion: 2 }));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <AuthContext.Provider value={makeAuthValue('Admin')}>
        <RealtimeContext.Provider value={realtime.value}>
          <CatalogPage />
        </RealtimeContext.Provider>
      </AuthContext.Provider>,
    );

    // Intestazione singolare: 1 GIOCO, 1 LAUNCHER E APP
    expect(
      await screen.findByRole('heading', { name: /CATALOGO · 1 GIOCO, 1 LAUNCHER E APP/i }),
    ).toBeInTheDocument();

    // Range non contiguo e "Nessuna" + ratio "3/5" e "—"
    expect(screen.getByText('01–02, 04–05, 11')).toBeInTheDocument();
    expect(screen.getByText(it.catalog.stationsNone)).toBeInTheDocument();
    expect(screen.getByText('3/5')).toBeInTheDocument();

    // Placeholder SVG su OBS Studio (coverSha256 === null)
    const placeholder = screen.getByLabelText(it.catalog.coverPlaceholderLabel);
    expect(placeholder.querySelector('svg')).not.toBeNull();

    // Prima riga ha "Sposta su" disabilitato, ultima riga ha "Sposta giù" disabilitato
    expect(
      screen.getByRole('button', { name: it.catalog.actions.moveUp('Valorant') }),
    ).toBeDisabled();
    expect(
      screen.getByRole('button', { name: it.catalog.actions.moveDown('OBS Studio') }),
    ).toBeDisabled();

    // Sposta su OBS Studio -> PUT /api/catalog/order con ['b', 'a']
    await user.click(screen.getByRole('button', { name: it.catalog.actions.moveUp('OBS Studio') }));
    await waitFor(() => {
      expect(mutatingCalls).toContainEqual({
        method: 'PUT',
        url: '/api/catalog/order',
        body: { orderedIds: ['b', 'a'] },
      });
    });

    // Ricerca per descrizione nasconde i pulsanti di riordino e mostra solo la voce corrispondente
    const searchInput = screen.getByLabelText(it.catalog.searchLabel);
    await user.type(searchInput, 'streaming');
    expect(screen.getByText('OBS Studio')).toBeInTheDocument();
    expect(screen.queryByText('Valorant')).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: it.catalog.actions.moveUp('OBS Studio') }),
    ).not.toBeInTheDocument();

    // Ricerca senza corrispondenze mostra stato emptyFiltered
    await user.clear(searchInput);
    await user.type(searchInput, 'inesistente-xyz');
    expect(screen.getByText(it.catalog.emptyFiltered)).toBeInTheDocument();
    await user.clear(searchInput);

    // Annulla eliminazione non invia DELETE
    const obsRow = screen.getByText('OBS Studio').closest('tr');
    if (obsRow === null) {
      throw new Error('Riga OBS Studio non trovata');
    }
    await user.click(within(obsRow).getByRole('button', { name: it.catalog.actions.delete }));
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: it.catalog.deleteModal.cancel }));
    expect(screen.queryByRole('dialog')).not.toBeInTheDocument();
    expect(mutatingCalls.some((c) => c.method === 'DELETE')).toBe(false);
  });

  test('gestisce errore iniziale di GET /api/catalog con pulsante Riprova', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    let attempt = 0;

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/catalog') {
        attempt += 1;
        if (attempt === 1) {
          return Promise.resolve(
            jsonResponse({ error: 'Database temporaneamente occupato.' }, 503),
          );
        }
        return Promise.resolve(jsonResponse({ catalogVersion: 1, items: [] }));
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse([]));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <AuthContext.Provider value={makeAuthValue('Admin')}>
        <RealtimeContext.Provider value={realtime.value}>
          <CatalogPage />
        </RealtimeContext.Provider>
      </AuthContext.Provider>,
    );

    expect(await screen.findByRole('alert')).toHaveTextContent(
      'Database temporaneamente occupato.',
    );

    await user.click(screen.getByRole('button', { name: it.catalog.retry }));
    expect(await screen.findByText(it.catalog.empty)).toBeInTheDocument();
  });
});
