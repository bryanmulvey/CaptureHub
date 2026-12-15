import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it, vi } from 'vitest';
import { signedIn } from '../auth/testing';
import { createTestRouter } from '../router';
import { fakeTags, makeTag, tagFailed, tagOk } from '../tags/testing';
import type { Tag, TagsClient } from '../tags/tagsClient';
import { NO_FILTER, type Note, type NotesClient } from './notesClient';
import { failed, fakeNotes, makeNote, makeSummary, NOTE_ID, ok, page } from './testing';

const work = makeTag({ id: 'work', name: 'work' });
const repairs = makeTag({ id: 'repairs', name: 'repairs', parentId: 'work', color: '#aa0000' });
const home = makeTag({ id: 'home', name: 'home' });
const tree = [work, repairs, home];

function renderAt(path: string, notes: NotesClient, tags: Tag[] | TagsClient = tree) {
  const client = Array.isArray(tags) ? fakeTags(tags) : tags;
  const router = createTestRouter([path], signedIn, notes, client);
  render(<RouterProvider router={router} />);
  return { router, tags: client };
}

describe('choosing tags for a note', () => {
  it('lists the tags in tree order and creates the note with the ones that were ticked', async () => {
    const create = vi.fn(() => Promise.resolve(ok(makeNote({ id: 'new-id' }))));
    renderAt('/notes/new', fakeNotes({ create }));

    const group = await screen.findByRole('group', { name: 'Tags' });
    expect((await within(group).findAllByRole('checkbox')).map((box) => box.closest('label')?.textContent)).toEqual([
      'work',
      'repairs (under work)',
      'home',
    ]);

    await userEvent.type(screen.getByLabelText('Note text'), 'fix the gutter');
    await userEvent.click(within(group).getByRole('checkbox', { name: /^repairs/ }));
    await userEvent.click(within(group).getByRole('checkbox', { name: 'home' }));
    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));

    expect(create).toHaveBeenCalledWith({ title: null, body: 'fix the gutter', tagIds: ['repairs', 'home'] }, expect.any(String));
  });

  it('does not send tagIds for a new note with no tags', async () => {
    const create = vi.fn(() => Promise.resolve(ok(makeNote({ id: 'new-id' }))));
    renderAt('/notes/new', fakeNotes({ create }));

    await userEvent.type(await screen.findByLabelText('Note text'), 'plain');
    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));

    expect(create).toHaveBeenCalledWith({ title: null, body: 'plain' }, expect.any(String));
  });

  it('shows the tags a note already has as ticked, and treats them as saved', async () => {
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get: vi.fn(() => Promise.resolve(ok(makeNote({ tags: [work, home] })))) }));

    const group = await screen.findByRole('group', { name: 'Tags' });
    await waitFor(() => {
      expect(within(group).getByRole('checkbox', { name: 'work' })).toBeChecked();
    });
    expect(within(group).getByRole('checkbox', { name: 'home' })).toBeChecked();
    expect(within(group).getByRole('checkbox', { name: /^repairs/ })).not.toBeChecked();
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled();
  });

  it('counts a changed tag as an unsaved change and saves only the tags, replacing the whole set, with the loaded version', async () => {
    const update = vi.fn(() => Promise.resolve(ok(makeNote({ tags: [work], version: 2 }))));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get: vi.fn(() => Promise.resolve(ok(makeNote({ tags: [work, home] })))), update }));

    const group = await screen.findByRole('group', { name: 'Tags' });
    await waitFor(() => {
      expect(within(group).getByRole('checkbox', { name: 'home' })).toBeChecked();
    });
    await userEvent.click(within(group).getByRole('checkbox', { name: 'home' }));
    expect(screen.getByText('Unsaved changes')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(update).toHaveBeenCalledWith(NOTE_ID, { tagIds: ['work'] }, 1);
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled();
  });

  it('can remove the last tag: an empty set is sent, not left out', async () => {
    const update = vi.fn(() => Promise.resolve(ok(makeNote({ tags: [], version: 2 }))));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get: vi.fn(() => Promise.resolve(ok(makeNote({ tags: [home] })))), update }));

    const box = await screen.findByRole('checkbox', { name: 'home' });
    await waitFor(() => {
      expect(box).toBeChecked();
    });
    await userEvent.click(box);
    await userEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(update).toHaveBeenCalledWith(NOTE_ID, { tagIds: [] }, 1);
  });

  it('keeps the tags of a note in the trash fixed', async () => {
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get: vi.fn(() => Promise.resolve(ok(makeNote({ status: 'trash', tags: [home] })))) }));

    const box = await screen.findByRole('checkbox', { name: 'home' });
    expect(box).toBeDisabled();
  });

  it('shows a tag error from the server under the tags and reloads the tag list', async () => {
    const update = vi.fn(() => Promise.resolve(failed<Note>({ kind: 'validation', fieldErrors: { tagIds: ['One or more tags do not exist.'] } })));
    const { tags } = renderAt(`/notes/${NOTE_ID}`, fakeNotes({ update }));

    await userEvent.click(await screen.findByRole('checkbox', { name: 'home' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(await screen.findByText('One or more tags do not exist.')).toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Tags' })).toHaveAccessibleDescription('One or more tags do not exist.');
    await waitFor(() => {
      expect(tags.listAll).toHaveBeenCalledTimes(2);
    });
  });

  it('sends the tag change with “keep my version” after a conflict, and nothing about tags when only the text changed', async () => {
    const update = vi
      .fn()
      .mockResolvedValueOnce(failed({ kind: 'stale' }))
      .mockResolvedValue(ok(makeNote({ version: 6, tags: [home] })));
    const get = vi
      .fn()
      .mockResolvedValueOnce(ok(makeNote({ version: 1 })))
      .mockResolvedValue(ok(makeNote({ version: 5, body: 'changed elsewhere' })));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get, update }));

    await userEvent.click(await screen.findByRole('checkbox', { name: 'home' }));
    await userEvent.click(screen.getByRole('button', { name: 'Save changes' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Keep my version' }));

    expect(update).toHaveBeenLastCalledWith(NOTE_ID, { title: 'Plans', body: 'first draft', tagIds: ['home'] }, 5);
  });

  it('says what to do when there are no tags yet, and offers a retry when the tags cannot be loaded, without blocking the note', async () => {
    const empty = renderAt('/notes/new', fakeNotes(), []);
    expect(await screen.findByText(/You have no tags yet\./)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Create tags' })).toHaveAttribute('href', '/tags');
    expect(empty.tags.listAll).toHaveBeenCalled();
  });

  it('offers a retry when the tags cannot be loaded and still lets the note be written', async () => {
    const listAll = vi
      .fn<TagsClient['listAll']>()
      .mockResolvedValueOnce(tagFailed({ kind: 'network' }))
      .mockResolvedValue(tagOk(tree));
    renderAt('/notes/new', fakeNotes(), fakeTags([], { listAll }));

    expect(await screen.findByText(/Could not load your tags/)).toBeInTheDocument();
    expect(screen.getByLabelText('Note text')).toBeEnabled();
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByRole('checkbox', { name: 'home' })).toBeInTheDocument();
  });
});

describe('tags on the note list', () => {
  it('shows each note’s tags as text, in a list of their own', async () => {
    const list = vi.fn(() => Promise.resolve(ok(page([makeSummary({ id: 'a', title: 'Gutter', tags: [work, repairs] })]))));
    renderAt('/inbox', fakeNotes({ list }));

    const chips = await screen.findByRole('list', { name: 'Tags' });
    expect(within(chips).getAllByRole('listitem').map((item) => item.textContent)).toEqual(['work', 'repairs']);
  });
});

describe('filtering the note list by tag', () => {
  const emptyList = () => vi.fn<NotesClient['list']>(() => Promise.resolve(ok(page([]))));

  it('starts unfiltered and collapsed', async () => {
    const list = emptyList();
    renderAt('/inbox', fakeNotes({ list }));

    await screen.findByText('Nothing in your inbox yet.');
    expect(list).toHaveBeenCalledWith('active', null, NO_FILTER);
    expect(screen.getByText('Filter by tag').closest('details')).not.toHaveAttribute('open');
  });

  it('asks the server for the ticked tags, keeps the choice in the address, and says when nothing matches', async () => {
    const list = emptyList();
    const { router } = renderAt('/inbox', fakeNotes({ list }));

    await userEvent.click(await screen.findByText('Filter by tag'));
    await userEvent.click(await screen.findByRole('checkbox', { name: 'home' }));

    expect(await screen.findByText('No notes match this filter.')).toBeInTheDocument();
    expect(list).toHaveBeenLastCalledWith('active', null, { tagIds: ['home'], tagMode: 'all', includeDescendants: false });
    expect(router.state.location.search).toBe('?tag=home');
    expect(screen.getByText('Filter by tag (1 selected)')).toBeInTheDocument();
  });

  it('stays open when the last ticked tag is unticked', async () => {
    renderAt('/inbox', fakeNotes({ list: emptyList() }));

    await userEvent.click(await screen.findByText('Filter by tag'));
    await userEvent.click(await screen.findByRole('checkbox', { name: 'home' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'home' }));

    expect(screen.getByText('Filter by tag').closest('details')).toHaveAttribute('open');
    expect(screen.getByRole('checkbox', { name: 'home' })).not.toBeChecked();
  });

  it('switches between all and any, and between exact tags and their children, and remembers both in the address', async () => {
    const list = emptyList();
    const { router } = renderAt('/inbox', fakeNotes({ list }));

    await userEvent.click(await screen.findByText('Filter by tag'));
    await userEvent.click(await screen.findByRole('checkbox', { name: 'work' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'home' }));
    await userEvent.click(screen.getByRole('radio', { name: 'Notes with any of them' }));
    await userEvent.click(screen.getByRole('checkbox', { name: 'Also count the tags below each selected tag' }));

    await waitFor(() => {
      expect(list).toHaveBeenLastCalledWith('active', null, { tagIds: ['work', 'home'], tagMode: 'any', includeDescendants: true });
    });
    expect(router.state.location.search).toBe('?tag=work&tag=home&match=any&children=1');
  });

  it('opens already filtered from the address, passes the filter with every page, and clears it with one button', async () => {
    const list = vi
      .fn()
      .mockResolvedValueOnce(ok(page([makeSummary({ id: 'a', title: 'A' })], 'cursor-1')))
      .mockResolvedValueOnce(ok(page([makeSummary({ id: 'b', title: 'B' })])))
      .mockResolvedValue(ok(page([makeSummary({ id: 'c', title: 'C' })])));
    const { router } = renderAt('/inbox?tag=work&tag=home&match=any&children=1', fakeNotes({ list }));

    const filter = { tagIds: ['work', 'home'], tagMode: 'any', includeDescendants: true };
    expect(await screen.findByText('Filter by tag (2 selected)')).toBeInTheDocument();
    expect(screen.getByText('Filter by tag (2 selected)').closest('details')).toHaveAttribute('open');
    await screen.findByRole('link', { name: 'A' });
    await userEvent.click(screen.getByRole('button', { name: 'Load more' }));
    await screen.findByRole('link', { name: 'B' });
    expect(list).toHaveBeenNthCalledWith(1, 'active', null, filter);
    expect(list).toHaveBeenNthCalledWith(2, 'active', 'cursor-1', filter);

    await userEvent.click(screen.getByRole('button', { name: 'Clear filter' }));

    await screen.findByRole('link', { name: 'C' });
    expect(list).toHaveBeenLastCalledWith('active', null, NO_FILTER);
    expect(router.state.location.search).toBe('');
  });

  it('follows the address when something else changes it: the Inbox link in the navigation clears a filter', async () => {
    const list = emptyList();
    const { router } = renderAt('/inbox?tag=home', fakeNotes({ list }));
    await screen.findByText('Filter by tag (1 selected)');

    await userEvent.click(within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Inbox' }));

    expect(await screen.findByText('Filter by tag')).toBeInTheDocument();
    expect(router.state.location.search).toBe('');
    expect(list).toHaveBeenLastCalledWith('active', null, NO_FILTER);
    expect(screen.getByRole('checkbox', { name: 'home' })).not.toBeChecked();
  });

  it('follows the browser’s back button to the earlier filter', async () => {
    const list = emptyList();
    const { router } = renderAt('/inbox?tag=home', fakeNotes({ list }));
    await screen.findByText('Filter by tag (1 selected)');
    await router.navigate('/inbox?tag=work&match=any');
    await screen.findByText('Filter by tag (1 selected)');
    expect(list).toHaveBeenLastCalledWith('active', null, { tagIds: ['work'], tagMode: 'any', includeDescendants: false });

    await router.navigate(-1);

    await waitFor(() => {
      expect(list).toHaveBeenLastCalledWith('active', null, { tagIds: ['home'], tagMode: 'all', includeDescendants: false });
    });
    expect(screen.getByRole('radio', { name: 'Notes with all of them' })).toBeChecked();
  });

  it('keeps a lone “any” choice made before any tag is ticked', async () => {
    const list = emptyList();
    const { router } = renderAt('/inbox', fakeNotes({ list }));

    await userEvent.click(await screen.findByText('Filter by tag'));
    await userEvent.click(await screen.findByRole('radio', { name: 'Notes with any of them' }));

    expect(screen.getByRole('radio', { name: 'Notes with any of them' })).toBeChecked();
    expect(router.state.location.search).toBe('?match=any');
  });

  it('applies to the archive and the trash too', async () => {
    const list = emptyList();
    renderAt('/trash?tag=home', fakeNotes({ list }));

    await screen.findByText('No notes match this filter.');
    expect(list).toHaveBeenCalledWith('trash', null, { tagIds: ['home'], tagMode: 'all', includeDescendants: false });
  });

  it('ignores an unknown match value, repeated tags and more tags than the server accepts', async () => {
    const list = emptyList();
    const many = Array.from({ length: 120 }, (_, index) => `tag=t${String(index)}`).join('&');
    renderAt(`/inbox?tag=home&tag=home&match=sideways&children=yes&${many}`, fakeNotes({ list }));

    await screen.findByText('No notes match this filter.');
    const filter = list.mock.calls[0]?.[2];
    expect(filter?.tagIds).toHaveLength(100);
    expect(filter?.tagIds[0]).toBe('home');
    expect(filter?.tagMode).toBe('all');
    expect(filter?.includeDescendants).toBe(false);
  });

  it('explains a filter that names a deleted tag, and clears it on request', async () => {
    const list = vi
      .fn()
      .mockResolvedValueOnce(failed({ kind: 'validation', fieldErrors: { tagIds: ['One or more tags do not exist.'] } }))
      .mockResolvedValue(ok(page([makeSummary({ id: 'a', title: 'Everything' })])));
    const { router } = renderAt('/inbox?tag=deleted-one', fakeNotes({ list }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not apply the tag filter: one of the tags no longer exists.');
    await userEvent.click(within(screen.getByRole('alert')).getByRole('button', { name: 'Clear filter' }));

    await screen.findByRole('link', { name: 'Everything' });
    expect(router.state.location.search).toBe('');
  });

  it('says so when there are no tags to filter by', async () => {
    renderAt('/inbox', fakeNotes({ list: emptyList() }), []);

    await userEvent.click(await screen.findByText('Filter by tag'));

    expect(await screen.findByText(/You have no tags yet\./)).toBeInTheDocument();
  });
});
