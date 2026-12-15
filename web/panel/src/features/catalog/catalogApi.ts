// Client REST tipizzato per catalogo applicazioni, upload media e media da indirizzo (piani 019, 026, 049; PN-10, FE-11, D-35).

import { apiClient } from '../../api/client';
import type { ApiClient } from '../../api/client';
import { CatalogItemKind, CatalogLauncher } from '../../api/types';
import { it } from '../../i18n/it';
import { ApiError } from '../../lib/errors';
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

// --- Media da indirizzo web (piano 049; D-35, FE-11) ---

/** Uguale al predefinito del server (RemoteFetch:MaxUrlLength, piano 048). */
export const MAX_REMOTE_URL_LENGTH = 2048;

export interface RemoteUrlMessages {
  urlEmpty: string;
  urlTooLong: string;
  urlInvalid: string;
  urlHttpsRequired: string;
  urlCredentials: string;
}

/** Il server scarica l'immagine e la salva come POST /api/media; il browser non contatta mai il sito esterno (FE-11). */
export function fetchMediaFromUrl(
  url: string,
  client: ApiClient = apiClient,
): Promise<MediaUploadResponse> {
  return client.post<MediaUploadResponse>('/api/media/from-url', { url });
}

/** Controllo preliminare sul client; la verifica vera (SSRF, formato) la fa il server. */
export function validateRemoteUrl(raw: string, messages: RemoteUrlMessages): string | null {
  const value = raw.trim();
  if (value.length === 0) {
    return messages.urlEmpty;
  }
  if (value.length > MAX_REMOTE_URL_LENGTH) {
    return messages.urlTooLong;
  }
  let parsed: URL;
  try {
    parsed = new URL(value);
  } catch {
    return messages.urlInvalid;
  }
  if (parsed.protocol !== 'https:') {
    return messages.urlHttpsRequired;
  }
  if (parsed.username.length > 0 || parsed.password.length > 0) {
    return messages.urlCredentials;
  }
  return null;
}

/** Codici il cui messaggio del server contiene dati variabili (stato HTTP, limite in MB). */
const SERVER_MESSAGE_CODES = new Set(['http-error', 'too-large']);

function serverMessage(err: ApiError): string | null {
  return err.detail !== undefined && err.detail.length > 0 ? err.detail : null;
}

/** Converte l'errore di POST /api/media/from-url nel testo da mostrare (NF-10). */
export function remoteFetchErrorMessage(err: unknown): string {
  const media = it.catalog.media;
  if (!(err instanceof ApiError)) {
    return media.urlFetchFailed;
  }
  const code = err.code;
  if (code !== undefined && !SERVER_MESSAGE_CODES.has(code)) {
    const local = media.remoteErrors[code];
    if (local !== undefined) {
      return local;
    }
  }
  return serverMessage(err) ?? media.urlFetchFailed;
}

/** Estrae un indirizzo da un trascinamento: prima riga utile di text/uri-list, poi text/plain. Mai text/html. */
export function readDroppedUrl(data: Pick<DataTransfer, 'getData'>): string {
  const uriList = data.getData('text/uri-list');
  const fromList = uriList
    .split(/\r?\n/)
    .map((line) => line.trim())
    .find((line) => line.length > 0 && !line.startsWith('#'));
  if (fromList !== undefined) {
    return fromList;
  }
  return data.getData('text/plain').trim();
}
