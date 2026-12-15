import type { NoteFailure } from './notesClient';

const formatter = new Intl.DateTimeFormat(undefined, { dateStyle: 'medium', timeStyle: 'short' });

/** A UTC instant from the API shown in the viewer's own zone. (The owner's configured zone arrives with preferences.) */
export function formatInstant(value: string): string {
  const date = new Date(value);
  return Number.isNaN(date.getTime()) ? value : formatter.format(date);
}

/** One sentence per failure, safe to show and to announce: no server text, IDs or internals. */
export function describeFailure(failure: NoteFailure, action: string): string {
  switch (failure.kind) {
    case 'not_found':
      return `Could not ${action}: that note no longer exists.`;
    case 'wrong_state':
      return failure.detail ?? `Could not ${action}: the note is not in a state that allows it.`;
    case 'stale':
      return `Could not ${action}: the note was changed somewhere else.`;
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
