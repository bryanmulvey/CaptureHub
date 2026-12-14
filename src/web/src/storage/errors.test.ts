import { describe, expect, it } from 'vitest';
import { isQuotaError } from './errors';

describe('isQuotaError', () => {
  it('recognises a plain QuotaExceededError', () => {
    expect(isQuotaError(new DOMException('full', 'QuotaExceededError'))).toBe(true);
  });

  it('recognises the shape Dexie produces at commit: an AbortError wrapping the quota error', () => {
    const dexieAbort = { name: 'AbortError', inner: new DOMException('full', 'QuotaExceededError') };
    expect(isQuotaError(dexieAbort)).toBe(true);
  });

  it('recognises the legacy numeric code and error causes', () => {
    expect(isQuotaError({ name: 'Error', code: 22 })).toBe(true);
    expect(isQuotaError(new Error('wrapped', { cause: new DOMException('full', 'QuotaExceededError') }))).toBe(true);
  });

  it('does not mistake other failures for a full disk', () => {
    expect(isQuotaError(new DOMException('denied', 'SecurityError'))).toBe(false);
    expect(isQuotaError({ name: 'AbortError', inner: { name: 'ConstraintError' } })).toBe(false);
    expect(isQuotaError(undefined)).toBe(false);
    expect(isQuotaError('QuotaExceededError')).toBe(false);
  });

  it('terminates on a cyclic error chain', () => {
    const cyclic: { name: string; inner?: unknown } = { name: 'AbortError' };
    cyclic.inner = cyclic;
    expect(isQuotaError(cyclic)).toBe(false);
  });
});
