import { expect, test, type Page } from '@playwright/test';
import { readDrafts, submitShare } from '../support/share';

/** Waits until the page is controlled by the current service worker (first install needs one reload to be sure). */
async function controlledPage(page: Page): Promise<void> {
  await page.goto('/');
  await page.evaluate(async () => {
    await navigator.serviceWorker.ready;
  });
  await page.reload();
  await expect.poll(() => page.evaluate(() => navigator.serviceWorker.controller !== null)).toBe(true);
}

test.describe('T01 spike 3: manifest and service worker', () => {
  test('manifest is valid for installation and declares the share target the spec requires', async ({ page, request }) => {
    const response = await request.get('/manifest.webmanifest');
    expect(response.status()).toBe(200);
    expect(response.headers()['content-type']).toContain('manifest+json');
    expect(response.headers()['cache-control']).toBe('no-cache');

    await controlledPage(page);
    const cdp = await page.context().newCDPSession(page);
    const parsed = await cdp.send('Page.getAppManifest');
    expect(parsed.errors).toEqual([]);
    const manifest = JSON.parse(parsed.data ?? '{}') as Record<string, unknown>;
    expect(manifest['name']).toBe('Capture Hub');
    expect(manifest['id']).toBe('/');
    expect(manifest['start_url']).toBe('/capture');
    expect(manifest['display']).toBe('standalone');
    const target = manifest['share_target'] as { action: string; method: string; enctype: string; params: { files: { accept: string[] }[] } };
    expect(target.action).toBe('/share-target');
    expect(target.method).toBe('POST');
    expect(target.enctype).toBe('multipart/form-data');
    expect(target.params.files[0]?.accept).toEqual(['image/*', 'application/pdf', 'text/plain', 'application/octet-stream']);

    const installability = await cdp.send('Page.getInstallabilityErrors');
    expect(installability.installabilityErrors).toEqual([]);

    for (const icon of ['icon-192.png', 'icon-512.png', 'icon-maskable-512.png']) {
      const png = await request.get(`/icons/${icon}`);
      expect(png.status()).toBe(200);
      expect(png.headers()['content-type']).toBe('image/png');
    }
  });

  test('worker is served revalidating, controls the page, and precaches exactly the versioned shell', async ({ page, request }) => {
    const sw = await request.get('/sw.js');
    expect(sw.status()).toBe(200);
    expect(sw.headers()['content-type']).toContain('javascript');
    expect(sw.headers()['cache-control']).toBe('no-cache');

    await controlledPage(page);
    const caches = await page.evaluate(async () => {
      const result: Record<string, string[]> = {};
      for (const name of await globalThis.caches.keys()) {
        result[name] = (await (await globalThis.caches.open(name)).keys()).map((r) => new URL(r.url).pathname).sort();
      }
      return result;
    });
    const names = Object.keys(caches);
    expect(names).toHaveLength(1);
    expect(names[0]).toMatch(/^capturehub-shell-[0-9a-f]{16}$/);
    const urls = caches[names[0] ?? ''] ?? [];
    expect(urls).toContain('/index.html');
    expect(urls).toContain('/manifest.webmanifest');
    expect(urls.some((u) => u.startsWith('/assets/index-') && u.endsWith('.js'))).toBe(true);
    expect(urls.some((u) => u === '/sw.js')).toBe(false);
    expect(urls.some((u) => /^\/(api|connect|mcp|health|auth)/.test(u))).toBe(false);
  });

  test('app shell opens offline, while server routes are never answered from a cache', async ({ page, context }) => {
    await controlledPage(page);
    await context.setOffline(true);
    try {
      await page.goto('/capture');
      await expect(page).toHaveTitle('Capture Hub');
      await expect(page.locator('#root')).not.toBeEmpty();

      const apiOutcome = await page.evaluate(async () => {
        try {
          const response = await fetch('/api/v1/notes');
          return `status ${String(response.status)}`;
        } catch {
          return 'network error';
        }
      });
      expect(apiOutcome).toBe('network error');
    } finally {
      await context.setOffline(false);
    }
  });
});

