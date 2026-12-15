import { vi } from 'vitest';
import type { Tag, TagFailure, TagResult, TagsClient } from './tagsClient';

export const TAG_ID = '3f5c1d6e-7a21-4a8e-9c0f-2b6d4e8a1c01';

export function makeTag(overrides: Partial<Tag> = {}): Tag {
  return { id: TAG_ID, name: 'work', parentId: null, color: '#64748b', sortOrder: 1, version: 1, ...overrides };
}

export const tagOk = <T>(value: T): TagResult<T> => ({ ok: true, value });
export const tagFailed = <T>(failure: TagFailure): TagResult<T> => ({ ok: false, failure });

/** A client that serves `tags` and succeeds at every write, unless a test overrides a call. */
export function fakeTags(tags: Tag[] = [], overrides: Partial<TagsClient> = {}): TagsClient {
  return {
    listAll: vi.fn(() => Promise.resolve(tagOk(tags))),
    create: vi.fn<TagsClient['create']>((input) => Promise.resolve(tagOk(makeTag({ id: 'created', name: input.name, parentId: input.parentId, version: 1 })))),
    update: vi.fn<TagsClient['update']>((id, patch, version) =>
      Promise.resolve(tagOk(makeTag({ id, ...(patch.name !== undefined ? { name: patch.name } : {}), version: version + 1 }))),
    ),
    remove: vi.fn(() => Promise.resolve(tagOk(null))),
    ...overrides,
  };
}
