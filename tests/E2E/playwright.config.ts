import { mkdirSync } from 'node:fs';
import { resolve } from 'node:path';
import { defineConfig, devices } from '@playwright/test';

/**
 * Browser tests run against the real ASP.NET Core host serving the production web build.
 * Prerequisites (see docs/DEVELOPMENT.md): `dotnet build src/CaptureHub.Host` and `npm run build` in src/web.
 * localhost counts as a secure context, so service workers and IndexedDB behave as they do on HTTPS.
 */
const port = Number(process.env['E2E_PORT'] ?? 5081);
const origin = `http://localhost:${String(port)}`;
const repo = resolve(import.meta.dirname, '..', '..');
const dataRoot = resolve(import.meta.dirname, '.run', 'data');
mkdirSync(dataRoot, { recursive: true });

export default defineConfig({
  testDir: './specs',
  fullyParallel: false,
  workers: 1,
  forbidOnly: Boolean(process.env['CI']),
  retries: 0,
  reporter: [['list']],
  use: { baseURL: origin, trace: 'off' },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: {
    command: `dotnet ${resolve(repo, 'src/CaptureHub.Host/bin/Debug/net10.0/CaptureHub.Host.dll')}`,
    url: `${origin}/health/live`,
    reuseExistingServer: false,
    timeout: 60_000,
    env: {
      ASPNETCORE_ENVIRONMENT: 'Development',
      ASPNETCORE_URLS: origin,
      ASPNETCORE_CONTENTROOT: resolve(repo, 'src/CaptureHub.Host'),
      PUBLIC_ORIGIN: origin,
      DATA_ROOT: dataRoot,
      DB_CONNECTION: process.env['E2E_DB_CONNECTION'] ?? 'Host=127.0.0.1;Port=1;Database=unused;Username=unused;Password=unused;Timeout=1',
    },
  },
});
