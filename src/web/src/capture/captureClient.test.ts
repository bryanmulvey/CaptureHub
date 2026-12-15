import { describe, expect, it } from 'vitest';
import { createCsrfStore } from '../api/csrf';
import { bodyOf, headerOf, json, problem, recorder } from '../api/testing';
import { createCaptureClient } from './captureClient';
import { makeResult } from './testing';

const MUTATION_ID = '0b3c1d52-7a0d-4c3e-9d57-0d2f2a0c1e11';

describe('capture client', () => {
  it('posts the capture with its mutation ID and the CSRF token, and returns the result', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'tok';
    const { calls, fetchImpl } = recorder([json(makeResult({ warnings: [{ code: 'tag_limit_reached', message: 'fixed words' }] }), { status: 201 })]);

    const result = await createCaptureClient(fetchImpl, csrf).capture({ text: 'Buy batteries #home', url: 'https://example.com/a', tagIds: ['t1'] }, MUTATION_ID);

    expect(result.ok && result.value.warnings).toEqual([{ code: 'tag_limit_reached', message: 'fixed words' }]);
    expect(calls).toHaveLength(1);
    expect(calls[0]?.url).toBe('/api/v1/capture');
    expect(calls[0]?.init.method).toBe('POST');
    expect(headerOf(calls[0], 'X-CSRF-Token')).toBe('tok');
    expect(bodyOf(calls[0])).toEqual({ clientMutationId: MUTATION_ID, text: 'Buy batteries #home', url: 'https://example.com/a', tagIds: ['t1'] });
  });

  it('leaves out what was not given and never sends an owner or a source', async () => {
    const { calls, fetchImpl } = recorder([json(makeResult(), { status: 201 })]);

    await createCaptureClient(fetchImpl).capture({ text: 'just text' }, MUTATION_ID);

    expect(bodyOf(calls[0])).toEqual({ clientMutationId: MUTATION_ID, text: 'just text' });
  });

  it('maps a 422 to field errors, a 409 to its fixed wording, and a lost connection to a network failure', async () => {
    const { fetchImpl } = recorder([
      problem(422, 'validation_failed', { errors: { text: ['Enter some text, a title or a link.'] } }),
      problem(409, 'conflict', { detail: 'Send it again.' }),
      problem(409, 'mutation_id_reused'),
      new TypeError('offline'),
      problem(500, 'internal_error'),
    ]);
    const client = createCaptureClient(fetchImpl);

    expect(await client.capture({ text: '' }, MUTATION_ID)).toEqual({ ok: false, failure: { kind: 'validation', fieldErrors: { text: ['Enter some text, a title or a link.'] } } });
    expect(await client.capture({ text: 'x' }, MUTATION_ID)).toEqual({ ok: false, failure: { kind: 'wrong_state', detail: 'Send it again.' } });
    expect(await client.capture({ text: 'x' }, MUTATION_ID)).toEqual({ ok: false, failure: { kind: 'wrong_state', detail: null } });
    expect(await client.capture({ text: 'x' }, MUTATION_ID)).toEqual({ ok: false, failure: { kind: 'network' } });
    expect(await client.capture({ text: 'x' }, MUTATION_ID)).toEqual({ ok: false, failure: { kind: 'server', status: 500 } });
  });

  it('refreshes a stale CSRF token once and sends the same request again with the same mutation ID', async () => {
    const csrf = createCsrfStore();
    csrf.token = 'old';
    const { calls, fetchImpl } = recorder([problem(403, 'csrf_invalid'), json({ ownerId: 'o', username: 'a', csrfToken: 'fresh' }), json(makeResult(), { status: 201 })]);

    const result = await createCaptureClient(fetchImpl, csrf).capture({ text: 'x' }, MUTATION_ID);

    expect(result.ok).toBe(true);
    expect(calls.map((call) => call.url)).toEqual(['/api/v1/capture', '/api/v1/auth/session', '/api/v1/capture']);
    expect(headerOf(calls[2], 'X-CSRF-Token')).toBe('fresh');
    expect(bodyOf(calls[2])).toEqual(bodyOf(calls[0]));
  });
});
