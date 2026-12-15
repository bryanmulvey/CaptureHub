import { expect, test as base, type BrowserContext, type Page } from '@playwright/test';

/**
 * NTE-001 in a real browser against the real host, real PostgreSQL and a production web build:
 * writing, editing, lifecycle, version conflicts, and what the Markdown preview will and will not do.
 */
const owner = process.env['E2E_OWNER'] ?? '';
const password = process.env['E2E_OWNER_PASSWORD'] ?? '';
const run = Date.now().toString(36); // notes persist between runs of the suite in one database; titles stay unique

type StorageState = Awaited<ReturnType<BrowserContext['storageState']>>;
let signedInState: StorageState | undefined;

/**
 * One real sign-in for the whole file, shared as a cookie jar. The login endpoint is rate limited per address on purpose,
 * so the suite does not hammer it, and the throttle stays switched on while it runs.
 */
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

/** Opens the app as the signed-in owner. */
async function signIn(page: Page) {
  await page.goto('/inbox');
  await expect(page.getByRole('heading', { level: 1, name: 'Inbox' })).toBeVisible();
}

async function createNote(page: Page, title: string, body: string) {
  await page.getByRole('link', { name: 'New note' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'New note' })).toBeVisible();
  await page.getByLabel('Title (optional)').fill(title);
  await page.getByLabel('Note text').fill(body);
  await page.getByRole('button', { name: 'Create note' }).click();
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
  await expect(page).toHaveURL(/\/notes\/[0-9a-f-]{36}$/);
  return new URL(page.url()).pathname.split('/').pop() ?? '';
}

test.describe.configure({ mode: 'serial' });

test('NTE-001-C: a note full of script and a javascript: link is stored as typed, and the preview runs nothing', async ({ page }) => {
  const dialogs: string[] = [];
  page.on('dialog', (dialog) => {
    dialogs.push(dialog.message());
    void dialog.dismiss();
  });
  await signIn(page);
  const title = `hostile ${run}`;
  const body = [
    '<script>window.__pwned = true; alert("xss")</script>',
    '',
    '<img src=x onerror="window.__pwned = true; alert(1)">',
    '',
    '[click me](javascript:alert(1)) [data](data:text/html,<script>alert(2)</script>) [fine](https://example.com/page)',
    '',
    '![tracking pixel](https://attacker.invalid/pixel.png)',
    '',
    '**bold** and `code`',
  ].join('\n');
  const id = await createNote(page, title, body);

  await page.getByRole('button', { name: 'Preview' }).click();
  const preview = page.getByRole('region', { name: 'Preview of the note' });
  await expect(preview.locator('strong')).toHaveText('bold');
  await expect(preview.locator('script')).toHaveCount(0);
  await expect(preview.locator('img')).toHaveCount(0); // remote images are never loaded
  await expect(preview).toContainText('<script>window.__pwned = true'); // raw HTML is shown as text, not run
  await expect(preview.getByRole('link', { name: 'fine' })).toHaveAttribute('href', 'https://example.com/page');
  await expect(preview.getByRole('link', { name: 'fine' })).toHaveAttribute('rel', /noopener/);
  await expect(preview.getByRole('link', { name: 'click me' })).toHaveCount(0); // not a link at all
  await expect(preview.getByRole('link', { name: 'data' })).toHaveCount(0);
  await expect(preview).toContainText('click me');
  await expect(preview).toContainText('link blocked');
  expect(await preview.locator('a[href^="javascript:" i], a[href^="data:" i]').count()).toBe(0);
  expect(await page.evaluate(() => (window as unknown as Record<string, unknown>)['__pwned'])).toBeUndefined();
  expect(dialogs).toEqual([]);

  // The same holds after a full reload, and the stored text is byte-for-byte what was typed (the server does not "clean" it).
  await page.reload();
  await page.getByRole('button', { name: 'Preview' }).click();
  await expect(page.getByRole('region', { name: 'Preview of the note' }).locator('script')).toHaveCount(0);
  expect(await page.evaluate(() => (window as unknown as Record<string, unknown>)['__pwned'])).toBeUndefined();
  expect(dialogs).toEqual([]);
  const stored = await page.request.get(`/api/v1/notes/${id}`);
  expect(((await stored.json()) as { body: string }).body).toBe(body);

  // The list shows the note as inert text.
  await page.getByRole('link', { name: 'Inbox', exact: true }).click();
  await expect(page.getByRole('link', { name: title })).toBeVisible();
  expect(dialogs).toEqual([]);
});

