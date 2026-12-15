import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useAuth } from '../auth/AuthProvider';
import { ConfirmPanel } from '../notes/ConfirmPanel';
import { describeTagFailure } from './format';
import { TagChip } from './TagChip';
import type { Tag, TagFailure, TagPatch } from './tagsClient';
import { tagFailureOf, TAGS_KEY, useTagList, useTagsClient } from './TagsProvider';
import { eligibleParents, MAX_TAGS, pathLabel, rowsOf } from './tree';

const DEFAULT_COLOR = '#64748b';

interface Draft {
  name: string;
  parentId: string;
  color: string;
}

/** `/tags`: the tag tree, with create, rename, move, recolour and delete. */
export function TagsPage() {
  const client = useTagsClient();
  const auth = useAuth();
  const queryClient = useQueryClient();
  const list = useTagList();
  const tags = list.data;

  const [message, setMessage] = useState('');
  const [busy, setBusy] = useState(false);
  const [createDraft, setCreateDraft] = useState<Draft>({ name: '', parentId: '', color: DEFAULT_COLOR });
  const [createErrors, setCreateErrors] = useState<Record<string, string[]>>({});
  const [editing, setEditing] = useState<{ id: string; draft: Draft } | null>(null);
  const [editErrors, setEditErrors] = useState<Record<string, string[]>>({});
  const [confirming, setConfirming] = useState<Tag | null>(null);
  // Bumped after each successful create so the name field takes focus once it is enabled again (it is disabled while saving).
  const [created, setCreated] = useState(0);
  const heading = useRef<HTMLHeadingElement>(null);
  const nameInput = useRef<HTMLInputElement>(null);
  const deleteTrigger = useRef<HTMLElement | null>(null);
  // A retry of the same unsaved form reuses its key, so a lost response cannot create the tag twice.
  const attempt = useRef<{ fingerprint: string; key: string } | null>(null);

  const failure = list.isError ? tagFailureOf(list.error) : null;
  const sessionEnded = failure?.kind === 'unauthenticated';
  useEffect(() => {
    if (sessionEnded) auth.expire();
  }, [sessionEnded, auth]);
  useEffect(() => {
    if (created > 0) nameInput.current?.focus();
  }, [created]);

  async function refresh() {
    await Promise.all([queryClient.invalidateQueries({ queryKey: TAGS_KEY }), queryClient.invalidateQueries({ queryKey: ['notes'] })]);
  }

  /** Common handling for a failed write. Returns nothing: the message and field errors are shown by the caller's state. */
  async function onFailure(failed: TagFailure, action: string, setErrors: (errors: Record<string, string[]>) => void) {
    if (failed.kind === 'unauthenticated') auth.expire();
    setErrors(failed.kind === 'validation' ? failed.fieldErrors : {});
    setMessage(describeTagFailure(failed, action));
    if (failed.kind === 'stale' || failed.kind === 'not_found') await refresh();
  }

  async function create() {
    if (busy) return;
    setBusy(true);
    setMessage('');
    setCreateErrors({});
    const input = { name: createDraft.name, parentId: createDraft.parentId === '' ? null : createDraft.parentId, color: createDraft.color };
    const fingerprint = JSON.stringify(input);
    if (attempt.current?.fingerprint !== fingerprint) attempt.current = { fingerprint, key: crypto.randomUUID() };
    const result = await client.create(input, attempt.current.key);
    setBusy(false);
    if (!result.ok) {
      await onFailure(result.failure, 'create the tag', setCreateErrors);
      return;
    }
    attempt.current = null;
    setCreateDraft({ name: '', parentId: createDraft.parentId, color: createDraft.color });
    setMessage(`Tag “${result.value.name}” created.`);
    setCreated((count) => count + 1);
    await refresh();
  }

  async function saveEdit(tag: Tag) {
    if (busy || !editing) return;
    const { draft } = editing;
    const patch: TagPatch = {};
    if (draft.name !== tag.name) patch.name = draft.name;
    if (draft.parentId !== (tag.parentId ?? '')) patch.parentId = draft.parentId === '' ? null : draft.parentId;
    if (draft.color !== tag.color) patch.color = draft.color;
    if (Object.keys(patch).length === 0) {
      setEditing(null);
      setMessage('No changes to save.');
      return;
    }
    setBusy(true);
    setMessage('');
    setEditErrors({});
    const result = await client.update(tag.id, patch, tag.version);
    setBusy(false);
    if (!result.ok) {
      if (result.failure.kind === 'stale' || result.failure.kind === 'not_found') setEditing(null);
      await onFailure(result.failure, 'save the tag', setEditErrors);
      return;
    }
    setEditing(null);
    setMessage(`Tag “${result.value.name}” saved.`);
    await refresh();
  }

  async function remove(tag: Tag) {
    setBusy(true);
    const result = await client.remove(tag.id, tag.version);
    setBusy(false);
    setConfirming(null);
    if (!result.ok) {
      await onFailure(result.failure, 'delete the tag', () => undefined);
      return;
    }
    setMessage(`Tag “${tag.name}” deleted.`);
    await refresh();
    heading.current?.focus(); // the row that opened the confirmation is gone; keep keyboard focus somewhere sensible
  }

  const rows = tags ? rowsOf(tags) : [];
  const full = tags !== undefined && tags.length >= MAX_TAGS;

  return (
    <>
      <div className="page-head">
        <h1 ref={heading} tabIndex={-1}>
          Tags
        </h1>
      </div>
      <p className="muted">
        Tags can be nested up to five levels deep. Deleting a tag removes it from every note that has it; the tags below it move up one
        level.
      </p>
      <p role="status" aria-live="polite" className="status-line">
        {message}
      </p>

      <section aria-labelledby="new-tag-title">
        <h2 id="new-tag-title">New tag</h2>
        <form
          className="tag-form"
          noValidate
          onSubmit={(event) => {
            event.preventDefault();
            void create();
          }}
        >
          <TagFields
            idPrefix="new-tag"
            draft={createDraft}
            errors={createErrors}
            parents={tags ? eligibleParents(tags, null) : []}
            allTags={tags ?? []}
            disabled={busy || full}
            nameRef={nameInput}
            onChange={setCreateDraft}
          />
          <div className="actions">
            <button type="submit" className="primary" disabled={busy || full || createDraft.name.trim() === ''}>
              {busy ? 'Saving…' : 'Create tag'}
            </button>
          </div>
          {createErrors.request && <p className="field-error">{createErrors.request.join(' ')}</p>}
          {full && <p className="muted">You have reached the limit of {String(MAX_TAGS)} tags. Delete one to add another.</p>}
        </form>
      </section>

      <section aria-labelledby="all-tags-title">
        <h2 id="all-tags-title">All tags</h2>
        {list.isPending && <p role="status">Loading tags…</p>}
        {failure && failure.kind !== 'unauthenticated' && (
          <p role="alert">
            {describeTagFailure(failure, 'load your tags')}{' '}
            <button type="button" onClick={() => void list.refetch()}>
              Try again
            </button>
          </p>
        )}
        {tags && tags.length === 0 && <p>You have no tags yet. Create one above.</p>}
        {rows.length > 0 && tags && (
          <ul className="tag-list" aria-label="Tags">
            {rows.map(({ tag, depth }) => (
              <li key={tag.id} style={{ paddingInlineStart: `${String((depth - 1) * 1.5)}rem` }}>
                {editing?.id === tag.id ? (
                  <form
                    className="tag-form"
                    noValidate
                    aria-label={`Edit ${tag.name}`}
                    onSubmit={(event) => {
                      event.preventDefault();
                      void saveEdit(tag);
                    }}
                    onKeyDown={(event) => {
                      if (event.key === 'Escape') setEditing(null);
                    }}
                  >
                    <TagFields
                      idPrefix={`edit-${tag.id}`}
                      draft={editing.draft}
                      errors={editErrors}
                      parents={eligibleParents(tags, tag)}
                      allTags={tags}
                      disabled={busy}
                      autoFocus
                      onChange={(draft) => {
                        setEditing({ id: tag.id, draft });
                      }}
                    />
                    <div className="actions">
                      <button type="submit" className="primary" disabled={busy}>
                        Save
                      </button>
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() => {
                          setEditing(null);
                        }}
                      >
                        Cancel
                      </button>
                    </div>
                    {editErrors.request && <p className="field-error">{editErrors.request.join(' ')}</p>}
                  </form>
                ) : (
                  <div className="tag-row">
                    <span className="tag-name">
                      <TagChip tag={tag} />
                      <span className="visually-hidden">, level {String(depth)}</span>
                    </span>
                    <span className="tag-actions">
                      <button
                        type="button"
                        disabled={busy}
                        onClick={() => {
                          setEditErrors({});
                          setEditing({ id: tag.id, draft: { name: tag.name, parentId: tag.parentId ?? '', color: tag.color } });
                        }}
                      >
                        Edit <span className="visually-hidden">{tag.name}</span>
                      </button>
                      <button
                        type="button"
                        className="destructive"
                        disabled={busy}
                        onClick={(event) => {
                          deleteTrigger.current = event.currentTarget;
                          setConfirming(tag);
                        }}
                      >
                        Delete <span className="visually-hidden">{tag.name}</span>…
                      </button>
                    </span>
                  </div>
                )}
              </li>
            ))}
          </ul>
        )}
      </section>

      {confirming && tags && (
        <ConfirmPanel
          title={`Delete the tag “${confirming.name}”?`}
          confirmLabel="Delete tag"
          busy={busy}
          onConfirm={() => void remove(confirming)}
          onCancel={() => {
            setConfirming(null);
            deleteTrigger.current?.focus();
          }}
        >
          <p>
            It is removed from every note that has it. {childCount(tags, confirming.id) > 0 ? 'The tags directly below it move up one level. ' : ''}
            The notes themselves are not deleted.
          </p>
        </ConfirmPanel>
      )}
    </>
  );
}

