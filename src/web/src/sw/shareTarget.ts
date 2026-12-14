import type { CaptureHubDb, RejectedFile, SharedFile, ShareDraft } from '../storage/db';

/** Per-file cap shared with the offline queue (spec 07: 25 MiB each). */
export const MAX_SHARED_FILE_BYTES = 25 * 1024 * 1024;
export const MAX_SHARED_FILES = 10;
const MAX_TEXT_LENGTH = 200_000;
const MAX_URL_LENGTH = 8_192;
const MAX_TITLE_LENGTH = 1_000;

function stringField(form: FormData, key: string, limit: number): string {
  const value = form.get(key);
  return typeof value === 'string' ? value.slice(0, limit) : '';
}

/** Builds a draft from a share-target POST body. Pure: no storage, no network, nothing is trusted or interpreted. */
export function draftFromForm(form: FormData, id: string, now: number): ShareDraft {
  const files: SharedFile[] = [];
  const rejected: RejectedFile[] = [];
  for (const entry of form.getAll('files')) {
    if (typeof entry === 'string') {
      continue;
    }
    if (files.length >= MAX_SHARED_FILES) {
      rejected.push({ name: entry.name, size: entry.size, reason: 'too_many' });
    } else if (entry.size > MAX_SHARED_FILE_BYTES) {
      rejected.push({ name: entry.name, size: entry.size, reason: 'too_large' });
    } else {
      files.push({ name: entry.name, type: entry.type, size: entry.size, blob: entry });
    }
  }

  return {
    id,
    createdAt: now,
    title: stringField(form, 'title', MAX_TITLE_LENGTH),
    text: stringField(form, 'text', MAX_TEXT_LENGTH),
    url: stringField(form, 'url', MAX_URL_LENGTH),
    files,
    rejected,
  };
}

/** Static failure page. It never echoes shared content, so a hostile share cannot inject markup into it. */
export function failurePage(kind: 'storage' | 'unreadable'): Response {
  const message =
    kind === 'storage'
      ? 'This device could not store what you shared, so nothing was saved. Free some space and share again, or open Capture Hub and paste or upload it instead.'
      : 'What you shared could not be read, so nothing was saved. Open Capture Hub and paste or upload it instead.';
  const body = `<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>Nothing was saved</title></head><body><main><h1>Nothing was saved</h1><p role="alert">${message}</p><p><a href="/capture">Open Capture Hub</a></p></main></body></html>`;
  return new Response(body, {
    status: kind === 'storage' ? 507 : 400,
    headers: { 'Content-Type': 'text/html; charset=utf-8', 'Cache-Control': 'no-store' },
  });
}

/**
 * Handles the POST that the OS share sheet sends to /share-target. The draft is written to IndexedDB in one
 * transaction (record and blobs together) and the browser is redirected with 303 to the capture page.
 * The server is never contacted and nothing is saved as a note until the owner confirms.
 */
export async function handleShareTarget(
  request: Request,
  db: CaptureHubDb,
  origin: string,
  newId: () => string = () => crypto.randomUUID(),
  now: () => number = () => Date.now(),
): Promise<Response> {
  let form: FormData;
  try {
    form = await request.formData();
  } catch {
    return failurePage('unreadable');
  }

  const draft = draftFromForm(form, newId(), now());
  try {
    await db.transaction('rw', db.shareDrafts, () => db.shareDrafts.add(draft));
  } catch {
    // Quota exceeded, storage disabled or any other failure: say so. Do not claim anything was saved.
    return failurePage('storage');
  }

  return new Response(null, { status: 303, headers: { Location: new URL(`/capture?draft=${draft.id}`, origin).href } });
}
