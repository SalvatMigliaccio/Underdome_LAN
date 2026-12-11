import { render, screen } from '@testing-library/react';
import { afterEach, describe, expect, it as test, vi } from 'vitest';
import { App } from './App';
import { it } from './i18n/it';

describe('NF-10 testi del pannello da risorse', () => {
  afterEach(() => {
    vi.restoreAllMocks();
  });

  test('mostra il titolo preso da i18n/it.ts', async () => {
    vi.spyOn(globalThis, 'fetch').mockImplementation((input) => {
      const url = typeof input === 'string' ? input : input instanceof URL ? input.href : input.url;
      if (url === '/api/auth/me') {
        return Promise.resolve(new Response(null, { status: 401 }));
      }
      if (url === '/api/auth/operators') {
        return Promise.resolve(
          new Response(JSON.stringify([]), {
            status: 200,
            headers: { 'Content-Type': 'application/json' },
          }),
        );
      }
      return Promise.resolve(new Response(null, { status: 404 }));
    });

    render(<App />);
    expect(await screen.findByText(it.login.emptyTitle)).toBeInTheDocument();
    expect(screen.getByRole('heading', { name: it.appTitle })).toBeInTheDocument();
    expect(it.appTitle).toBe('PANNELLO GESTIONE');
  });
});
