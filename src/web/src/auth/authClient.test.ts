import { describe, expect, it, vi } from 'vitest';
import { createAuthClient } from './authClient';

const json = (body: unknown, init: ResponseInit = {}) =>
  new Response(JSON.stringify(body), { headers: { 'Content-Type': 'application/json' }, ...init });
const problem = (status: number, code: string, extra: Record<string, unknown> = {}, headers: Record<string, string> = {}) =>
  new Response(JSON.stringify({ type: `https://capturehub.local/problems/${code}`, title: code, status, code, traceId: 't', ...extra }), {
    status,
    headers: { 'Content-Type': 'application/problem+json', ...headers },
  });

const session = { ownerId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', username: 'alice', csrfToken: 'signed-in-token' };

function recorder(responses: Response[]) {
  const calls: { url: string; init: RequestInit }[] = [];
  const queue = [...responses];
  const fetchImpl = vi.fn((url: RequestInfo | URL, init?: RequestInit) => {
    calls.push({ url: typeof url === 'string' ? url : url instanceof URL ? url.href : url.url, init: init ?? {} });
    const next = queue.shift();
    if (!next) throw new Error('unexpected request');
    return Promise.resolve(next);
  });
  return { calls, fetchImpl: fetchImpl as unknown as typeof fetch };
}

function bodyOf(call: { init: RequestInit } | undefined): string {
  const body = call?.init.body;
  if (typeof body !== 'string') throw new Error('expected a string body');
  return body;
}

const headerOf = (call: { init: RequestInit } | undefined, name: string) => new Headers(call?.init.headers).get(name);

describe('auth client', () => {
  it('fetches an anonymous CSRF token, sends it with the login, and keeps the signed-in token for later writes', async () => {
    const { calls, fetchImpl } = recorder([json({ csrfToken: 'anon-token' }), json(session), new Response(null, { status: 204 })]);
    const client = createAuthClient(fetchImpl);

    const result = await client.login('alice', 'a long enough passphrase');
    expect(result).toEqual({ ok: true, value: session });
    expect(calls[0]?.url).toBe('/api/v1/auth/csrf');
    expect(calls[1]?.url).toBe('/api/v1/auth/login');
    expect(headerOf(calls[1], 'X-CSRF-Token')).toBe('anon-token');
    expect(JSON.parse(bodyOf(calls[1]))).toEqual({ username: 'alice', password: 'a long enough passphrase' });
    expect(calls[1]?.init.credentials).toBe('same-origin');

    expect((await client.logout()).ok).toBe(true);
    expect(calls[2]?.url).toBe('/api/v1/auth/logout');
    expect(headerOf(calls[2], 'X-CSRF-Token')).toBe('signed-in-token'); // the token from the login response
  });

  it('maps wrong credentials, throttling (with Retry-After) and validation to distinct failures', async () => {
    const wrong = recorder([json({ csrfToken: 'a' }), problem(401, 'invalid_credentials')]);
    expect(await createAuthClient(wrong.fetchImpl).login('alice', 'x')).toEqual({ ok: false, failure: { kind: 'invalid_credentials' } });

    const throttled = recorder([json({ csrfToken: 'a' }), problem(429, 'too_many_attempts', {}, { 'Retry-After': '840' })]);
    expect(await createAuthClient(throttled.fetchImpl).login('alice', 'x')).toEqual({
      ok: false,
      failure: { kind: 'throttled', retryAfterSeconds: 840 },
    });

    const invalid = recorder([json({ csrfToken: 'a' }), problem(422, 'validation_failed', { errors: { username: ['required'] } })]);
    expect(await createAuthClient(invalid.fetchImpl).login('', 'x')).toEqual({
      ok: false,
      failure: { kind: 'validation', fieldErrors: { username: ['required'] } },
    });
  });

  it('retries a login once with a fresh token when the server calls the token stale', async () => {
    const { calls, fetchImpl } = recorder([json({ csrfToken: 'old' }), problem(403, 'csrf_invalid'), json({ csrfToken: 'new' }), json(session)]);

    const result = await createAuthClient(fetchImpl).login('alice', 'pw');

    expect(result.ok).toBe(true);
    expect(headerOf(calls[3], 'X-CSRF-Token')).toBe('new');
  });

  it('reports a signed-out session as null, not as an error', async () => {
    const { fetchImpl } = recorder([problem(401, 'unauthenticated')]);
    expect(await createAuthClient(fetchImpl).getSession()).toEqual({ ok: true, value: null });
  });

  it('treats a network failure as a distinct, retryable failure', async () => {
    const fetchImpl = vi.fn(() => Promise.reject(new TypeError('Failed to fetch'))) as unknown as typeof fetch;
    expect(await createAuthClient(fetchImpl).getSession()).toEqual({ ok: false, failure: { kind: 'network' } });
  });

  it('treats an already-ended session as a successful logout', async () => {
    const { fetchImpl } = recorder([json(session), problem(401, 'unauthenticated')]);
    const client = createAuthClient(fetchImpl);
    await client.getSession();
    expect((await client.logout()).ok).toBe(true);
  });

  it('surfaces password-change failures by kind', async () => {
    const wrong = recorder([json(session), problem(422, 'invalid_current_password')]);
    const client = createAuthClient(wrong.fetchImpl);
    await client.getSession();
    expect(await client.changePassword('bad', 'a new long passphrase')).toEqual({ ok: false, failure: { kind: 'invalid_current_password' } });

    const policy = recorder([json(session), problem(422, 'password_policy', { errors: { newPassword: ['Choose a different one.'] } })]);
    const second = createAuthClient(policy.fetchImpl);
    await second.getSession();
    expect(await second.changePassword('ok', 'a new long passphrase')).toEqual({
      ok: false,
      failure: { kind: 'password_policy', messages: ['Choose a different one.'] },
    });
  });

  it('never writes credentials or tokens to browser storage', async () => {
    const setItem = vi.spyOn(Storage.prototype, 'setItem');
    const { fetchImpl } = recorder([json({ csrfToken: 'a' }), json(session)]);
    await createAuthClient(fetchImpl).login('alice', 'a long enough passphrase');
    expect(setItem).not.toHaveBeenCalled();
    expect(document.cookie).not.toContain('signed-in-token');
    setItem.mockRestore();
  });
});
