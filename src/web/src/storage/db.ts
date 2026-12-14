import Dexie, { type EntityTable } from 'dexie';

/** A file the OS handed to the share target. The bytes are kept in IndexedDB until the owner confirms the draft. */
export interface SharedFile {
  readonly name: string;
  readonly type: string;
  readonly size: number;
  readonly blob: Blob;
}

/** A file that was shared but not stored; the capture page must say so instead of silently dropping it. */
export interface RejectedFile {
  readonly name: string;
  readonly size: number;
  readonly reason: 'too_large' | 'too_many';
}

/**
 * A draft created by the service worker from a share-target POST. It is local only: nothing is sent to the server
 * until the owner confirms in the capture page (spec 07), so a cancelled share leaves no server note.
 */
export interface ShareDraft {
  readonly id: string;
  /** UTC instant, epoch milliseconds. */
  readonly createdAt: number;
  readonly title: string;
  readonly text: string;
  readonly url: string;
  readonly files: readonly SharedFile[];
  readonly rejected: readonly RejectedFile[];
}

export class CaptureHubDb extends Dexie {
  shareDrafts!: EntityTable<ShareDraft, 'id'>;

  constructor(name = 'capturehub') {
    super(name);
    // Version bumps must only ever add stores or indexes: pending local data is never cleared on upgrade (spec 07).
    this.version(1).stores({ shareDrafts: 'id, createdAt' });
  }
}
