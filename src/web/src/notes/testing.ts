import { vi } from 'vitest';
import type { Note, NoteFailure, NotePage, NoteResult, NoteSummary, NotesClient } from './notesClient';

export const NOTE_ID = '8d6f9b5e-0c1a-4a52-9d1e-3a1f6b7c9d01';

export function makeNote(overrides: Partial<Note> = {}): Note {
  return {
    id: NOTE_ID,
    type: 'note',
    title: 'Plans',
    body: 'first draft',
    originalText: 'first draft',
    source: 'web',
    status: 'active',
    completed: false,
    pinned: false,
    createdAt: '2026-03-01T12:00:00Z',
    updatedAt: '2026-03-01T12:00:00Z',
    trashedAt: null,
    archivedAt: null,
    manualRank: 0,
    version: 1,
    tags: [],
    attachments: [],
    items: [],
    reminders: [],
    ...overrides,
  };
}

export function makeSummary(overrides: Partial<NoteSummary> = {}): NoteSummary {
  return {
    id: NOTE_ID,
    type: 'note',
    title: 'Plans',
    snippet: 'first draft',
    source: 'web',
    status: 'active',
    completed: false,
    pinned: false,
    createdAt: '2026-03-01T12:00:00Z',
    updatedAt: '2026-03-01T12:00:00Z',
    version: 1,
    tags: [],
    attachmentCount: 0,
    itemCount: 0,
    completedItemCount: 0,
    ...overrides,
  };
}

export const ok = <T>(value: T): NoteResult<T> => ({ ok: true, value });
export const failed = <T>(failure: NoteFailure): NoteResult<T> => ({ ok: false, failure });
export const page = (items: NoteSummary[], nextCursor: string | null = null): NotePage => ({ items, nextCursor });

/** A client whose every call succeeds with something plausible unless a test overrides it. */
export function fakeNotes(overrides: Partial<NotesClient> = {}): NotesClient {
  return {
    list: vi.fn(() => Promise.resolve(ok(page([])))),
    get: vi.fn(() => Promise.resolve(ok(makeNote()))),
    create: vi.fn(() => Promise.resolve(ok(makeNote()))),
    update: vi.fn(() => Promise.resolve(ok(makeNote({ version: 2 })))),
    archive: vi.fn(() => Promise.resolve(ok(makeNote({ status: 'archived', version: 2 })))),
    trash: vi.fn(() => Promise.resolve(ok(makeNote({ status: 'trash', version: 2 })))),
    restore: vi.fn(() => Promise.resolve(ok(makeNote({ version: 3 })))),
    purge: vi.fn(() => Promise.resolve(ok(null))),
    ...overrides,
  };
}
