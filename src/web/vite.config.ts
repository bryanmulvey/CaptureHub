import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The production build writes straight into the Host's wwwroot (git-ignored), which the
// ASP.NET Core host serves. `npm run dev` proxies server routes to a locally running Host.
const host = process.env['CAPTUREHUB_DEV_HOST'] ?? 'http://localhost:5080';

export default defineConfig({
  plugins: [react()],
  build: {
    outDir: '../CaptureHub.Host/wwwroot',
    emptyOutDir: true,
    sourcemap: false,
  },
  server: {
    port: 5173,
    proxy: {
      '/api': host,
      '/health': host,
      '/connect': host,
      '/.well-known': host,
      '/mcp': host,
    },
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    include: ['src/**/*.test.{ts,tsx}'],
    css: false,
  },
});
