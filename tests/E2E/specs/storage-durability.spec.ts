import { chromium, expect, test, type Page } from '@playwright/test';
import { mkdtempSync, rmSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { loadDexie } from '../support/dexie';

/**
 * T01 spike 4: what IndexedDB (through Dexie, the library the app uses) actually guarantees for the offline queue.
 * Dexie is injected into the page, so these tests run with bypassCSP; the app's own CSP is covered by the share-target specs.
 */
test.use({ bypassCSP: true });

interface Row {
  id: string;
  blobs: Blob[];
  size: number;
}

/** Defines the same shape as the app's queue records: metadata plus Blobs in one row. */
async function openQueue(page: Page): Promise<void> {
  await page.evaluate(() => {
    const Dexie = (globalThis as unknown as { Dexie: new (name: string) => { version(n: number): { stores(s: Record<string, string>): void }; table(name: string): unknown } }).Dexie;
    const db = new Dexie('spike4-queue');
    db.version(1).stores({ queue: 'id' });
    (globalThis as unknown as { __db: unknown }).__db = db;
  });
}

type Table = {
  add(row: Row): Promise<string>;
  get(id: string): Promise<Row | undefined>;
  count(): Promise<number>;
  clear(): Promise<void>;
};
declare const __db: { table(name: string): Table; transaction(mode: 'rw', table: Table, fn: () => Promise<unknown>): Promise<unknown>; delete(): Promise<void>; close(): void };

test.describe('T01 spike 4: IndexedDB durability for the offline queue', () => {
  test('a maximum-size file survives a round trip byte for byte and survives a reload', async ({ page }) => {
    await page.goto('/health/live');
    await loadDexie(page);
    await openQueue(page);
    const written = await page.evaluate(async () => {
      const bytes = new Uint8Array(25 * 1024 * 1024);
      for (let i = 0; i < bytes.length; i += 4099) {
        bytes[i] = i % 251;
      }
      const digest = [...new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))].map((b) => b.toString(16).padStart(2, '0')).join('');
      await __db.table('queue').add({ id: 'big', blobs: [new Blob([bytes])], size: bytes.length });
      return digest;
    });

    await page.reload();
    await loadDexie(page);
    await openQueue(page);
    const read = await page.evaluate(async () => {
      const row = await __db.table('queue').get('big');
      const blob = row?.blobs[0];
      if (!blob) {
        throw new Error('blob missing');
      }
      const bytes = new Uint8Array(await blob.arrayBuffer());
      const digest = [...new Uint8Array(await crypto.subtle.digest('SHA-256', bytes))].map((b) => b.toString(16).padStart(2, '0')).join('');
      return { digest, length: bytes.length };
    });
    expect(read.length).toBe(25 * 1024 * 1024);
    expect(read.digest).toBe(written);
    await page.evaluate(() => __db.delete());
  });

  test('data written in one browser process is there after the browser is closed and started again', async ({ baseURL }) => {
    const userDataDir = mkdtempSync(join(tmpdir(), 'capturehub-e2e-profile-'));
    try {
      for (const phase of ['write', 'read'] as const) {
        const context = await chromium.launchPersistentContext(userDataDir, { bypassCSP: true, baseURL: baseURL ?? '' });
        try {
          const page = await context.newPage();
          await page.goto('/health/live');
          await loadDexie(page);
          await openQueue(page);
          if (phase === 'write') {
            await page.evaluate(() => __db.table('queue').add({ id: 'survivor', blobs: [new Blob(['still here'])], size: 10 }));
          } else {
            const text = await page.evaluate(async () => (await __db.table('queue').get('survivor'))?.blobs[0]?.text() ?? 'MISSING');
            expect(text).toBe('still here');
          }
        } finally {
          await context.close();
        }
      }
    } finally {
      rmSync(userDataDir, { recursive: true, force: true });
    }
  });

  test('a write that exceeds the quota fails as a whole and leaves earlier entries intact', async ({ page }) => {
    await page.goto('/health/live');
    const cdp = await page.context().newCDPSession(page);
    const origin = new URL(page.url()).origin;
    // Chromium applies an overridden quota only to a database that was not open before the override, so the
    // override comes first and the queue database is created afterwards.
    await cdp.send('Storage.overrideQuotaForOrigin', { origin, quotaSize: 1024 * 1024 });
    try {
      await loadDexie(page);
      await openQueue(page);
      await page.evaluate(() => __db.table('queue').add({ id: 'keep', blobs: [new Blob(['keep me'])], size: 7 }));

      const failure = await page.evaluate(async () => {
        try {
          await __db.transaction('rw', __db.table('queue'), async () => {
            await __db.table('queue').add({ id: 'fits', blobs: [new Blob(['small'])], size: 5 });
            await __db.table('queue').add({ id: 'too-big', blobs: [new Blob([new Uint8Array(8 * 1024 * 1024)])], size: 8 * 1024 * 1024 });
          });
          return { name: 'no error', inner: 'none' };
        } catch (error) {
          const e = error as { name?: string; inner?: { name?: string } };
          return { name: e.name ?? 'unknown', inner: e.inner?.name ?? 'none' };
        }
      });
      // Dexie surfaces a quota failure at commit as an AbortError wrapping the DOMException. Code that only checks
      // error.name === 'QuotaExceededError' misses it; src/web/src/storage/errors.ts handles both shapes.
      expect(failure).toEqual({ name: 'AbortError', inner: 'QuotaExceededError' });

      // The whole transaction rolled back (including the entry that would have fitted) and the earlier commit is untouched.
      const after = await page.evaluate(async () => ({
        count: await __db.table('queue').count(),
        kept: await (await __db.table('queue').get('keep'))?.blobs[0]?.text(),
        fits: (await __db.table('queue').get('fits')) !== undefined,
        tooBig: (await __db.table('queue').get('too-big')) !== undefined,
      }));
      expect(after).toEqual({ count: 1, kept: 'keep me', fits: false, tooBig: false });
      await page.evaluate(() => __db.delete());
    } finally {
      await cdp.send('Storage.overrideQuotaForOrigin', { origin });
    }
  });

  test('persistent storage and quota are reported by the browser; the app must never assume them', async ({ page }) => {
    await page.goto('/health/live');
    const report = await page.evaluate(async () => {
      const estimate = await navigator.storage.estimate();
      return {
        persistedBefore: await navigator.storage.persisted(),
        persistGranted: await navigator.storage.persist(),
        quotaMiB: Math.round((estimate.quota ?? 0) / 1024 / 1024),
      };
    });
    console.log(`SPIKE4 storage report (headless Chromium, localhost): ${JSON.stringify(report)}`);
    expect(typeof report.persistedBefore).toBe('boolean');
    expect(typeof report.persistGranted).toBe('boolean');
    // The queue cap is 100 MiB (spec 07). Real quota must be checked before accepting that much, at runtime.
    expect(report.quotaMiB).toBeGreaterThan(0);
  });
});