test.describe('T01 spike 3: share target', () => {
  test('a share with text, a link and files becomes a local draft, then lands on the capture page; nothing reaches the server', async ({ page }) => {
    await controlledPage(page);
    const shareResponse = page.waitForResponse((r) => r.url().endsWith('/share-target'));

    await submitShare(page, {
      title: 'Router notes',
      text: 'Buy batteries #home',
      url: 'https://example.com/a?b=c',
      files: [
        { name: 'list.txt', type: 'text/plain', content: 'milk\neggs' },
        { name: 'shot.png', type: 'image/png', content: 2048 },
      ],
    });
    await page.waitForURL(/\/capture\?draft=[0-9a-f-]{36}$/);
    const draftId = new URL(page.url()).searchParams.get('draft');

    const drafts = await readDrafts(page);
    expect(drafts).toHaveLength(1);
    const draft = drafts[0];
    expect(draft?.id).toBe(draftId);
    expect(draft?.title).toBe('Router notes');
    expect(draft?.text).toBe('Buy batteries #home');
    expect(draft?.url).toBe('https://example.com/a?b=c');
    expect(draft?.files.map((f) => [f.name, f.type, f.size, f.text])).toEqual([
      ['list.txt', 'text/plain', 9, 'milk\neggs'],
      ['shot.png', 'image/png', 2048, null],
    ]);
    expect(draft?.rejected).toEqual([]);
    // The POST to /share-target was answered by the worker itself (a 303), not by the host.
    const answered = await shareResponse;
    expect(answered.status()).toBe(303);
    expect(answered.fromServiceWorker()).toBe(true);
  });

  test('files over the per-file cap are reported as rejected, not silently dropped and not stored', async ({ page }) => {
    await controlledPage(page);
    await submitShare(page, {
      text: 'big one',
      files: [
        { name: 'small.txt', type: 'text/plain', content: 'ok' },
        { name: 'huge.bin', type: 'application/octet-stream', content: 26 * 1024 * 1024 },
      ],
    });
    await page.waitForURL(/\/capture\?draft=/);
    const [draft] = await readDrafts(page);
    expect(draft?.files.map((f) => f.name)).toEqual(['small.txt']);
    expect(draft?.rejected).toEqual([{ name: 'huge.bin', size: 26 * 1024 * 1024, reason: 'too_large' }]);
  });

  test('hostile share content is stored as inert data and never echoed into any page', async ({ page }) => {
    await controlledPage(page);
    const payload = '<img src=x onerror="document.title=\'pwned\'"><script>document.title="pwned"</script>';
    await submitShare(page, { title: payload, text: payload, url: 'javascript:alert(1)' });
    await page.waitForURL(/\/capture\?draft=/);
    await expect(page).toHaveTitle('Capture Hub');
    const [draft] = await readDrafts(page);
    expect(draft?.title).toBe(payload);
    expect(draft?.url).toBe('javascript:alert(1)');
    expect(await page.content()).not.toContain('onerror');
  });

  test('when storage fails the worker shows an honest failure page and no draft exists', async ({ page }) => {
    await controlledPage(page);
    const cdp = await page.context().newCDPSession(page);
    const origin = new URL(page.url()).origin;
    // Leave the origin almost no storage so the draft transaction must fail with a quota error.
    await cdp.send('Storage.overrideQuotaForOrigin', { origin, quotaSize: 1024 });
    try {
      const response = page.waitForResponse((r) => r.url().endsWith('/share-target'));
      await submitShare(page, { title: 'MARKER-SHOULD-NOT-ECHO', files: [{ name: 'big.bin', type: 'application/octet-stream', content: 8 * 1024 * 1024 }] });
      expect((await response).status()).toBe(507);
      await expect(page.getByRole('alert')).toContainText('nothing was saved');
      expect(await page.content()).not.toContain('MARKER-SHOULD-NOT-ECHO');
    } finally {
      await cdp.send('Storage.overrideQuotaForOrigin', { origin });
    }
    await page.goto('/');
    expect(await readDrafts(page)).toEqual([]);
  });
});

test.describe('T01 spike 3: no worker', () => {
  test.use({ serviceWorkers: 'block' });

  test('a share POST that reaches the host gets a controlled static page, saves nothing and echoes nothing', async ({ page }) => {
    await page.goto('/');
    const response = page.waitForResponse((r) => r.url().endsWith('/share-target'));
    await submitShare(page, { title: 'MARKER-SHOULD-NOT-ECHO', text: '<b>x</b>' });
    const result = await response;
    expect(result.status()).toBe(409);
    expect(result.headers()['content-type']).toContain('text/html');
    expect(result.headers()['cache-control']).toBe('no-store');
    expect(result.headers()['content-security-policy']).toContain("script-src 'self'");
    const body = await result.text();
    expect(body).toContain('Nothing was saved');
    expect(body).not.toContain('MARKER-SHOULD-NOT-ECHO');
    await expect(page.getByRole('alert')).toContainText('could not receive');
  });
});
