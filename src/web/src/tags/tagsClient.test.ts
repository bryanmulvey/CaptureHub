import { describe, expect, it } from 'vitest';
import { createCsrfStore } from '../api/csrf';
import { bodyOf, headerOf, json, problem, recorder } from '../api/testing';
import { makeTag, TAG_ID } from './testing';
import { createTagsClient } from './tagsClient';

describe('tags client', () => {
  it('follows the cursor until the last page and returns every tag once, in the order served', async () => {
    const parent = makeTag({ id: 'p', name: 'work' });
    const child = makeTag({ id: 'c', name: 'repairs', parentId: 'p' });
    const { calls, fetchImpl } = recorder([
      json({ items: [parent, child], nextCursor: 'next=' }),
      json({ items: [child, makeTag({ id: 'z', name: 'zoo' })], nextCursor: null }),
    ]);

    const result = await createTagsClient(fetchImpl).listAll();

    expect(result.ok && result.value.map((tag) => tag.id)).toEqual(['p', 'c', 'z']);
    expect(calls.map((call) => call.url)).toEqual(['/api/v1/tags?limit=100', '/api/v1/tags?limit=100&cursor=next%3D']);
    expect(calls[0]?.init.method).toBe('GET');
  });

  it('gives up on a server that never ends its pages instead of looping', async () => {
    const endless = Array.from({ length: 25 }, (_, index) => json({ items: [makeTag({ id: `t${String(index)}` })], nextCursor: `c${String(index)}` }));
    const { calls, fetchImpl } = recorder(endless);

    const result = await createTagsClient(fetchImpl).listAll();

    expect(result).toEqual({ ok: false, failure: { kind: 'server', status: 200 } });
    expect(calls).toHaveLength(20);
  });

  it('creates with the CSRF token and an Idempotency-Key, and never sends an owner', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'tok';
    const { calls, fetchImpl } = recorder([json(makeTag(), { status: 201 })]);

    const result = await createTagsClient(fetchImpl, csrf).create({ name: 'work', parentId: null, color: '#112233' }, 'key-7');

    expect(result.ok).toBe(true);
    expect(calls[0]?.url).toBe('/api/v1/tags');
    expect(calls[0]?.init.method).toBe('POST');
    expect(headerOf(calls[0], 'Idempotency-Key')).toBe('key-7');
    expect(headerOf(calls[0], 'X-CSRF-Token')).toBe('tok');
    expect(bodyOf(calls[0])).toEqual({ name: 'work', parentId: null, color: '#112233' });
  });

  it('updates with the version it last saw as If-Match and sends only the fields it was given', async () => {
    const { calls, fetchImpl } = recorder([json(makeTag({ version: 5 }))]);

    const result = await createTagsClient(fetchImpl).update(TAG_ID, { parentId: null }, 4);

    expect(result.ok && result.value.version).toBe(5);
    expect(calls[0]?.url).toBe(`/api/v1/tags/${TAG_ID}`);
    expect(calls[0]?.init.method).toBe('PATCH');
    expect(headerOf(calls[0], 'If-Match')).toBe('"4"');
    expect(bodyOf(calls[0])).toEqual({ parentId: null });
  });

  it('deletes with If-Match and treats 204 as success', async () => {
    const { calls, fetchImpl } = recorder([new Response(null, { status: 204 })]);

    const result = await createTagsClient(fetchImpl).remove(TAG_ID, 2);

    expect(result).toEqual({ ok: true, value: null });
    expect(calls[0]?.init.method).toBe('DELETE');
    expect(headerOf(calls[0], 'If-Match')).toBe('"2"');
  });

  it('tells the UI apart a duplicate name, a bad value, a stale version, a missing tag and a lost session', async () => {
    const { fetchImpl } = recorder([
      problem(409, 'conflict', { detail: 'A tag with this name already exists in that place.' }),
      problem(422, 'validation_failed', { errors: { name: ['Enter a name.'] } }),
      problem(412, 'precondition_failed'),
      problem(404, 'not_found'),
      problem(401, 'unauthenticated'),
    ]);
    const client = createTagsClient(fetchImpl);

    expect(await client.create({ name: 'a', parentId: null }, 'k')).toEqual({
      ok: false,
      failure: { kind: 'wrong_state', detail: 'A tag with this name already exists in that place.' },
    });
    expect(await client.create({ name: '', parentId: null }, 'k')).toEqual({
      ok: false,
      failure: { kind: 'validation', fieldErrors: { name: ['Enter a name.'] } },
    });
    expect(await client.update(TAG_ID, { name: 'b' }, 1)).toEqual({ ok: false, failure: { kind: 'stale' } });
    expect(await client.remove(TAG_ID, 1)).toEqual({ ok: false, failure: { kind: 'not_found' } });
    expect(await client.listAll()).toEqual({ ok: false, failure: { kind: 'unauthenticated' } });
  });

  it('reports a network error as a failure, not an exception', async () => {
    const { fetchImpl } = recorder([new TypeError('offline'), new TypeError('offline')]);
    const client = createTagsClient(fetchImpl);

    expect(await client.listAll()).toEqual({ ok: false, failure: { kind: 'network' } });
    expect(await client.remove(TAG_ID, 1)).toEqual({ ok: false, failure: { kind: 'network' } });
  });
});
