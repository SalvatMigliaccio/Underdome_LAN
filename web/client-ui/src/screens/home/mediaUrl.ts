// Indirizzo di copertine e loghi: solo dal virtual host locale della shell, solo nomi di file attesi (FE-11).
// Req: FE-11, SC-12

const FILE_NAME = /^[0-9a-f]{64}\.(png|jpg|webp)$/;

/**
 * Indirizzo dell'immagine, oppure `null` se `base` non è un `https://` con la stessa origine di `allowedOrigin`
 * (`VITE_MEDIA_ORIGIN`, la stessa della CSP) o se `fileName` non è `<sha256>.png|jpg|webp`.
 */
export function mediaUrl(
  base: string | null,
  fileName: string | null,
  allowedOrigin: string | undefined = import.meta.env.VITE_MEDIA_ORIGIN as string | undefined,
): string | null {
  if (
    base === null ||
    fileName === null ||
    allowedOrigin === undefined ||
    !FILE_NAME.test(fileName)
  ) {
    return null;
  }
  let baseUrl: URL;
  let allowed: URL;
  try {
    baseUrl = new URL(base);
    allowed = new URL(allowedOrigin);
  } catch {
    return null;
  }
  if (baseUrl.protocol !== 'https:' || baseUrl.origin !== allowed.origin) {
    return null;
  }
  const folder = baseUrl.href.endsWith('/') ? baseUrl.href : `${baseUrl.href}/`;
  const url = new URL(fileName, folder);
  return url.origin === allowed.origin ? url.href : null;
}
