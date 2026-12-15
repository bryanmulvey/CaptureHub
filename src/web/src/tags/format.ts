import type { TagFailure } from './tagsClient';

/** One sentence per failure, safe to show and to announce. A conflict carries the server's own fixed wording (for example which rule a name broke). */
export function describeTagFailure(failure: TagFailure, action: string): string {
  switch (failure.kind) {
    case 'not_found':
      return `Could not ${action}: that tag no longer exists. The list has been refreshed.`;
    case 'wrong_state':
      return failure.detail ?? `Could not ${action}: it conflicts with another tag.`;
    case 'stale':
      return `Could not ${action}: the tag was changed somewhere else. The list has been refreshed; try again.`;
    case 'validation':
      return `Could not ${action}: check the fields marked below.`;
    case 'unauthenticated':
      return 'Your session has ended. Sign in again to continue.';
    case 'network':
      return `Could not ${action}. Check your connection and try again.`;
    case 'server':
      return `Could not ${action}: the server had a problem. Try again.`;
  }
}
