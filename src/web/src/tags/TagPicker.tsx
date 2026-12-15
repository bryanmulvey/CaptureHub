import { Link } from 'react-router';
import { describeTagFailure } from './format';
import { tagFailureOf, useTagList } from './TagsProvider';
import { TagChip } from './TagChip';
import { parentPathLabel, rowsOf } from './tree';

/** The tags a note carries, chosen from the owner's whole tree. Checkboxes keep every choice visible and work with a keyboard alone. */
export function TagPicker({
  selected,
  onChange,
  disabled,
  errors,
}: {
  selected: readonly string[];
  onChange: (tagIds: string[]) => void;
  disabled: boolean;
  errors?: string[] | undefined;
}) {
  const list = useTagList();
  const tags = list.data;

  function toggle(id: string, checked: boolean) {
    onChange(checked ? [...selected, id] : selected.filter((existing) => existing !== id));
  }

  return (
    <fieldset className="tag-picker" aria-describedby={errors ? 'note-tags-error' : undefined}>
      <legend>Tags</legend>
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
          You have no tags yet. <Link to="/tags">Create tags</Link> to organise your notes.
        </p>
      )}
      {tags && tags.length > 0 && (
        <ul className="tag-options">
          {rowsOf(tags).map(({ tag, depth }) => (
            <li key={tag.id} style={{ paddingInlineStart: `${String((depth - 1) * 1.5)}rem` }}>
              <label>
                <input
                  type="checkbox"
                  checked={selected.includes(tag.id)}
                  disabled={disabled}
                  onChange={(event) => {
                    toggle(tag.id, event.target.checked);
                  }}
                />
                <TagChip tag={tag} />
                {depth > 1 && (
                  <>
                    {' '}
                    <span className="visually-hidden">(under {parentPathLabel(tags, tag)})</span>
                  </>
                )}
              </label>
            </li>
          ))}
        </ul>
      )}
      {errors && (
        <p id="note-tags-error" className="field-error">
          {errors.join(' ')}
        </p>
      )}
    </fieldset>
  );
}
