import { expect, test, type Page } from '@playwright/test';

/** SEC-001 in a real browser against the real host: login UI, cookie flags, logout, password change. */
const owner = process.env['E2E_OWNER'] ?? '';
const owner2 = process.env['E2E_OWNER_2'] ?? '';
const password = process.env['E2E_OWNER_PASSWORD'] ?? '';

test.beforeAll(() => {
  if (!owner || !owner2 || !password) {
    throw new Error('Run through tests/E2E/run.sh: it creates the owners and exports their credentials.');
  }
});

async function signIn(page: Page, username: string, secret: string) {
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(secret);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

test('a signed-out visitor is sent to the login page, and a wrong password gives one generic error', async ({ page }) => {
  await page.goto('/');
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByRole('heading', { level: 1, name: 'Sign in to Capture Hub' })).toBeVisible();

  await signIn(page, owner, 'definitely not the password');

  await expect(page.getByRole('alert').filter({ hasText: 'The username or password is not correct.' })).toBeVisible();
  await expect(page).toHaveURL(/\/login$/);
  await expect(page.getByLabel('Password')).toHaveValue('');
  expect((await page.context().cookies()).find((c) => c.name === '__Host-capturehub')).toBeUndefined(); // no session was created
});

test('keyboard-only sign in sets an HttpOnly Secure SameSite=Lax cookie, survives reload, and sign out ends it', async ({ page, request }) => {
  await page.goto('/login');
  await expect(page.getByLabel('Username')).toBeFocused(); // autofocus
  await page.keyboard.type(owner);
  await page.keyboard.press('Tab');
  await page.keyboard.type(password);
  await page.keyboard.press('Enter');

  await expect(page.getByRole('heading', { level: 1, name: 'Capture Hub', exact: true })).toBeVisible();
  await expect(page.getByRole('navigation', { name: 'Account' })).toContainText(owner);

  const session = (await page.context().cookies()).find((c) => c.name === '__Host-capturehub');
  expect(session).toMatchObject({ httpOnly: true, secure: true, sameSite: 'Lax', path: '/' });
  expect(session?.domain).toBe('localhost');
  // Page scripts cannot read the session, and nothing sensitive is stored in browser storage.
  expect(await page.evaluate(() => document.cookie)).not.toContain('__Host-capturehub=');
  const storage = await page.evaluate(() => JSON.stringify({ local: { ...localStorage }, session: { ...sessionStorage } }));
  expect(storage).toBe('{"local":{},"session":{}}');

  await page.reload();
  await expect(page.getByRole('navigation', { name: 'Account' })).toContainText(owner); // still signed in

  await page.getByRole('button', { name: 'Sign out' }).click();
  await expect(page.getByRole('heading', { name: 'Sign in to Capture Hub' })).toBeVisible();
  await page.goto('/');
  await expect(page).toHaveURL(/\/login$/);
  expect((await request.get('/api/v1/auth/session')).status()).toBe(401); // a fresh API context has no session either
  const afterLogout = (await page.context().cookies()).find((c) => c.name === '__Host-capturehub');
  expect(afterLogout).toBeUndefined();
});

test('changing the password signs out, rejects the old password and accepts the new one', async ({ page }) => {
  const next = `${password} changed`;
  await page.goto('/login');
  await signIn(page, owner2, password);
  await page.getByRole('link', { name: 'Change password' }).click();
  await expect(page.getByRole('heading', { name: 'Change password' })).toBeVisible();

  await page.getByLabel('Current password', { exact: true }).fill('not my current password');
  await page.getByLabel('New password', { exact: true }).fill(next);
  await page.getByLabel('Confirm new password').fill(next);
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByRole('alert').filter({ hasText: 'The current password is not correct.' })).toBeVisible();
  await expect(page.getByLabel('Current password', { exact: true })).toBeFocused();

  await page.getByLabel('Current password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Change password' }).click();
  await expect(page.getByRole('heading', { name: 'Sign in to Capture Hub' })).toBeVisible();

  await signIn(page, owner2, password);
  await expect(page.getByRole('alert').filter({ hasText: 'The username or password is not correct.' })).toBeVisible();
  await signIn(page, owner2, next);
  await expect(page.getByRole('navigation', { name: 'Account' })).toContainText(owner2);
});

test('a login body over the 1 MiB limit is a JSON 413 from the real server, and a forged cross-origin login is refused', async ({ request }) => {
  const csrf = (await (await request.get('/api/v1/auth/csrf')).json()) as { csrfToken: string };
  const origin = `http://localhost:${process.env['E2E_PORT'] ?? '5081'}`;

  const oversized = await request.post('/api/v1/auth/login', {
    headers: { 'X-CSRF-Token': csrf.csrfToken, Origin: origin, 'Content-Type': 'application/json' },
    data: JSON.stringify({ username: owner, password: 'a'.repeat(2 * 1024 * 1024) }),
  });
  expect(oversized.status()).toBe(413);
  expect(oversized.headers()['content-type']).toContain('application/problem+json');
  expect(((await oversized.json()) as { code: string }).code).toBe('payload_too_large');

  const forged = await request.post('/api/v1/auth/login', {
    headers: { 'X-CSRF-Token': csrf.csrfToken, Origin: 'https://evil.example', 'Content-Type': 'application/json' },
    data: JSON.stringify({ username: owner, password }),
  });
  expect(forged.status()).toBe(403);
  expect(((await forged.json()) as { code: string }).code).toBe('origin_not_allowed');
});