test('create, edit with the keyboard, reload and find it again; the owner never appears in the request', async ({ page }) => {
  const requests: string[] = [];
  page.on('request', (request) => {
    if (request.url().includes('/api/v1/notes')) requests.push(`${request.method()} ${request.url()} ${request.postData() ?? ''}`);
  });
  await signIn(page);
  const title = `grocery ${run}`;
  await createNote(page, title, 'milk');

  await page.getByLabel('Note text').fill('milk and eggs');
  await page.keyboard.press('Control+Enter');
  await expect(page.getByRole('status').filter({ hasText: 'Saved.' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save changes' })).toBeDisabled();

  await page.reload();
  await expect(page.getByLabel('Note text')).toHaveValue('milk and eggs');
  await page.getByRole('link', { name: 'Back to the list' }).click();
  await expect(page.getByRole('link', { name: title })).toBeVisible();
  await expect(page.getByRole('list', { name: 'Inbox notes' }).getByText('milk and eggs').first()).toBeVisible();

  expect(requests.some((line) => line.startsWith('POST') && line.includes('Idempotency-Key'))).toBe(false); // headers are not in the URL or body
  expect(requests.join('\n').toLowerCase()).not.toContain('owner');
});

test('two tabs save the same note: the second sees both versions, and keeping its own is a deliberate choice', async ({ page, context }) => {
  await signIn(page);
  const title = `shared ${run}`;
  const id = await createNote(page, title, 'start');

  const other = await context.newPage(); // the same owner on another device, sharing the session cookie
  await other.goto(`/notes/${id}`);
  await expect(other.getByLabel('Note text')).toHaveValue('start');

  await page.getByLabel('Note text').fill('first tab edit');
  await page.getByRole('button', { name: 'Save changes' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Saved.' })).toBeVisible();

  await other.getByLabel('Note text').fill('second tab edit');
  await other.getByRole('button', { name: 'Save changes' }).click();
  const conflict = other.getByRole('group', { name: 'Someone saved a different version' });
  await expect(conflict).toBeVisible();
  await expect(conflict.getByLabel('Saved version text')).toHaveText('first tab edit');
  await expect(conflict.getByLabel('Your version text')).toHaveText('second tab edit');
  expect(((await (await page.request.get(`/api/v1/notes/${id}`)).json()) as { body: string }).body).toBe('first tab edit'); // nothing was overwritten

  await conflict.getByRole('button', { name: 'Keep my version' }).click();
  await expect(other.getByRole('status').filter({ hasText: 'Saved your version over the other change.' })).toBeVisible();
  expect(((await (await page.request.get(`/api/v1/notes/${id}`)).json()) as { body: string }).body).toBe('second tab edit');
  await other.close();
});

test('archive, restore, trash and permanent delete, with a confirmation that defaults to Cancel', async ({ page }) => {
  await signIn(page);
  const title = `lifecycle ${run}`;
  const id = await createNote(page, title, 'to be tidied');

  await page.getByRole('button', { name: 'Pin' }).click();
  await expect(page.getByRole('button', { name: 'Unpin' })).toHaveAttribute('aria-pressed', 'true');

  await page.getByRole('button', { name: 'Archive' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Note archived.' })).toBeVisible();
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Archive' }).click();
  await expect(page.getByRole('link', { name: title })).toBeVisible();
  await page.getByRole('button', { name: 'Restore' }).first().click();
  await expect(page.getByRole('status').filter({ hasText: 'Note restored to your inbox.' })).toBeVisible();

  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Inbox' }).click();
  await page.getByRole('link', { name: title }).click();
  await expect(page.getByRole('button', { name: 'Pin' })).toHaveAttribute('aria-pressed', 'false'); // archiving unpinned it
  await page.getByRole('button', { name: 'Move to trash' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Note moved to the trash.' })).toBeVisible();

  await expect(page.getByLabel('Note text')).toHaveAttribute('readonly', ''); // trashed notes cannot be edited
  await page.getByRole('button', { name: 'Delete permanently…' }).click();
  const dialog = page.getByRole('alertdialog', { name: 'Delete this note permanently?' });
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await page.keyboard.press('Escape');
  await expect(dialog).toHaveCount(0);
  expect((await page.request.get(`/api/v1/notes/${id}`)).status()).toBe(200); // cancelling deleted nothing

  await page.getByRole('button', { name: 'Delete permanently…' }).click();
  await dialog.getByRole('button', { name: 'Delete permanently' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Trash' })).toBeVisible();
  expect((await page.request.get(`/api/v1/notes/${id}`)).status()).toBe(404);
});

test('an unknown note, and leaving an edited note, are handled', async ({ page }) => {
  await signIn(page);
  await page.goto('/notes/00000000-0000-4000-8000-000000000000');
  await expect(page.getByRole('heading', { name: 'Note not found' })).toBeVisible();

  await page.goto('/inbox');
  await page.getByRole('link', { name: 'New note' }).click();
  await page.getByLabel('Note text').fill('half written');
  await page.getByRole('navigation', { name: 'Main' }).getByRole('link', { name: 'Archive' }).click();
  const prompt = page.getByRole('alertdialog', { name: 'Leave without saving?' });
  await expect(prompt).toBeVisible();
  await prompt.getByRole('button', { name: 'Keep editing' }).click();
  await expect(page.getByLabel('Note text')).toHaveValue('half written');
});
