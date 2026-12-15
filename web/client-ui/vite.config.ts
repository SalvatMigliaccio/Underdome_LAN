import react from '@vitejs/plugin-react';
import type { Plugin } from 'vite';
import { defineConfig } from 'vitest/config';

/**
 * Content-Security-Policy della postazione (piano 043, par. 5.5; SC-11, SC-12): solo risorse del pacchetto e
 * immagini dall'origine locale della shell; nessuna connessione di rete dal frontend.
 */
export function buildCsp(mediaOrigin: string): string {
  return [
    "default-src 'none'",
    "script-src 'self'",
    "style-src 'self'",
    `img-src 'self' ${mediaOrigin}`,
    "font-src 'self'",
    "connect-src 'none'",
    "base-uri 'none'",
    "form-action 'none'",
    "object-src 'none'",
  ].join('; ');
}

/** Valida `VITE_MEDIA_ORIGIN`: obbligatoria, `https://` e solo origine (niente percorso). */
export function validateMediaOrigin(value: string | undefined): string {
  if (value === undefined || value.trim() === '') {
    throw new Error(
      'VITE_MEDIA_ORIGIN mancante: impostarla in web/client-ui/.env (uguale a https://{Shell:MediaHost}).',
    );
  }
  let url: URL;
  try {
    url = new URL(value);
  } catch {
    throw new Error(`VITE_MEDIA_ORIGIN non valida: "${value}".`);
  }
  if (url.protocol !== 'https:' || url.origin !== value.replace(/\/$/, '')) {
    throw new Error(
      `VITE_MEDIA_ORIGIN deve essere un'origine https:// senza percorso: "${value}".`,
    );
  }
  return url.origin;
}

/** Aggiunge il meta CSP solo nella build: in `vite dev` lo script di React Refresh è in linea. */
export function cspPlugin(): Plugin {
  let csp = '';
  return {
    name: 'underdome-client-csp',
    apply: 'build',
    configResolved(config) {
      const origin = config.env.VITE_MEDIA_ORIGIN as string | undefined;
      csp = buildCsp(validateMediaOrigin(origin));
    },
    transformIndexHtml: {
      order: 'post',
      handler: () => [
        {
          tag: 'meta',
          attrs: { 'http-equiv': 'Content-Security-Policy', content: csp },
          injectTo: 'head-prepend',
        },
      ],
    },
  };
}

// Postazione: la shell WebView2 carica dist da disco locale, quindi percorsi relativi (D-03, §5).
export default defineConfig({
  base: './',
  plugins: [react(), cspPlugin()],
  build: {
    outDir: 'dist',
    // Niente risorse in linea come data: URI, che la CSP (font-src/img-src 'self') bloccherebbe.
    assetsInlineLimit: 0,
  },
  server: {
    port: 5173,
    strictPort: true,
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test-setup.ts'],
  },
});
