import { expect, test as base, type BrowserContext, type Page } from '@playwright/test';

/**
 * TAG-001 / TAG-002 in a real browser against the real host, real PostgreSQL and a production web build: building and
 * editing a tag tree, tagging notes, filtering with and without child tags, deleting a tag that has children and notes,
 * and a second owner who must not see or reach any of it.
 */
const owner = process.env['E2E_OWNER'] ?? '';
const otherOwner = process.env['E2E_OWNER_3'] ?? '';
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

async function login(page: Page, username: string) {
  await page.goto('/login');
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  await page.getByRole('button', { name: 'Sign in' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Inbox' })).toBeVisible();
}

test.beforeAll(async ({ browser, baseURL }) => {
  if (!owner || !otherOwner || !password) throw new Error('Run through tests/E2E/run.sh: it creates the owners and exports their credentials.');
  const context = await browser.newContext({ baseURL: baseURL ?? '' });
  await login(await context.newPage(), owner);
  signedInState = await context.storageState();
  await context.close();
});

test.describe.configure({ mode: 'serial' });

const home = `home-${run}`;
const repairs = `repairs-${run}`;
const roof = `roof-${run}`;
const notes = { gutter: `gutter ${run}`, kitchen: `kitchen ${run}`, chimney: `chimney ${run}` };

async function createTag(page: Page, name: string, parent?: string) {
  const form = page.getByRole('region', { name: 'New tag' });
  await form.getByLabel('Name').fill(name);
  await form.getByLabel('Parent tag').selectOption(parent === undefined ? { label: 'None (top level)' } : { label: parent });
  await form.getByRole('button', { name: 'Create tag' }).click();
  await expect(page.getByRole('status').filter({ hasText: `Tag “${name}” created.` })).toBeVisible();
}

const tagRow = (page: Page, name: string) => page.getByRole('list', { name: 'Tags' }).getByRole('listitem').filter({ hasText: name });

async function createNote(page: Page, title: string, tagName: string) {
  await page.goto('/notes/new');
  await page.getByLabel('Title (optional)').fill(title);
  await page.getByLabel('Note text').fill(`about ${title}`);
  await page.getByRole('group', { name: 'Tags' }).getByRole('checkbox', { name: new RegExp(`^${tagName}`) }).check();
  await page.getByRole('button', { name: 'Create note' }).click();
  await expect(page.getByRole('heading', { level: 1, name: title })).toBeVisible();
}

/** The note cards only: a card holds its own list of tags, whose items must not be counted as notes. */
const shownNotes = (page: Page) => page.getByRole('list', { name: 'Inbox notes' }).locator(':scope > li');

test('TAG-001-A: build a tree three levels deep, then rename and move a tag; the list shows each level as text', async ({ page }) => {
  await page.goto('/tags');
  await expect(page.getByRole('heading', { level: 1, name: 'Tags' })).toBeVisible();

  await createTag(page, home);
  await createTag(page, repairs, home);
  await createTag(page, `attic-${run}`); // created in the wrong place on purpose

  const fixup = tagRow(page, `attic-${run}`);
  await fixup.getByRole('button', { name: `Edit attic-${run}` }).click();
  const form = page.getByRole('form', { name: `Edit attic-${run}` });
  await form.getByLabel('Name').fill(roof);
  await form.getByLabel('Parent tag').selectOption({ label: `${home} / ${repairs}` });
  await form.getByLabel('Color').fill('#00aa55');
  await form.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByRole('status').filter({ hasText: `Tag “${roof}” saved.` })).toBeVisible();

  await expect(tagRow(page, home)).toContainText('level 1');
  await expect(tagRow(page, repairs)).toContainText('level 2');
  await expect(tagRow(page, roof)).toContainText('level 3');
  const names = await page.getByRole('list', { name: 'Tags' }).getByRole('listitem').allTextContents();
  const order = [home, repairs, roof].map((name) => names.findIndex((text) => text.startsWith(name)));
  expect(order).toEqual([...order].sort((a, b) => a - b)); // parents come before their children
  expect(order.every((index) => index >= 0)).toBe(true);

  const stored = (await (await page.request.get('/api/v1/tags?limit=100')).json()) as { items: { name: string; color: string }[] };
  expect(stored.items.find((tag) => tag.name === roof)?.color).toBe('#00aa55');

  // A tag cannot become its own descendant: the parent choices for `home` leave out `home` and everything below it.
  await tagRow(page, home).getByRole('button', { name: `Edit ${home}` }).click();
  const homeForm = page.getByRole('form', { name: `Edit ${home}` });
  const options = await homeForm.getByLabel('Parent tag').locator('option').allTextContents();
  expect(options.some((text) => text.includes(home))).toBe(false);
  await homeForm.getByRole('button', { name: 'Cancel' }).click();
});

test('a duplicate sibling name is refused with a reason, and nothing is created', async ({ page }) => {
  await page.goto('/tags');
  const form = page.getByRole('region', { name: 'New tag' });
  await form.getByLabel('Name').fill(home.toUpperCase());
  await form.getByRole('button', { name: 'Create tag' }).click();

  await expect(page.getByRole('status').filter({ hasText: 'A tag with this name already exists in that place.' })).toBeVisible();
  await expect(tagRow(page, home)).toHaveCount(1);
});

test('TAG-002: tag notes from the editor, then filter the inbox by tag, with and without the child tags', async ({ page }) => {
  await createNote(page, notes.gutter, repairs);
  await createNote(page, notes.kitchen, home);
  await createNote(page, notes.chimney, roof);

  await page.goto('/inbox');
  await expect(page.getByRole('link', { name: notes.gutter })).toBeVisible();
  await expect(page.getByRole('listitem').filter({ hasText: notes.gutter }).getByRole('list', { name: 'Tags' })).toContainText(repairs);

  await page.getByText('Filter by tag', { exact: false }).first().click();
  const filter = page.locator('details.tag-filter');
  await filter.getByRole('checkbox', { name: home, exact: true }).check();
  await expect(shownNotes(page)).toHaveCount(1);
  await expect(shownNotes(page).first()).toContainText(notes.kitchen);

  await filter.getByRole('checkbox', { name: 'Also count the tags below each selected tag' }).check();
  await expect(shownNotes(page)).toHaveCount(3);
  await expect(page).toHaveURL(/children=1/);

  await filter.getByRole('checkbox', { name: 'Also count the tags below each selected tag' }).uncheck();
  await filter.getByRole('checkbox', { name: home, exact: true }).uncheck();
  await filter.getByRole('checkbox', { name: repairs, exact: true }).check();
  await filter.getByRole('checkbox', { name: roof, exact: true }).check();
  await expect(page.getByText('No notes match this filter.')).toBeVisible(); // all of them: no note carries both

  await filter.getByRole('radio', { name: 'Notes with any of them' }).check();
  await expect(shownNotes(page)).toHaveCount(2);
  await expect(shownNotes(page).filter({ hasText: notes.gutter })).toHaveCount(1);
  await expect(shownNotes(page).filter({ hasText: notes.chimney })).toHaveCount(1);

  await page.reload(); // the filter lives in the address
  await expect(shownNotes(page)).toHaveCount(2);
  await expect(page.getByText('Filter by tag (2 selected)')).toBeVisible();

  await page.getByRole('button', { name: 'Clear filter' }).click();
  await expect(page.getByRole('link', { name: notes.kitchen })).toBeVisible();
  await expect(page).not.toHaveURL(/tag=/);
});

test('at 360 px the tags page, the open filter and the editor’s tag list need no sideways scrolling', async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 740 });
  const overflow = () => page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

  await page.goto('/tags');
  await expect(tagRow(page, roof)).toContainText('level 3');
  expect(await overflow()).toBeLessThanOrEqual(0);

  await page.goto('/inbox');
  await page.getByText('Filter by tag').first().click();
  await expect(page.locator('details.tag-filter').getByRole('checkbox', { name: roof, exact: true })).toBeVisible();
  expect(await overflow()).toBeLessThanOrEqual(0);

  await page.goto('/notes/new');
  await expect(page.getByRole('group', { name: 'Tags' }).getByRole('checkbox', { name: new RegExp(`^${roof}`) })).toBeVisible();
  expect(await overflow()).toBeLessThanOrEqual(0);
});

