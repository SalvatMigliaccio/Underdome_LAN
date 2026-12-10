import { describe, expect, it } from 'vitest';
import config from '../vite.config';

describe('D-03 pannello servito dal server', () => {
  it('usa base / (servito da Underdome.Server)', () => {
    expect(config.base).toBe('/');
  });

  it('inoltra /api, /hubs (WebSocket) e /health al server in sviluppo', () => {
    const proxy = config.server?.proxy ?? {};
    expect(Object.keys(proxy)).toEqual(expect.arrayContaining(['/api', '/hubs', '/health']));
    const hubs = proxy['/hubs'];
    expect(typeof hubs === 'object' && hubs.ws).toBe(true);
  });

  it('usa la porta 5174 senza ripiegare su un’altra (Q20)', () => {
    expect(config.server?.port).toBe(5174);
    expect(config.server?.strictPort).toBe(true);
  });
});
