import { describe, expect, it } from 'vitest';
import { createCsrfStore } from '../api/csrf';
import { bodyOf, headerOf, json, problem, recorder } from '../api/testing';
import { createNotesClient } from './notesClient';
import { makeNote, makeSummary, NOTE_ID } from './testing';

describe('notes client', () => {
  it('lists one view at a time with the cursor, and sends no CSRF header on reads', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'tok';
    const { calls, fetchImpl } = recorder([json({ items: [makeSummary()], nextCursor: 'next' })]);

    const result = await createNotesClient(fetchImpl, csrf).list('archived', 'abc=');

    expect(result).toEqual({ ok: true, value: { items: [makeSummary()], nextCursor: 'next' } });
    expect(calls[0]?.url).toBe('/api/v1/notes?status=archived&limit=30&cursor=abc%3D');
    expect(calls[0]?.init.method).toBe('GET');
    expect(calls[0]?.init.credentials).toBe('same-origin');
    expect(headerOf(calls[0], 'X-CSRF-Token')).toBeNull();
  });

  it('asks for the chosen tags with their mode, and for child tags only when told to', async () => {
    const { calls, fetchImpl } = recorder([json({ items: [], nextCursor: null }), json({ items: [], nextCursor: null }), json({ items: [], nextCursor: null })]);
    const client = createNotesClient(fetchImpl);

    await client.list('active', null, { tagIds: ['a', 'b'], tagMode: 'any', includeDescendants: true });
    await client.list('active', null, { tagIds: ['a'], tagMode: 'all', includeDescendants: false });
    await client.list('trash', 'c1', { tagIds: [], tagMode: 'any', includeDescendants: true }); // no tags: the other settings mean nothing

    expect(calls[0]?.url).toBe('/api/v1/notes?status=active&limit=30&tagIds=a&tagIds=b&tagMode=any&includeDescendants=true');
    expect(calls[1]?.url).toBe('/api/v1/notes?status=active&limit=30&tagIds=a&tagMode=all');
    expect(calls[2]?.url).toBe('/api/v1/notes?status=trash&limit=30&cursor=c1');
  });

  it('creates with the CSRF token and an Idempotency-Key, and treats 201 as success', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'tok';
    const { calls, fetchImpl } = recorder([json(makeNote(), { status: 201 })]);

    const result = await createNotesClient(fetchImpl, csrf).create({ title: null, body: 'hello' }, 'key-1');

    expect(result.ok).toBe(true);
    expect(calls[0]?.url).toBe('/api/v1/notes');
    expect(calls[0]?.init.method).toBe('POST');
    expect(headerOf(calls[0], 'Idempotency-Key')).toBe('key-1');
    expect(headerOf(calls[0], 'X-CSRF-Token')).toBe('tok');
    expect(headerOf(calls[0], 'Content-Type')).toBe('application/json');
    expect(bodyOf(calls[0])).toEqual({ title: null, body: 'hello' });
  });

  it('never puts an owner in anything it sends', async () => {
    const { calls, fetchImpl } = recorder([json(makeNote()), json(makeNote())]);
    const client = createNotesClient(fetchImpl);

    await client.update(NOTE_ID, { body: 'x' }, 3);
    await client.get(NOTE_ID);

    for (const call of calls) {
      expect(call.url.toLowerCase()).not.toContain('owner');
      expect(JSON.stringify(call.init.body ?? '').toLowerCase()).not.toContain('owner');
    }
  });

  it('updates with the version the caller saw as a quoted If-Match and only the given fields', async () => {
    const { calls, fetchImpl } = recorder([json(makeNote({ version: 8 }))]);

    await createNotesClient(fetchImpl).update(NOTE_ID, { pinned: true }, 7);

    expect(calls[0]?.url).toBe(`/api/v1/notes/${NOTE_ID}`);
    expect(calls[0]?.init.method).toBe('PATCH');
    expect(headerOf(calls[0], 'If-Match')).toBe('"7"');
    expect(bodyOf(calls[0])).toEqual({ pinned: true });
  });

  it.each([
    ['archive', 'POST', '/archive'],
    ['trash', 'POST', '/trash'],
    ['restore', 'POST', '/restore'],
  ] as const)('%s is a %s to %s with If-Match', async (action, method, suffix) => {
    const { calls, fetchImpl } = recorder([json(makeNote())]);

    await createNotesClient(fetchImpl)[action](NOTE_ID, 4);

    expect(calls[0]?.url).toBe(`/api/v1/notes/${NOTE_ID}${suffix}`);
    expect(calls[0]?.init.method).toBe(method);
    expect(headerOf(calls[0], 'If-Match')).toBe('"4"');
  });

  it('purges with DELETE and If-Match and treats 204 as success', async () => {
    const { calls, fetchImpl } = recorder([new Response(null, { status: 204 })]);

    const result = await createNotesClient(fetchImpl).purge(NOTE_ID, 9);

    expect(result).toEqual({ ok: true, value: null });
    expect(calls[0]?.init.method).toBe('DELETE');
    expect(headerOf(calls[0], 'If-Match')).toBe('"9"');
  });

  it('maps each failure to the kind the UI acts on', async () => {
    const run = async (response: Response) => {
      const { fetchImpl } = recorder([response]);
      const result = await createNotesClient(fetchImpl).update(NOTE_ID, { body: 'x' }, 1);
      if (result.ok) throw new Error('expected a failure');
      return result.failure;
    };

    expect(await run(problem(401, 'unauthenticated'))).toEqual({ kind: 'unauthenticated' });
    expect(await run(problem(404, 'not_found'))).toEqual({ kind: 'not_found' });
    expect(await run(problem(412, 'precondition_failed'))).toEqual({ kind: 'stale' });
    expect(await run(problem(409, 'conflict', { detail: 'That is not possible from the current state.' }))).toEqual({
      kind: 'wrong_state',
      detail: 'That is not possible from the current state.',
    });
    expect(await run(problem(422, 'validation_failed', { errors: { body: ['Too long.'] } }))).toEqual({
      kind: 'validation',
      fieldErrors: { body: ['Too long.'] },
    });
    expect(await run(problem(500, 'internal_error'))).toEqual({ kind: 'server', status: 500 });
    expect(await run(new Response('<html>bad gateway</html>', { status: 502 }))).toEqual({ kind: 'server', status: 502 });
  });

  it('reports a network failure instead of throwing', async () => {
    const { fetchImpl } = recorder([new TypeError('Failed to fetch')]);
    expect(await createNotesClient(fetchImpl).get(NOTE_ID)).toEqual({ ok: false, failure: { kind: 'network' } });
  });

  it('on a stale CSRF token fetches a fresh one once and repeats the same write', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'stale';
    const { calls, fetchImpl } = recorder([
      problem(403, 'csrf_invalid'),
      json({ ownerId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', username: 'alice', csrfToken: 'fresh' }),
      json(makeNote({ version: 2 })),
    ]);

    const result = await createNotesClient(fetchImpl, csrf).update(NOTE_ID, { body: 'x' }, 1);

    expect(result.ok).toBe(true);
    expect(calls.map((call) => call.url)).toEqual([`/api/v1/notes/${NOTE_ID}`, '/api/v1/auth/session', `/api/v1/notes/${NOTE_ID}`]);
    expect(headerOf(calls[2], 'X-CSRF-Token')).toBe('fresh');
    expect(headerOf(calls[2], 'If-Match')).toBe('"1"'); // the retry is the same write, not a blind overwrite
    expect(csrf.token).toBe('fresh');
  });

  it('does not loop: a second CSRF rejection is returned as a failure', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'stale';
    const { calls, fetchImpl } = recorder([problem(403, 'csrf_invalid'), json({ ownerId: 'o', username: 'a', csrfToken: 'fresh' }), problem(403, 'csrf_invalid')]);

    const result = await createNotesClient(fetchImpl, csrf).archive(NOTE_ID, 1);

    expect(result.ok).toBe(false);
    expect(calls).toHaveLength(3);
  });

  it('leaves other 403s alone and does not refresh the token for them', async () => {
    const { calls, fetchImpl } = recorder([problem(403, 'forbidden')]);

    const result = await createNotesClient(fetchImpl).trash(NOTE_ID, 1);

    expect(result).toEqual({ ok: false, failure: { kind: 'server', status: 403 } });
    expect(calls).toHaveLength(1);
  });
});
