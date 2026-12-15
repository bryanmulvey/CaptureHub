import type { CaptureFailure } from './captureClient';

/** One sentence per failure, safe to show and to announce: no server text beyond the fixed wording of a conflict, no IDs. */
export function describeCaptureFailure(failure: CaptureFailure): string {
  switch (failure.kind) {
    case 'not_found':
      return 'Could not save the capture: something it refers to no longer exists.';
    case 'wrong_state':
      return failure.detail ?? 'Could not save the capture: it clashed with another change. Try again.';
    case 'stale':
      return 'Could not save the capture: something changed meanwhile. Try again.';
    case 'validation':
      return 'Could not save the capture: check the fields marked below.';
    case 'unauthenticated':
      return 'Your session has ended. Sign in again to continue.';
    case 'network':
      return 'Could not save the capture. Check your connection and try again; nothing is saved twice.';
    case 'server':
      return 'Could not save the capture: the server had a problem. Try again.';
  }
}
