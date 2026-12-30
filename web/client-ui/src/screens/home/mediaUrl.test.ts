import { describe, expect, it } from 'vitest';
import { mediaUrl } from './mediaUrl';

const ORIGIN = 'https://media.underdome.example';
const HASH = 'a'.repeat(64);

describe('FE-11 immagini solo dal virtual host locale', () => {
  it('base giusta e nome <sha256>.png|jpg|webp -> indirizzo', () => {
    expect(mediaUrl(`${ORIGIN}/`, `${HASH}.png`, ORIGIN)).toBe(`${ORIGIN}/${HASH}.png`);
    expect(mediaUrl(ORIGIN, `${HASH}.jpg`, ORIGIN)).toBe(`${ORIGIN}/${HASH}.jpg`);
    expect(mediaUrl(`${ORIGIN}/media/`, `${HASH}.webp`, ORIGIN)).toBe(
      `${ORIGIN}/media/${HASH}.webp`,
    );
  });

  it('nomi o basi non validi -> null', () => {
    expect(mediaUrl(`${ORIGIN}/`, '../x.png', ORIGIN)).toBeNull();
    expect(mediaUrl('https://evil.example/', `${HASH}.png`, ORIGIN)).toBeNull();
    expect(mediaUrl('http://media.underdome.example/', `${HASH}.png`, ORIGIN)).toBeNull();
    expect(mediaUrl(`${ORIGIN}/`, `${HASH}.svg`, ORIGIN)).toBeNull();
    expect(mediaUrl(`${ORIGIN}/`, `${HASH.toUpperCase()}.png`, ORIGIN)).toBeNull();
    expect(mediaUrl(`${ORIGIN}/`, null, ORIGIN)).toBeNull();
    expect(mediaUrl(null, `${HASH}.png`, ORIGIN)).toBeNull();
    expect(mediaUrl('non un url', `${HASH}.png`, ORIGIN)).toBeNull();
    expect(mediaUrl(`${ORIGIN}/`, `${HASH}.png`, '')).toBeNull();
  });

  it('senza origine esplicita usa VITE_MEDIA_ORIGIN', () => {
    expect(mediaUrl(`${ORIGIN}/`, `${HASH}.png`)).toBe(`${ORIGIN}/${HASH}.png`);
  });
});
