import type { Tag } from './tagsClient';

/** A tag's colour is decoration: the name is always shown as text, so nothing depends on seeing the colour. */
export function TagChip({ tag }: { tag: Pick<Tag, 'name' | 'color'> }) {
  return (
    <span className="tag-chip">
      <span className="tag-swatch" style={{ backgroundColor: tag.color }} aria-hidden="true" />
      {tag.name}
    </span>
  );
}
