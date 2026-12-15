import { vi } from 'vitest';
import type { CaptureClient, CaptureFailure, CaptureOutcome, CaptureResult } from './captureClient';

export const CAPTURED_NOTE_ID = '5b0c2f1e-9d4a-4c77-8f0e-6a1b2c3d4e05';

export function makeResult(overrides: Partial<CaptureResult> = {}): CaptureResult {
  return { noteId: CAPTURED_NOTE_ID, itemId: null, reminderId: null, version: 1, outcome: 'note', appliedRuleIds: [], warnings: [], ...overrides };
}

export const captureOk = (value: CaptureResult): CaptureOutcome<CaptureResult> => ({ ok: true, value });
export const captureFailed = (failure: CaptureFailure): CaptureOutcome<CaptureResult> => ({ ok: false, failure });

/** A client whose captures succeed unless a test overrides the call. */
export function fakeCapture(overrides: Partial<CaptureClient> = {}): CaptureClient {
  return { capture: vi.fn<CaptureClient['capture']>(() => Promise.resolve(captureOk(makeResult()))), ...overrides };
}
