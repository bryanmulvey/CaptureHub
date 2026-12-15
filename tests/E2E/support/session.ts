import { expect, test as base, type Browser, type BrowserContext } from '@playwright/test';

/**
 * Signing in for the specs that are not about signing in.
 *
 * The login endpoint is rate limited per address on purpose (10 a minute, and the throttle stays switched on while the suite
 * runs), so the suite signs each user in once, however many spec files use it, and shares the result as a cookie jar. The
 * cache lives in the worker (there is one), so a user signs in at most once per run; a spec file that needs the signed-in
 * owner imports `test` from here and gets a context that already holds the session.
 */
export const owner = process.env['E2E_OWNER'] ?? '';
export const password = process.env['E2E_OWNER_PASSWORD'] ?? '';

type StorageState = Awaited<ReturnType<BrowserContext['storageState']>>;
const states = new Map<string, Promise<StorageState>>();

/** The cookie jar of `username` after one real sign-in through the login form. */
export function signedInState(browser: Browser, baseURL: string | undefined, username: string): Promise<StorageState> {
  if (!username || !password) throw new Error('Run through tests/E2E/run.sh: it creates the owners and exports their credentials.');
  let state = states.get(username);
  if (!state) {
    state = (async () => {
      const context = await browser.newContext({ baseURL: baseURL ?? '' });
      try {
        const page = await context.newPage();
        await page.goto('/login');
        await page.getByLabel('Username').fill(username);
        await page.getByLabel('Password').fill(password);
        await page.getByRole('button', { name: 'Sign in' }).click();
        await expect(page.getByRole('heading', { level: 1, name: 'Inbox' })).toBeVisible();
        return await context.storageState();
      } finally {
        await context.close();
      }
    })();
    states.set(username, state);
  }
  return state;
}

/** Playwright's `test`, with every context already signed in as the main owner. */
export const test = base.extend({
  context: async ({ browser, baseURL }, use) => {
    const context = await browser.newContext({ baseURL: baseURL ?? '', storageState: await signedInState(browser, baseURL, owner) });
    await use(context);
    await context.close();
  },
});

export { expect };
