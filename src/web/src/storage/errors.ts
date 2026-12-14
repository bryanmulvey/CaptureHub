interface ErrorLike {
  readonly name?: unknown;
  readonly code?: unknown;
  readonly inner?: unknown;
  readonly cause?: unknown;
}

/** Legacy DOMException code for QuotaExceededError. */
const QUOTA_EXCEEDED_ERR = 22;
const MAX_DEPTH = 5;

/**
 * True when a storage failure means the device is out of space. Dexie reports a quota failure at commit time as an
 * AbortError whose `inner` is the real QuotaExceededError (observed in Chromium, see
 * docs/decisions/spike-04-indexeddb-durability.md), so the error chain has to be walked, not just the top error.
 */
export function isQuotaError(error: unknown, depth = 0): boolean {
  if (typeof error !== 'object' || error === null || depth > MAX_DEPTH) {
    return false;
  }
  const candidate = error as ErrorLike;
  if (candidate.name === 'QuotaExceededError' || candidate.code === QUOTA_EXCEEDED_ERR) {
    return true;
  }
  return isQuotaError(candidate.inner, depth + 1) || isQuotaError(candidate.cause, depth + 1);
}