test('TAG-001-C: deleting a tag removes it from its notes and moves its child tags up one level', async ({ page }) => {
  const stored = (await (await page.request.get('/api/v1/tags?limit=100')).json()) as { items: { id: string; name: string }[] };
  const repairsId = stored.items.find((tag) => tag.name === repairs)?.id ?? '';
  expect(repairsId).not.toBe('');

  await page.goto('/tags');
  await tagRow(page, repairs).getByRole('button', { name: new RegExp(`^Delete ${repairs}`) }).click(); // the trailing ellipsis is spaced differently by each engine
  const dialog = page.getByRole('alertdialog');
  await expect(dialog).toContainText('It is removed from every note that has it.');
  await expect(dialog.getByRole('button', { name: 'Cancel' })).toBeFocused();
  await dialog.getByRole('button', { name: 'Delete tag' }).click();

  await expect(page.getByRole('status').filter({ hasText: `Tag “${repairs}” deleted.` })).toBeVisible();
  await expect(tagRow(page, repairs)).toHaveCount(0);
  await expect(tagRow(page, roof)).toContainText('level 2'); // it moved up under `home`

  // The note that carried only the deleted tag now has none; the note under the moved tag keeps its tag.
  await page.goto('/inbox');
  await expect(shownNotes(page).filter({ hasText: notes.gutter }).getByRole('list', { name: 'Tags' })).toHaveCount(0);
  await expect(shownNotes(page).filter({ hasText: notes.chimney }).getByRole('list', { name: 'Tags' })).toContainText(roof);

  // A saved link to a filter on the deleted tag says so and clears.
  await page.goto(`/inbox?tag=${repairsId}`);
  await expect(page.getByRole('alert')).toContainText('one of the tags no longer exists');
  await page.getByRole('alert').getByRole('button', { name: 'Clear filter' }).click();
  await expect(page.getByRole('link', { name: notes.kitchen })).toBeVisible();
});

