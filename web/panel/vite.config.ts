import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Solo sviluppo: in produzione il pannello è servito da Underdome.Server (D-25, Q20).
const serverUrl = process.env.UNDERDOME_SERVER_URL ?? 'https://localhost:5443';

export default defineConfig({
  base: '/',
  plugins: [react()],
  build: {
    outDir: 'dist',
  },
  server: {
    port: 5174,
    strictPort: true,
    proxy: {
      '/api': { target: serverUrl, changeOrigin: true, secure: false },
      '/hubs': { target: serverUrl, changeOrigin: true, secure: false, ws: true },
      '/health': { target: serverUrl, changeOrigin: true, secure: false },
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test-setup.ts'],
    // Margine contro i timeout da carico della macchina (ricontrollo QA M5): il test più lento dura ~1 s.
    testTimeout: 15_000,
  },
});
