import type { Tag } from './tagsClient';

/** Spec 04: a tag tree is at most five levels deep, and an owner has at most 500 tags. The server enforces both; the UI uses them to offer only choices that can succeed. */
export const MAX_DEPTH = 5;
export const MAX_TAGS = 500;

export interface TagRow {
  tag: Tag;
  /** 1 for a top-level tag. */
  depth: number;
}

function indexOf(tags: readonly Tag[]): Map<string, Tag> {
  return new Map(tags.map((tag) => [tag.id, tag]));
}

function childrenOf(tags: readonly Tag[]): Map<string | null, Tag[]> {
  const children = new Map<string | null, Tag[]>();
  for (const tag of tags) {
    const siblings = children.get(tag.parentId);
    if (siblings) siblings.push(tag);
    else children.set(tag.parentId, [tag]);
  }
  return children;
}

/** The levels above a tag, itself included. A parent that is not in the list (or a loop in damaged data) ends the walk. */
function ancestry(byId: ReadonlyMap<string, Tag>, tag: Tag): Tag[] {
  const chain: Tag[] = [tag];
  const seen = new Set([tag.id]);
  let parentId = tag.parentId;
  while (parentId !== null && !seen.has(parentId)) {
    const parent = byId.get(parentId);
    if (!parent) break;
    chain.unshift(parent);
    seen.add(parent.id);
    parentId = parent.parentId;
  }
  return chain;
}

/** Every tag with its level, in the order given (the API returns tags parents-first). */
export function rowsOf(tags: readonly Tag[]): TagRow[] {
  const byId = indexOf(tags);
  return tags.map((tag) => ({ tag, depth: ancestry(byId, tag).length }));
}

/** "Work / Projects / Alpha": the whole path, so two tags with the same name in different places can be told apart. */
export function pathLabel(tags: readonly Tag[], tag: Tag): string {
  return ancestry(indexOf(tags), tag)
    .map((part) => part.name)
    .join(' / ');
}

/** Where a tag sits: "Work / Projects" for "Alpha" in that place; empty for a top-level tag. */
export function parentPathLabel(tags: readonly Tag[], tag: Tag): string {
  return ancestry(indexOf(tags), tag)
    .slice(0, -1)
    .map((part) => part.name)
    .join(' / ');
}

/** The ids of every tag below `id`, at any depth. `id` itself is not included. */
export function descendantIds(tags: readonly Tag[], id: string): Set<string> {
  const children = childrenOf(tags);
  const found = new Set<string>();
  const pending = [id];
  for (let next = pending.pop(); next !== undefined; next = pending.pop()) {
    for (const child of children.get(next) ?? []) {
      if (!found.has(child.id) && child.id !== id) {
        found.add(child.id);
        pending.push(child.id);
      }
    }
  }
  return found;
}

/** Levels in the subtree under `id`, `id` included: 1 for a tag with no children. */
function heightOf(children: ReadonlyMap<string | null, Tag[]>, id: string, guard = new Set<string>()): number {
  if (guard.has(id)) return 1;
  guard.add(id);
  let tallest = 0;
  for (const child of children.get(id) ?? []) tallest = Math.max(tallest, heightOf(children, child.id, guard));
  return tallest + 1;
}

/**
 * The tags `tag` may be placed under: not itself, not anything below it, and not a place so deep that the tag and its own
 * children would pass the depth limit. Pass `null` for a tag that is about to be created (it has no children yet).
 */
export function eligibleParents(tags: readonly Tag[], tag: Tag | null): Tag[] {
  const byId = indexOf(tags);
  const below = tag ? descendantIds(tags, tag.id) : new Set<string>();
  const height = tag ? heightOf(childrenOf(tags), tag.id) : 1;
  return tags.filter((candidate) => {
    if (tag && (candidate.id === tag.id || below.has(candidate.id))) return false;
    return ancestry(byId, candidate).length + height <= MAX_DEPTH;
  });
}
