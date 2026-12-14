import { resolve } from 'node:path';
import type { Page } from '@playwright/test';

/** The one Dexie build the app bundles, loaded into the page so the test exercises the same library version. */
export const dexieScript = resolve(import.meta.dirname, '../../../src/web/node_modules/dexie/dist/dexie.min.js');

export async function loadDexie(page: Page): Promise<void> {
  await page.addScriptTag({ path: dexieScript });
}
