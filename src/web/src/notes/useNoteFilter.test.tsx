import { act, renderHook, waitFor } from '@testing-library/react';
import type { ReactNode } from 'react';
import { MemoryRouter, useNavigate } from 'react-router';
import { describe, expect, it } from 'vitest';
import { NO_FILTER, type NoteFilter } from './notesClient';
import { filterOf, paramsOf, useNoteFilter } from './useNoteFilter';

const at = (path: string) =>
  function Wrapper({ children }: { children: ReactNode }) {
    return <MemoryRouter initialEntries={[path]}>{children}</MemoryRouter>;
  };

describe('note filter address', () => {
  it('reads and writes the same form, ignoring repeats, unknown modes and anything past the server’s limit', () => {
    const filter: NoteFilter = { tagIds: ['a', 'b'], tagMode: 'any', includeDescendants: true };
    expect(paramsOf(filter).toString()).toBe('tag=a&tag=b&match=any&children=1');
    expect(filterOf(paramsOf(filter))).toEqual(filter);
    expect(paramsOf(NO_FILTER).toString()).toBe('');
    expect(filterOf(new URLSearchParams('tag=a&tag=a&match=x&children=0'))).toEqual({ tagIds: ['a'], tagMode: 'all', includeDescendants: false });
    expect(filterOf(new URLSearchParams(Array.from({ length: 150 }, (_, i) => `tag=t${String(i)}`).join('&'))).tagIds).toHaveLength(100);
  });

  it('follows an address it did not write, including one it once wrote, after a change that moved nothing', async () => {
    const { result } = renderHook(() => ({ filter: useNoteFilter(), navigate: useNavigate() }), { wrapper: at('/inbox?tag=home') });

    act(() => {
      result.current.filter[1](result.current.filter[0]); // the address would not change: nothing may be left waiting to "come back"
    });
    act(() => {
      void result.current.navigate('/inbox?tag=work');
    });
    await waitFor(() => {
      expect(result.current.filter[0].tagIds).toEqual(['work']);
    });
    act(() => {
      void result.current.navigate('/inbox?tag=home');
    });

    await waitFor(() => {
      expect(result.current.filter[0].tagIds).toEqual(['home']);
    });
  });

  it('updates at once when the page changes the filter, and the address follows', async () => {
    const { result } = renderHook(() => useNoteFilter(), { wrapper: at('/inbox') });

    act(() => {
      result.current[1]({ tagIds: ['x'], tagMode: 'all', includeDescendants: false });
    });

    expect(result.current[0].tagIds).toEqual(['x']);
    await waitFor(() => {
      expect(result.current[0].tagIds).toEqual(['x']);
    });
  });
});
