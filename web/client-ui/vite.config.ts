import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// Postazione: la shell WebView2 carica dist da disco locale, quindi percorsi relativi (D-03, §5).
export default defineConfig({
  base: './',
  plugins: [react()],
  build: {
    outDir: 'dist',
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
