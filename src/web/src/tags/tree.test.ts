import { describe, expect, it } from 'vitest';
import { makeTag } from './testing';
import { descendantIds, eligibleParents, MAX_DEPTH, parentPathLabel, pathLabel, rowsOf } from './tree';

// work
//   repairs
//     roof
//   plans
// home
const work = makeTag({ id: 'work', name: 'work' });
const repairs = makeTag({ id: 'repairs', name: 'repairs', parentId: 'work' });
const roof = makeTag({ id: 'roof', name: 'roof', parentId: 'repairs' });
const plans = makeTag({ id: 'plans', name: 'plans', parentId: 'work' });
const home = makeTag({ id: 'home', name: 'home' });
const all = [work, repairs, roof, plans, home];

describe('tag tree helpers', () => {
  it('gives each tag its level, keeping the order the API served', () => {
    expect(rowsOf(all).map((row) => [row.tag.id, row.depth])).toEqual([
      ['work', 1],
      ['repairs', 2],
      ['roof', 3],
      ['plans', 2],
      ['home', 1],
    ]);
  });

  it('writes the whole path so same-named tags in different places can be told apart', () => {
    expect(pathLabel(all, roof)).toBe('work / repairs / roof');
    expect(parentPathLabel(all, roof)).toBe('work / repairs');
    expect(parentPathLabel(all, work)).toBe('');
  });

  it('finds every tag below one, at any depth, and not the tag itself', () => {
    expect([...descendantIds(all, 'work')].sort()).toEqual(['plans', 'repairs', 'roof']);
    expect([...descendantIds(all, 'roof')]).toEqual([]);
  });

  it('never offers a tag itself or anything below it as its parent', () => {
    const options = eligibleParents(all, work).map((tag) => tag.id);
    expect(options).toEqual(['home']);
  });

  it('keeps a tag and its own children within the depth limit', () => {
    // A chain of MAX_DEPTH tags: the deepest cannot take a child, and a tag with children cannot move below the deepest levels.
    const chain = Array.from({ length: MAX_DEPTH }, (_, index) =>
      makeTag({ id: `l${String(index + 1)}`, name: `level ${String(index + 1)}`, parentId: index === 0 ? null : `l${String(index)}` }),
    );
    expect(eligibleParents(chain, null).map((tag) => tag.id)).toEqual(['l1', 'l2', 'l3', 'l4']);

    const loose = makeTag({ id: 'loose', name: 'loose' });
    const withChild = makeTag({ id: 'kid', name: 'kid', parentId: 'loose' });
    // `loose` (height 2) fits under levels 1-3 only.
    expect(eligibleParents([...chain, loose, withChild], loose).map((tag) => tag.id)).toEqual(['l1', 'l2', 'l3']);
  });

  it('survives damaged data: a parent that is missing or a loop does not hang or throw', () => {
    const orphan = makeTag({ id: 'orphan', name: 'orphan', parentId: 'gone' });
    const a = makeTag({ id: 'a', name: 'a', parentId: 'b' });
    const b = makeTag({ id: 'b', name: 'b', parentId: 'a' });
    expect(rowsOf([orphan, a, b]).map((row) => row.depth)).toEqual([1, 2, 2]);
    expect(descendantIds([a, b], 'a').has('b')).toBe(true);
    expect(eligibleParents([a, b], a)).toEqual([]);
  });
});
