import { expect, test as base, type BrowserContext, type Page } from '@playwright/test';

/**
 * CAP-001 / CAP-002 in a real browser against the real host, real PostgreSQL and a production web build: capturing text with
 * hashtags and #pin, a refused blank capture, and a lost response that is retried without saving the note twice.
 * (CAP-002 is validated at T12, when the reminder part of the grammar exists; its tag and pin cases run here.)
 */
const owner = process.env['E2E_OWNER'] ?? '';
const password = process.env['E2E_OWNER_PASSWORD'] ?? '';
const run = Date.now().toString(36);

type StorageState = Awaited<ReturnType<BrowserContext['storageState']>>;
let signedInState: StorageState | undefined;

/** One real sign-in for the whole file, shared as a cookie jar (the login endpoint is rate limited on purpose). */
const test = base.extend({
  context: async ({ browser, baseURL }, use) => {
    const context = await browser.newContext({ baseURL: baseURL ?? '', ...(signedInState ? { storageState: signedInState } : {}) });
    await use(context);
    await context.close();
  },
});

test.beforeAll(async ({ browser, baseURL }) => {
  if (!owner || !password) throw new Error('Run through tests/E2E/run.sh: it creates the owners and exports their credentials.');
  const context = await browser.newContext({ baseURL: baseURL ?? '' });
  const page = await context.newPage();
  await page.goto('/login');
  await page.getByLabel('Username').fill(owner);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Inbox' })).toBeVisible();
  signedInState = await context.storageState();
  await context.close();
});

test.describe.configure({ mode: 'serial' });

const shop = `shop${run}`;
const text = (page: Page) => page.getByLabel('Text', { exact: true });
const captureButton = (page: Page) => page.getByRole('button', { name: 'Capture', exact: true });
const status = (page: Page) => page.getByRole('status').filter({ hasText: 'Captured.' });

test('CAP-001-A: capture text with a hashtag; the note keeps the original text, the tag is created at the top level, and a later #pin is only text', async ({ page }) => {
  await page.goto('/capture');
  await expect(page.getByRole('heading', { level: 1, name: 'Capture' })).toBeVisible();

  await text(page).fill(`Buy batteries #${shop} and #pin example`);
  await captureButton(page).click();

  await expect(status(page)).toBeVisible();
  await expect(text(page)).toHaveValue(''); // ready for the next one
  await expect(text(page)).toBeFocused();

  await status(page).getByRole('link', { name: 'Open the note' }).click();
  await expect(page.getByLabel('Note text')).toHaveValue('Buy batteries and #pin example'); // the applied hashtag left the body
  await expect(page.getByRole('group', { name: 'Tags' }).getByRole('checkbox', { name: new RegExp(`^${shop}`) })).toBeChecked();
  await expect(page.getByRole('button', { name: 'Unpin' })).toHaveCount(0); // #pin is not first, so it pins nothing

  const stored = (await (await page.request.get('/api/v1/tags?limit=100')).json()) as { items: { name: string; parentId: string | null }[] };
  const created = stored.items.filter((tag) => tag.name === shop);
  expect(created).toHaveLength(1);
  expect(created[0]?.parentId).toBeNull(); // a hashtag names a top-level tag
  expect(stored.items.some((tag) => tag.name === 'pin')).toBe(false); // the command never becomes a tag
});

test('CAP-002-A: #pin as the first word pins the note and is removed', async ({ page }) => {
  await page.goto('/capture');
  await text(page).fill(`#pin pinned capture ${run}`);
  await captureButton(page).click();
  await status(page).getByRole('link', { name: 'Open the note' }).click();

  await expect(page.getByLabel('Note text')).toHaveValue(`pinned capture ${run}`);
  await expect(page.getByRole('button', { name: 'Unpin' })).toBeVisible();
});

test('CAP-001-B: a blank capture is refused next to the field and nothing is saved', async ({ page }) => {
  await page.goto('/capture');
  await text(page).fill('   ');
  await captureButton(page).click();

  await expect(page.getByRole('status').filter({ hasText: 'Could not save the capture: check the fields marked below.' })).toBeVisible();
  await expect(text(page)).toHaveAttribute('aria-invalid', 'true');
  await expect(text(page)).toHaveAccessibleDescription('Enter some text, a title or a link.');
  await expect(text(page)).toHaveValue('   '); // what was typed is kept
  await expect(status(page)).toHaveCount(0);
});

test('CAP-001-C/D: a response lost on the way is retried with the same mutation ID and the note is saved once', async ({ page }) => {
  const title = `lost-reply-${run}`;
  await page.goto('/capture');
  let attempts = 0;
  const ids: string[] = [];
  await page.route('**/api/v1/capture', async (route) => {
    attempts++;
    ids.push((route.request().postDataJSON() as { clientMutationId: string }).clientMutationId);
    if (attempts === 1) {
      await route.fetch(); // the server gets the request and commits it ...
      await route.abort('failed'); // ... but the browser never sees the answer
    } else {
      await route.continue();
    }
  });

  await page.getByLabel('Title (optional)').fill(title);
  await text(page).fill('written once');
  await captureButton(page).click();
  await expect(page.getByRole('status').filter({ hasText: 'Could not save the capture. Check your connection and try again; nothing is saved twice.' })).toBeVisible();
  await expect(text(page)).toHaveValue('written once'); // nothing typed is lost

  await captureButton(page).click();
  await expect(status(page)).toBeVisible();
  expect(attempts).toBe(2);
  expect(ids[1]).toBe(ids[0]); // the same durable identity, so the server answers with the first result

  await page.goto('/inbox');
  await expect(page.getByRole('list', { name: 'Inbox notes' }).locator(':scope > li').filter({ hasText: title })).toHaveCount(1);
});

test('at 360 px the capture page needs no sideways scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 740 });
  await page.goto('/capture');
  await expect(page.getByRole('heading', { level: 1, name: 'Capture' })).toBeVisible();
  await expect(page.getByRole('group', { name: 'Tags' })).toBeVisible();

  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);
  expect(overflow).toBeLessThanOrEqual(0);
});
