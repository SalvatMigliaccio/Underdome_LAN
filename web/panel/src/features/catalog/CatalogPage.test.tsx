// Test CatalogPage: elenco, intestazione, filtri, riordino, modifica, assegnazioni, soft-delete, ruoli Admin/Operator e SignalR CatalogUpdated (piano 026, criteri 1, 4, 5 e 6; PN-10, PN-14, NF-09).

import { act, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { apiClient } from '../../api/client';
import { CatalogItemKind, CatalogLauncher } from '../../api/types';
import type { OperatorRole, PanelCatalogItemView, PanelStationView } from '../../api/types';
import { it } from '../../i18n/it';
import { AuthContext } from '../../state/useAuth';
import type { AuthContextValue } from '../../state/useAuth';
import { RealtimeContext } from '../../state/useRealtime';
import { createFakeRealtime, makeStation } from '../stations/testFixtures';
import { CatalogPage } from './CatalogPage';

const COVER_SHA = 'c'.repeat(64);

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

describe('CatalogPage (PN-10, PN-14, NF-09, Q41)', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    apiClient.setCsrfToken(null);
  });

  test('carica 4 giochi + 5 launcher/app, mostra conteggi reali, copertine, range postazioni, filtri e nessun banner DA APPROVARE', async () => {
    const user = userEvent.setup();
    const realtime = createFakeRealtime();
    const stations = makeStations(11);
    const allIds = stations.map((s) => s.id);
    const firstTenIds = allIds.slice(0, 10);

    const items: PanelCatalogItemView[] = [
      makeCatalogItem({
        id: 'g1',
        name: 'Fortnite',
        kind: CatalogItemKind.Game,
        launcher: CatalogLauncher.Epic,
        coverMediaId: 'm1',
        coverSha256: COVER_SHA,
        stationIds: allIds,
        installedCount: 8,
        sortOrder: 0,
      }),
      makeCatalogItem({
        id: 'g2',
        name: 'Rocket League',
        kind: CatalogItemKind.Game,
        launcher: CatalogLauncher.Epic,
        stationIds: firstTenIds,
        installedCount: 10,
        sortOrder: 1,
      }),
      makeCatalogItem({
        id: 'g3',
        name: 'League of Legends',
        kind: CatalogItemKind.Game,
        launcher: CatalogLauncher.Riot,
        stationIds: allIds,
        installedCount: 11,
        sortOrder: 2,
      }),
      makeCatalogItem({
        id: 'g4',
        name: 'Call of Duty: Warzone',
        kind: CatalogItemKind.Game,
        launcher: CatalogLauncher.BattleNet,
        stationIds: allIds,
        installedCount: 5,
        sortOrder: 3,
      }),
      makeCatalogItem({
        id: 'l1',
        name: 'Steam',
        kind: CatalogItemKind.Launcher,
        launcher: CatalogLauncher.None,
        stationIds: allIds,
        installedCount: 11,
        sortOrder: 4,
      }),
      makeCatalogItem({
        id: 'l2',
        name: 'Epic Games',
        kind: CatalogItemKind.Launcher,
        launcher: CatalogLauncher.None,
        stationIds: allIds,
        installedCount: 11,
        sortOrder: 5,
      }),
      makeCatalogItem({
        id: 'l3',
        name: 'Riot Client',
        kind: CatalogItemKind.Launcher,
        launcher: CatalogLauncher.None,
        stationIds: allIds,
        installedCount: 11,
        sortOrder: 6,
      }),
      makeCatalogItem({
        id: 'l4',
        name: 'Battle.net',
        kind: CatalogItemKind.Launcher,
        launcher: CatalogLauncher.None,
        stationIds: allIds,
        installedCount: 11,
        sortOrder: 7,
      }),
      makeCatalogItem({
        id: 'a1',
        name: 'Discord',
        kind: CatalogItemKind.App,
        launcher: CatalogLauncher.None,
        description: 'Chat vocale di sala',
        stationIds: allIds,
        installedCount: 11,
        sortOrder: 8,
      }),
    ];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/catalog') {
        return Promise.resolve(jsonResponse({ catalogVersion: 3, items }));
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse(stations));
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

    expect(
      await screen.findByRole('heading', { name: /CATALOGO · 4 GIOCHI, 5 LAUNCHER E APP/i }),
    ).toBeInTheDocument();

    // Nessun banner Fase 2 "DA APPROVARE" (Q41)
    expect(screen.queryByText(/DA APPROVARE/i)).not.toBeInTheDocument();

    // Copertina e intervalli postazioni
    const coverImg = screen.getByRole('img', { name: it.catalog.coverAlt('Fortnite') });
    expect(coverImg).toHaveAttribute('src', `/api/media/${COVER_SHA}`);
    expect(screen.getAllByText('01–11').length).toBeGreaterThan(0);
    expect(screen.getByText('01–10')).toBeInTheDocument();
    expect(screen.getByText('8/11')).toBeInTheDocument();

    // Filtri categoria + ricerca
    await user.click(screen.getByRole('button', { name: it.catalog.filterApps }));
    expect(screen.getByText('Discord')).toBeInTheDocument();
    expect(screen.queryByText('Fortnite')).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: it.catalog.filterAll }));
    await user.type(screen.getByLabelText(it.catalog.searchLabel), 'rocket');
    expect(screen.getByText('Rocket League')).toBeInTheDocument();
    expect(screen.queryByText('Fortnite')).not.toBeInTheDocument();
  });

  test('Admin esegue Modifica (PUT), riordino (PUT /order), assegnazioni (PUT /stations) ed Elimina con conferma (DELETE)', async () => {
    const user = userEvent.setup();
    apiClient.setCsrfToken('csrf-admin');
    const realtime = createFakeRealtime();
    const stations = makeStations(3);
    const allIds = stations.map((s) => s.id);

    const item1 = makeCatalogItem({
      id: 'item-1',
      name: 'Counter-Strike 2',
      executableMatchers: ['cs2.exe'],
      stationIds: allIds,
      sortOrder: 0,
    });
    const item2 = makeCatalogItem({
      id: 'item-2',
      name: 'Discord',
      kind: CatalogItemKind.App,
      launcher: CatalogLauncher.None,
      launchCommand: 'C:\\Apps\\Discord.exe',
      executableMatchers: [],
      stationIds: allIds,
      sortOrder: 1,
    });

    const calls: { method: string; url: string; body: unknown }[] = [];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input, init) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      const method = init?.method ?? 'GET';
      const parsedBody =
        typeof init?.body === 'string' ? (JSON.parse(init.body) as unknown) : undefined;
      if (method !== 'GET') {
        calls.push({ method, url, body: parsedBody });
      }

      if (url === '/api/catalog' && method === 'GET') {
        return Promise.resolve(jsonResponse({ catalogVersion: 1, items: [item1, item2] }));
      }
      if (url === '/api/stations' && method === 'GET') {
        return Promise.resolve(jsonResponse(stations));
      }
      if (url === '/api/catalog/item-1' && method === 'PUT') {
        return Promise.resolve(jsonResponse({ ...item1, name: 'CS2 Updated' }));
      }
      if (url === '/api/catalog/order' && method === 'PUT') {
        return Promise.resolve(jsonResponse({ catalogVersion: 2 }));
      }
      if (url === '/api/catalog/item-2/stations' && method === 'PUT') {
        return Promise.resolve(jsonResponse({ ...item2, stationIds: ['st-1', 'st-2'] }));
      }
      if (url === '/api/catalog/item-2' && method === 'DELETE') {
        return Promise.resolve(new Response(null, { status: 204 }));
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

    expect(await screen.findByText('Counter-Strike 2')).toBeInTheDocument();

    // 1. Modifica
    const row1 = screen.getByText('Counter-Strike 2').closest('tr');
    if (row1 === null) {
      throw new Error('Riga Counter-Strike 2 non trovata');
    }
    await user.click(within(row1).getByRole('button', { name: it.catalog.actions.edit }));
    const nameInput = screen.getByLabelText(/NOME/i);
    await user.clear(nameInput);
    await user.type(nameInput, 'CS2 Updated');
    await user.click(screen.getByRole('button', { name: it.catalog.modal.save }));
    expect(await screen.findByText('CS2 Updated')).toBeInTheDocument();

    // 2. Sposta giù CS2 Updated -> ordine [item-2, item-1]
    await user.click(
      screen.getByRole('button', { name: it.catalog.actions.moveDown('CS2 Updated') }),
    );
    await waitFor(() => {
      expect(calls.some((c) => c.method === 'PUT' && c.url === '/api/catalog/order')).toBe(true);
    });
    const orderCall = calls.find((c) => c.url === '/api/catalog/order');
    expect(orderCall?.body).toEqual({ orderedIds: ['item-2', 'item-1'] });

    // 3. Assegnazioni postazioni su Discord
    const rowDiscord = screen.getByText('Discord').closest('tr');
    if (rowDiscord === null) {
      throw new Error('Riga Discord non trovata');
    }
    await user.click(within(rowDiscord).getByRole('button', { name: it.catalog.actions.stations }));
    await user.click(screen.getByRole('button', { name: 'Postazione 03 (PC 03)' }));
    await user.click(screen.getByRole('button', { name: it.catalog.stationsModal.save }));
    await waitFor(() => {
      expect(
        calls.some((c) => c.method === 'PUT' && c.url === '/api/catalog/item-2/stations'),
      ).toBe(true);
    });
    const assignCall = calls.find((c) => c.url === '/api/catalog/item-2/stations');
    expect(assignCall?.body).toEqual({ stationIds: ['st-1', 'st-2'] });

    // 4. Elimina Discord con conferma
    const rowDiscordAfter = screen.getByText('Discord').closest('tr');
    if (rowDiscordAfter === null) {
      throw new Error('Riga Discord non trovata per eliminazione');
    }
    await user.click(
      within(rowDiscordAfter).getByRole('button', { name: it.catalog.actions.delete }),
    );
    const dialog = screen.getByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: it.catalog.deleteModal.confirm }));

    await waitFor(() => {
      expect(screen.queryByText('Discord')).not.toBeInTheDocument();
    });
    expect(calls.some((c) => c.method === 'DELETE' && c.url === '/api/catalog/item-2')).toBe(true);
  });

  test('Operator non-admin vede tabella in sola lettura senza controlli mutativi (PN-14)', async () => {
    const realtime = createFakeRealtime();
    const stations = makeStations(2);
    const items = [
      makeCatalogItem({
        id: 'g1',
        name: 'Fortnite',
        stationIds: stations.map((s) => s.id),
      }),
    ];

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/catalog') {
        return Promise.resolve(jsonResponse({ catalogVersion: 1, items }));
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse(stations));
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(
      <AuthContext.Provider value={makeAuthValue('Operator')}>
        <RealtimeContext.Provider value={realtime.value}>
          <CatalogPage />
        </RealtimeContext.Provider>
      </AuthContext.Provider>,
    );

    expect(await screen.findByText('Fortnite')).toBeInTheDocument();
    expect(screen.getByText(it.catalog.readOnlyNotice)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: it.catalog.addButton })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: it.catalog.actions.edit })).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: it.catalog.actions.stations }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: it.catalog.actions.delete }),
    ).not.toBeInTheDocument();
    expect(
      screen.queryByRole('button', { name: it.catalog.actions.moveUp('Fortnite') }),
    ).not.toBeInTheDocument();
  });

  test('si aggiorna automaticamente su evento SignalR CatalogUpdated e su onReconnected', async () => {
    const realtime = createFakeRealtime();
    const stations = makeStations(2);
    let catalogFetchCount = 0;

    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/catalog') {
        catalogFetchCount += 1;
        const name =
          catalogFetchCount === 1
            ? 'Gioco Uno'
            : catalogFetchCount === 2
              ? 'Gioco Due'
              : 'Gioco Tre';
        return Promise.resolve(
          jsonResponse({
            catalogVersion: catalogFetchCount,
            items: [makeCatalogItem({ id: `g-${String(catalogFetchCount)}`, name })],
          }),
        );
      }
      if (url === '/api/stations') {
        return Promise.resolve(jsonResponse(stations));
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

    expect(await screen.findByText('Gioco Uno')).toBeInTheDocument();

    act(() => {
      realtime.emit('CatalogUpdated', 2);
    });
    expect(await screen.findByText('Gioco Due')).toBeInTheDocument();

    act(() => {
      realtime.triggerReconnected();
    });
    expect(await screen.findByText('Gioco Tre')).toBeInTheDocument();
  });
});