test('TAG-002-C: another owner sees none of these tags, and cannot filter by or change one by its id', async ({ page, browser, baseURL }) => {
  const stored = (await (await page.request.get('/api/v1/tags?limit=100')).json()) as { items: { id: string; name: string }[] };
  const homeId = stored.items.find((tag) => tag.name === home)?.id ?? '';
  expect(homeId).not.toBe('');

  const context = await browser.newContext({ baseURL: baseURL ?? '' });
  const other = await context.newPage();
  await login(other, otherOwner);

  await other.goto('/tags');
  await expect(other.getByText('You have no tags yet. Create one above.')).toBeVisible();
  expect(((await (await other.request.get('/api/v1/tags?limit=100')).json()) as { items: unknown[] }).items).toEqual([]);

  await other.goto(`/inbox?tag=${homeId}`); // the other owner's tag id behaves exactly like a deleted one
  await expect(other.getByRole('alert')).toContainText('one of the tags no longer exists');

  expect((await other.request.get(`/api/v1/tags/${homeId}`)).status()).toBe(405); // there is no such read operation
  const patch = await other.request.patch(`/api/v1/tags/${homeId}`, { data: { name: 'hijacked' }, headers: { 'If-Match': '"1"' } });
  expect([403, 404]).toContain(patch.status()); // refused before any lookup (no CSRF token) or not found; never applied
  const mine = (await (await page.request.get('/api/v1/tags?limit=100')).json()) as { items: { id: string; name: string }[] };
  expect(mine.items.find((tag) => tag.id === homeId)?.name).toBe(home);
  await context.close();
});
