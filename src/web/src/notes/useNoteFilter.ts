import { useCallback, useEffect, useRef, useState } from 'react';
import { useSearchParams } from 'react-router';
import type { NoteFilter } from './notesClient';

/** The most tags the server accepts in one filter (spec 06). A longer address is cut rather than rejected. */
const MAX_FILTER_TAGS = 100;

/** `?tag=…&tag=…&match=any&children=1` */
export function filterOf(params: URLSearchParams): NoteFilter {
  return {
    tagIds: [...new Set(params.getAll('tag'))].slice(0, MAX_FILTER_TAGS),
    tagMode: params.get('match') === 'any' ? 'any' : 'all',
    includeDescendants: params.get('children') === '1',
  };
}

export function paramsOf(filter: NoteFilter): URLSearchParams {
  const params = new URLSearchParams();
  for (const id of filter.tagIds) params.append('tag', id);
  if (filter.tagMode === 'any') params.set('match', 'any');
  if (filter.includeDescendants) params.set('children', '1');
  return params;
}

const same = (a: NoteFilter, b: NoteFilter) =>
  a.tagMode === b.tagMode && a.includeDescendants === b.includeDescendants && a.tagIds.length === b.tagIds.length && a.tagIds.every((id, index) => id === b.tagIds[index]);

/**
 * The tag filter of a note list. It lives in the address, so it survives a reload and can be shared as a link, but the page
 * holds its own copy as well: a checkbox must change the moment it is clicked, not when the navigation it causes has been
 * committed (a controlled input that waits for the address would flicker back first). Changes made elsewhere (a link, the
 * browser's back button, the Inbox link in the navigation bar) are adopted; the page's own changes coming back are not.
 */
export function useNoteFilter(): [NoteFilter, (next: NoteFilter) => void] {
  const [params, setParams] = useSearchParams();
  const address = params.toString();
  const [filter, setFilter] = useState(() => filterOf(params));
  // Addresses this page has written and not yet seen come back, oldest first.
  const written = useRef<string[]>([]);

  useEffect(() => {
    const index = written.current.indexOf(address);
    if (index >= 0) {
      written.current.splice(0, index + 1);
      return;
    }
    const fromAddress = filterOf(new URLSearchParams(address));
    setFilter((current) => (same(current, fromAddress) ? current : fromAddress));
  }, [address]);

  const change = useCallback(
    (next: NoteFilter) => {
      setFilter(next);
      const nextAddress = paramsOf(next).toString();
      const latest = written.current.at(-1) ?? address;
      if (nextAddress === latest) return; // no navigation will follow, so nothing is waiting to come back
      written.current.push(nextAddress);
      setParams(paramsOf(next), { replace: true });
    },
    [address, setParams],
  );

  return [filter, change];
}
