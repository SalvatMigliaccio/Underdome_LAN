// Client REST tipizzato per catalogo applicazioni e upload media (piani 019, 026; PN-10, FE-11).

import { apiClient } from '../../api/client';
import type { ApiClient } from '../../api/client';
import { CatalogItemKind, CatalogLauncher } from '../../api/types';
import type {
  CatalogItemKindName,
  CatalogItemMutationRequest,
  CatalogLauncherName,
  CatalogOrderResponse,
  MediaUploadResponse,
  PanelCatalogItemView,
  PanelCatalogResponse,
} from '../../api/types';

export function normalizeCatalogKind(
  kind: CatalogItemKind | CatalogItemKindName,
): CatalogItemKindName {
  if (kind === CatalogItemKind.Game || kind === 'Game') {
    return 'Game';
  }
  if (kind === CatalogItemKind.Launcher || kind === 'Launcher') {
    return 'Launcher';
  }
  return 'App';
}

export function normalizeCatalogLauncher(
  launcher: CatalogLauncher | CatalogLauncherName,
): CatalogLauncherName {
  if (launcher === CatalogLauncher.Steam || launcher === 'Steam') {
    return 'Steam';
  }
  if (launcher === CatalogLauncher.Epic || launcher === 'Epic') {
    return 'Epic';
  }
  if (launcher === CatalogLauncher.Riot || launcher === 'Riot') {
    return 'Riot';
  }
  if (launcher === CatalogLauncher.BattleNet || launcher === 'BattleNet') {
    return 'BattleNet';
  }
  return 'None';
}

export function getCatalog(client: ApiClient = apiClient): Promise<PanelCatalogResponse> {
  return client.get<PanelCatalogResponse>('/api/catalog');
}

export function createCatalogItem(
  request: CatalogItemMutationRequest,
  client: ApiClient = apiClient,
): Promise<PanelCatalogItemView> {
  return client.post<PanelCatalogItemView>('/api/catalog', request);
}

export function updateCatalogItem(
  id: string,
  request: CatalogItemMutationRequest,
  client: ApiClient = apiClient,
): Promise<PanelCatalogItemView> {
  return client.put<PanelCatalogItemView>(`/api/catalog/${encodeURIComponent(id)}`, request);
}

export async function deleteCatalogItem(id: string, client: ApiClient = apiClient): Promise<void> {
  await client.del<unknown>(`/api/catalog/${encodeURIComponent(id)}`);
}

export function reorderCatalog(
  orderedIds: readonly string[],
  client: ApiClient = apiClient,
): Promise<CatalogOrderResponse> {
  return client.put<CatalogOrderResponse>('/api/catalog/order', { orderedIds });
}

export function assignStations(
  id: string,
  stationIds: readonly string[],
  client: ApiClient = apiClient,
): Promise<PanelCatalogItemView> {
  return client.put<PanelCatalogItemView>(`/api/catalog/${encodeURIComponent(id)}/stations`, {
    stationIds,
  });
}

export function uploadMedia(
  file: File,
  client: ApiClient = apiClient,
): Promise<MediaUploadResponse> {
  const formData = new FormData();
  formData.append('file', file);
  // apiClient rileva FormData e non imposta manualmente Content-Type (lascia il boundary al browser)
  // aggiungendo automaticamente X-CSRF-TOKEN e credentials: 'same-origin'.
  return client.post<MediaUploadResponse>('/api/media', formData);
}

export const MAX_MEDIA_BYTES = 5 * 1024 * 1024;
const ALLOWED_MIME_TYPES = new Set(['image/png', 'image/jpeg', 'image/webp']);
const ALLOWED_EXTENSIONS = ['.png', '.jpg', '.jpeg', '.webp'];

export function validateMediaFile(
  file: File,
  messages: { invalidFormat: string; emptyFile: string; tooLarge: string },
): string | null {
  const mime = file.type.trim().toLowerCase();
  const nameLower = file.name.trim().toLowerCase();

  const mimeAllowed = mime.length > 0 && ALLOWED_MIME_TYPES.has(mime);
  const extAllowed = mime.length === 0 && ALLOWED_EXTENSIONS.some((ext) => nameLower.endsWith(ext));

  if (!mimeAllowed && !extAllowed) {
    return messages.invalidFormat;
  }

  if (file.size === 0) {
    return messages.emptyFile;
  }

  if (file.size > MAX_MEDIA_BYTES) {
    return messages.tooLarge;
  }

  return null;
}
