import { useState } from 'react';
import { Link } from 'react-router';
import { NO_FILTER, type NoteFilter } from '../notes/notesClient';
import { describeTagFailure } from './format';
import { TagChip } from './TagChip';
import { tagFailureOf, useTagList } from './TagsProvider';
import { rowsOf } from './tree';

/**
 * Narrows a note list to notes that carry the chosen tags. It is a native `<details>` disclosure (keyboard and screen reader
 * support for free). It opens by itself when a filter becomes active, so the filter in force is never hidden, but it never closes
 * by itself: unticking the last tag must not collapse the panel under the person using it.
 */
export function TagFilter({ filter, onChange }: { filter: NoteFilter; onChange: (filter: NoteFilter) => void }) {
  const list = useTagList();
  const tags = list.data;
  const active = filter.tagIds.length > 0;
  const [open, setOpen] = useState(active);
  const [wasActive, setWasActive] = useState(active);
  if (active !== wasActive) {
    // A filter that has just become active (for example from a link or the back button) opens the panel; going inactive leaves it as it is.
    setWasActive(active);
    if (active) setOpen(true);
  }

  function toggle(id: string, checked: boolean) {
    const tagIds = checked ? [...filter.tagIds, id] : filter.tagIds.filter((existing) => existing !== id);
    onChange({ ...filter, tagIds });
  }

  return (
    <details
      className="tag-filter"
      open={open}
      onToggle={(event) => {
        setOpen(event.currentTarget.open);
      }}
    >
      <summary>{active ? `Filter by tag (${String(filter.tagIds.length)} selected)` : 'Filter by tag'}</summary>
      <div className="tag-filter-body">
        {list.isPending && <p className="muted">Loading tags…</p>}
        {list.isError && (
          <p className="muted">
            {describeTagFailure(tagFailureOf(list.error), 'load your tags')}{' '}
            <button type="button" onClick={() => void list.refetch()}>
              Try again
            </button>
          </p>
        )}
        {tags && tags.length === 0 && (
          <p className="muted">
            You have no tags yet. <Link to="/tags">Create tags</Link> to filter by them.
          </p>
        )}
        {tags && tags.length > 0 && (
          <>
            <fieldset>
              <legend>Show notes tagged</legend>
              <ul className="tag-options">
                {rowsOf(tags).map(({ tag, depth }) => (
                  <li key={tag.id} style={{ paddingInlineStart: `${String((depth - 1) * 1.5)}rem` }}>
                    <label>
                      <input
                        type="checkbox"
                        checked={filter.tagIds.includes(tag.id)}
                        onChange={(event) => {
                          toggle(tag.id, event.target.checked);
                        }}
                      />
                      <TagChip tag={tag} />
                    </label>
                  </li>
                ))}
              </ul>
            </fieldset>
            <fieldset>
              <legend>When more than one tag is selected</legend>
              <label>
                <input
                  type="radio"
                  name="tag-match"
                  checked={filter.tagMode === 'all'}
                  onChange={() => {
                    onChange({ ...filter, tagMode: 'all' });
                  }}
                />
                Notes with all of them
              </label>
              <label>
                <input
                  type="radio"
                  name="tag-match"
                  checked={filter.tagMode === 'any'}
                  onChange={() => {
                    onChange({ ...filter, tagMode: 'any' });
                  }}
                />
                Notes with any of them
              </label>
            </fieldset>
            <label>
              <input
                type="checkbox"
                checked={filter.includeDescendants}
                onChange={(event) => {
                  onChange({ ...filter, includeDescendants: event.target.checked });
                }}
              />
              Also count the tags below each selected tag
            </label>
          </>
        )}
        {active && (
          <p>
            <button
              type="button"
              onClick={() => {
                onChange(NO_FILTER);
              }}
            >
              Clear filter
            </button>
          </p>
        )}
      </div>
    </details>
  );
}