function childCount(tags: readonly Tag[], id: string): number {
  return tags.filter((tag) => tag.parentId === id).length;
}

function TagFields({
  idPrefix,
  draft,
  errors,
  parents,
  allTags,
  disabled,
  autoFocus = false,
  nameRef,
  onChange,
}: {
  idPrefix: string;
  draft: Draft;
  errors: Record<string, string[]>;
  parents: Tag[];
  allTags: readonly Tag[];
  disabled: boolean;
  autoFocus?: boolean;
  nameRef?: React.RefObject<HTMLInputElement | null>;
  onChange: (draft: Draft) => void;
}) {
  const nameError = errors.name;
  const parentError = errors.parentId;
  const colorError = errors.color;
  return (
    <div className="tag-fields">
      <div className="field">
        <label htmlFor={`${idPrefix}-name`}>Name</label>
        <input
          id={`${idPrefix}-name`}
          ref={nameRef}
          value={draft.name}
          maxLength={64}
          disabled={disabled}
          autoFocus={autoFocus}
          aria-invalid={nameError ? true : undefined}
          aria-describedby={nameError ? `${idPrefix}-name-error` : undefined}
          onChange={(event) => {
            onChange({ ...draft, name: event.target.value });
          }}
        />
        {nameError && (
          <p id={`${idPrefix}-name-error`} className="field-error">
            {nameError.join(' ')}
          </p>
        )}
      </div>
      <div className="field">
        <label htmlFor={`${idPrefix}-parent`}>Parent tag</label>
        <select
          id={`${idPrefix}-parent`}
          value={draft.parentId}
          disabled={disabled}
          aria-invalid={parentError ? true : undefined}
          aria-describedby={parentError ? `${idPrefix}-parent-error` : undefined}
          onChange={(event) => {
            onChange({ ...draft, parentId: event.target.value });
          }}
        >
          <option value="">None (top level)</option>
          {parents.map((parent) => (
            <option key={parent.id} value={parent.id}>
              {pathLabel(allTags, parent)}
            </option>
          ))}
        </select>
        {parentError && (
          <p id={`${idPrefix}-parent-error`} className="field-error">
            {parentError.join(' ')}
          </p>
        )}
      </div>
      <div className="field">
        <label htmlFor={`${idPrefix}-color`}>Color</label>
        <input
          id={`${idPrefix}-color`}
          type="color"
          value={draft.color}
          disabled={disabled}
          aria-invalid={colorError ? true : undefined}
          aria-describedby={colorError ? `${idPrefix}-color-error` : undefined}
          onChange={(event) => {
            onChange({ ...draft, color: event.target.value });
          }}
        />
        {colorError && (
          <p id={`${idPrefix}-color-error`} className="field-error">
            {colorError.join(' ')}
          </p>
        )}
      </div>
    </div>
  );
}
