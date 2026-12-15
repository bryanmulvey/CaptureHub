import type { Schemas } from '../api';
import { createTransport, failureOf, fail, ok, type ApiFailure, type ApiResult } from '../api/client';
import type { CsrfStore } from '../api/csrf';

export type Tag = Schemas['Tag'];

export type TagFailure = ApiFailure;
export type TagResult<T> = ApiResult<T>;

export interface NewTag {
  name: string;
  parentId: string | null;
  color?: string;
}

/** A partial update. A field that is absent is left alone; `parentId: null` moves the tag to the top level. */
export interface TagPatch {
  name?: string;
  parentId?: string | null;
  color?: string;
  sortOrder?: number;
}

export interface TagsClient {
  /** Every tag, in tree order (parents before their children). Follows the server's pages until the end. */
  listAll: () => Promise<TagResult<Tag[]>>;
  create: (input: NewTag, idempotencyKey: string) => Promise<TagResult<Tag>>;
  update: (id: string, patch: TagPatch, version: number) => Promise<TagResult<Tag>>;
  remove: (id: string, version: number) => Promise<TagResult<null>>;
}

/** The most pages `listAll` will follow: an owner has at most 500 tags and a page holds up to 100, so this is a guard against a server that never ends. */
const MAX_PAGES = 20;

const encode = encodeURIComponent;

export function createTagsClient(fetchImpl?: typeof fetch, csrf?: CsrfStore): TagsClient {
  const { send, write, guard } = createTransport(fetchImpl, csrf);

  return {
    listAll: () =>
      guard(async () => {
        const all: Tag[] = [];
        const seen = new Set<string>();
        let cursor: string | null = null;
        for (let page = 0; page < MAX_PAGES; page++) {
          const params = new URLSearchParams({ limit: '100' });
          if (cursor) params.set('cursor', cursor);
          const response = await send('GET', `/tags?${params.toString()}`);
          if (!response.ok) return fail(await failureOf(response));
          const body = (await response.json()) as Schemas['TagPage'];
          for (const tag of body.items) {
            if (!seen.has(tag.id)) {
              seen.add(tag.id);
              all.push(tag);
            }
          }
          cursor = body.nextCursor;
          if (cursor === null) return ok(all);
        }
        return fail({ kind: 'server', status: 200 });
      }),

    create: (input, idempotencyKey) =>
      guard(async () => {
        const response = await write('POST', '/tags', { body: input, key: idempotencyKey });
        return response.status === 201 ? ok((await response.json()) as Tag) : fail(await failureOf(response));
      }),

    update: (id, patch, version) =>
      guard(async () => {
        const response = await write('PATCH', `/tags/${encode(id)}`, { body: patch, version });
        return response.status === 200 ? ok((await response.json()) as Tag) : fail(await failureOf(response));
      }),

    remove: (id, version) =>
      guard(async () => {
        const response = await write('DELETE', `/tags/${encode(id)}`, { version });
        return response.status === 204 ? ok(null) : fail(await failureOf(response));
      }),
  };
}
