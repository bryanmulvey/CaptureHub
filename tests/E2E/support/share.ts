import type { Page } from '@playwright/test';

export interface FileSpec {
  name: string;
  type: string;
  /** Text content, or a byte count for a zero-filled file. */
  content: string | number;
}

export interface ShareSpec {
  title?: string;
  text?: string;
  url?: string;
  files?: FileSpec[];
}

/**
 * Does what the browser does when the OS share sheet picks an installed PWA: a top-level navigation POST
 * (multipart/form-data) to the manifest's share_target action. Returns when the form has been submitted.
 */
export async function submitShare(page: Page, share: ShareSpec): Promise<void> {
  await page.evaluate((spec) => {
    const form = document.createElement('form');
    form.method = 'POST';
    form.action = '/share-target';
    form.enctype = 'multipart/form-data';
    for (const [name, value] of [['title', spec.title], ['text', spec.text], ['url', spec.url]] as const) {
      if (value !== undefined) {
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = name;
        input.value = value;
        form.append(input);
      }
    }
    if (spec.files && spec.files.length > 0) {
      const files = new DataTransfer();
      for (const file of spec.files) {
        const part = typeof file.content === 'string' ? file.content : new Uint8Array(file.content);
        files.items.add(new File([part], file.name, { type: file.type }));
      }
      const input = document.createElement('input');
      input.type = 'file';
      input.name = 'files';
      input.multiple = true;
      input.files = files.files;
      form.append(input);
    }
    document.body.append(form);
    form.submit();
  }, share);
}

export interface StoredDraft {
  id: string;
  createdAt: number;
  title: string;
  text: string;
  url: string;
  files: { name: string; type: string; size: number; text: string | null }[];
  rejected: { name: string; size: number; reason: string }[];
}

/** Reads drafts straight from IndexedDB with the raw API, so the check does not depend on the app's own storage code. */
export async function readDrafts(page: Page): Promise<StoredDraft[]> {
  return page.evaluate(async () => {
    const db = await new Promise<IDBDatabase>((resolve, reject) => {
      const request = indexedDB.open('capturehub');
      request.onsuccess = () => { resolve(request.result); };
      request.onerror = () => { reject(request.error ?? new Error('open failed')); };
    });
    try {
      if (!db.objectStoreNames.contains('shareDrafts')) {
        return [];
      }
      const rows = await new Promise<unknown[]>((resolve, reject) => {
        const request = db.transaction('shareDrafts').objectStore('shareDrafts').getAll();
        request.onsuccess = () => { resolve(request.result); };
        request.onerror = () => { reject(request.error ?? new Error('read failed')); };
      });
      return Promise.all(
        (rows as { id: string; createdAt: number; title: string; text: string; url: string; files: { name: string; type: string; size: number; blob: Blob }[]; rejected: { name: string; size: number; reason: string }[] }[]).map(
          async (row) => ({
            id: row.id,
            createdAt: row.createdAt,
            title: row.title,
            text: row.text,
            url: row.url,
            files: await Promise.all(
              row.files.map(async (file) => ({
                name: file.name,
                type: file.type,
                size: file.size,
                text: file.type.startsWith('text/') ? await file.blob.text() : null,
              })),
            ),
            rejected: row.rejected,
          }),
        ),
      );
    } finally {
      db.close();
    }
  });
}
