import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it, vi } from 'vitest';
import type { AuthClient, AuthResult, Session } from '../auth/authClient';
import { createTestRouter } from '../router';
import { failed, fakeNotes, makeNote, makeSummary, NOTE_ID, ok, page } from './testing';
import type { Note, NotesClient } from './notesClient';

const alice: Session = { ownerId: '3f2504e0-4f89-11d3-9a0c-0305e82c3301', username: 'alice', csrfToken: 't' };
const signedIn: AuthClient = {
  getSession: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session | null>),
  login: () => Promise.resolve({ ok: true, value: alice } as AuthResult<Session>),
  logout: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
  changePassword: () => Promise.resolve({ ok: true, value: null } as AuthResult<null>),
};

const renderAt = (path: string, notes: NotesClient) => render(<RouterProvider router={createTestRouter([path], signedIn, notes)} />);

describe('inbox, archive and trash lists', () => {
  it('shows the inbox as a labelled list with titles, snippets, pins and a New note link', async () => {
    const notes = fakeNotes({
      list: vi.fn(() =>
        Promise.resolve(
          ok(page([makeSummary({ id: 'a', title: 'Pinned plan', pinned: true, snippet: 'do the thing' }), makeSummary({ id: 'b', title: null, snippet: 'no title here' })])),
        ),
      ),
    });
    renderAt('/inbox', notes);

    const list = await screen.findByRole('list', { name: 'Inbox notes' });
    const rows = within(list).getAllByRole('listitem');
    expect(rows).toHaveLength(2);
    expect(within(rows[0] as HTMLElement).getByRole('link', { name: 'Pinned plan' })).toHaveAttribute('href', '/notes/a');
    expect(within(rows[0] as HTMLElement).getByText('Pinned')).toBeInTheDocument(); // text, not just colour
    expect(within(rows[1] as HTMLElement).getByRole('link', { name: 'Untitled note' })).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'New note' })).toHaveAttribute('href', '/notes/new');
    expect(notes.list).toHaveBeenCalledWith('active', null);
  });

  it('says so when there is nothing yet', async () => {
    renderAt('/inbox', fakeNotes());
    expect(await screen.findByText('Nothing in your inbox yet.')).toBeInTheDocument();
  });

  it('loads further pages with the cursor and shows each note once even when pages overlap', async () => {
    const list = vi
      .fn()
      .mockResolvedValueOnce(ok(page([makeSummary({ id: 'a', title: 'A' }), makeSummary({ id: 'b', title: 'B' })], 'cursor-1')))
      .mockResolvedValueOnce(ok(page([makeSummary({ id: 'b', title: 'B' }), makeSummary({ id: 'c', title: 'C' })], null)));
    renderAt('/inbox', fakeNotes({ list }));

    await userEvent.click(await screen.findByRole('button', { name: 'Load more' }));

    await screen.findByRole('link', { name: 'C' });
    expect(screen.getAllByRole('link', { name: 'B' })).toHaveLength(1);
    expect(list).toHaveBeenLastCalledWith('active', 'cursor-1');
    expect(screen.queryByRole('button', { name: 'Load more' })).not.toBeInTheDocument();
  });

  it('offers a retry when the list cannot be loaded', async () => {
    const list = vi.fn().mockResolvedValueOnce(failed({ kind: 'network' })).mockResolvedValueOnce(ok(page([makeSummary({ title: 'Back again' })])));
    renderAt('/inbox', fakeNotes({ list }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load your notes. Check your connection and try again.');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));
    expect(await screen.findByRole('link', { name: 'Back again' })).toBeInTheDocument();
  });

  it('sends a signed-out visitor to the login form when the server says the session ended', async () => {
    renderAt('/inbox', fakeNotes({ list: () => Promise.resolve(failed({ kind: 'unauthenticated' })) }));
    expect(await screen.findByRole('heading', { name: 'Sign in to Capture Hub' })).toBeInTheDocument();
  });

  it('restores an archived note and announces it', async () => {
    const restore = vi.fn(() => Promise.resolve(ok(makeNote({ version: 3 }))));
    const list = vi
      .fn()
      .mockResolvedValueOnce(ok(page([makeSummary({ status: 'archived', version: 2 })])))
      .mockResolvedValueOnce(ok(page([])));
    renderAt('/archive', fakeNotes({ list, restore }));

    await userEvent.click(await screen.findByRole('button', { name: 'Restore' }));

    expect(restore).toHaveBeenCalledWith(NOTE_ID, 2); // with the version the list showed
    expect(await screen.findByText('Note restored to your inbox.')).toBeInTheDocument();
    expect(await screen.findByText('Nothing is archived.')).toBeInTheDocument();
  });

  it('deletes from the trash only after an explicit confirmation, and Cancel changes nothing', async () => {
    const purge = vi.fn(() => Promise.resolve(ok(null)));
    const list = vi
      .fn()
      .mockResolvedValueOnce(ok(page([makeSummary({ status: 'trash', version: 4, title: 'Old stuff' })])))
      .mockResolvedValue(ok(page([])));
    renderAt('/trash', fakeNotes({ list, purge }));

    await userEvent.click(await screen.findByRole('button', { name: 'Delete permanently…' }));
    const dialog = screen.getByRole('alertdialog', { name: 'Delete this note permanently?' });
    expect(screen.getByRole('button', { name: 'Cancel' })).toHaveFocus(); // the safe choice has focus
    expect(purge).not.toHaveBeenCalled();

    await userEvent.keyboard('{Escape}');
    expect(dialog).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Delete permanently…' })).toHaveFocus(); // focus returns to what opened it
    expect(purge).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole('button', { name: 'Delete permanently…' }));
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete permanently' }));
    expect(purge).toHaveBeenCalledWith(NOTE_ID, 4);
    expect(await screen.findByText('Note deleted permanently.')).toBeInTheDocument();
  });

  it('reloads the list instead of guessing when another device changed the note first', async () => {
    const restore = vi.fn(() => Promise.resolve(failed<ReturnType<typeof makeNote>>({ kind: 'stale' })));
    const list = vi.fn(() => Promise.resolve(ok(page([makeSummary({ status: 'archived', version: 2 })]))));
    renderAt('/archive', fakeNotes({ list, restore }));

    await userEvent.click(await screen.findByRole('button', { name: 'Restore' }));

    expect(await screen.findByText('Could not restore the note: the note was changed somewhere else.')).toBeInTheDocument();
    await waitFor(() => {
      expect(list.mock.calls.length).toBeGreaterThan(1);
    });
  });
});

describe('note editor', () => {
  it('creates a note with a title and text, then opens it', async () => {
    const create = vi.fn(() => Promise.resolve(ok(makeNote({ id: 'new-id', title: 'Groceries', body: 'milk' }))));
    const get = vi.fn(() => Promise.resolve(ok(makeNote({ id: 'new-id', title: 'Groceries', body: 'milk' }))));
    renderAt('/notes/new', fakeNotes({ create, get }));

    await userEvent.type(await screen.findByLabelText('Title (optional)'), 'Groceries');
    await userEvent.type(screen.getByLabelText('Note text'), 'milk');
    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));

    expect(create).toHaveBeenCalledWith({ title: 'Groceries', body: 'milk' }, expect.any(String));
    expect(await screen.findByRole('heading', { level: 1, name: 'Groceries' })).toBeInTheDocument();
    expect(get).toHaveBeenCalledWith('new-id');
  });

  it('keeps the same idempotency key when a failed save is retried unchanged, and a new one once the text changes', async () => {
    const create = vi
      .fn()
      .mockResolvedValueOnce(failed({ kind: 'network' }))
      .mockResolvedValueOnce(failed({ kind: 'network' }))
      .mockResolvedValue(ok(makeNote({ id: 'n2' })));
    renderAt('/notes/new', fakeNotes({ create }));
    await userEvent.type(await screen.findByLabelText('Note text'), 'one');

    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));
    expect(await screen.findByText('Could not save the note. Check your connection and try again.')).toBeInTheDocument();
    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));
    await userEvent.type(screen.getByLabelText('Note text'), ' more');
    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));

    const keys = create.mock.calls.map((call) => (call as unknown[])[1]);
    expect(keys[0]).toBe(keys[1]);
    expect(keys[2]).not.toBe(keys[0]);
  });

  it('shows field errors from the server next to the field and marks it invalid', async () => {
    const create = vi.fn(() => Promise.resolve(failed<Note>({ kind: 'validation', fieldErrors: { body: ['A note needs some text or a title.'] } })));
    renderAt('/notes/new', fakeNotes({ create }));
    await userEvent.type(await screen.findByLabelText('Title (optional)'), ' ');
    await userEvent.type(screen.getByLabelText('Note text'), 'x');
    await userEvent.click(screen.getByRole('button', { name: 'Create note' }));

    expect(await screen.findByText('A note needs some text or a title.')).toBeInTheDocument();
    expect(screen.getByLabelText('Note text')).toHaveAttribute('aria-invalid', 'true');
  });

  it('saves only the fields that changed, with the version it loaded, and shows the new version', async () => {
    const update = vi.fn(() => Promise.resolve(ok(makeNote({ body: 'first draft, edited', version: 2 }))));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ update }));

    const body = await screen.findByLabelText('Note text');
    await userEvent.type(body, ', edited');
    await userEvent.click(screen.getByRole('button', { name: 'Save changes' }));

    expect(update).toHaveBeenCalledWith(NOTE_ID, { body: 'first draft, edited' }, 1);
    expect(await screen.findByText('Saved.')).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Save changes' })).toBeDisabled(); // nothing unsaved any more
    expect(screen.getByText('2')).toBeInTheDocument(); // version in the metadata
  });

  it('saves with Ctrl+Enter from the text field', async () => {
    const update = vi.fn(() => Promise.resolve(ok(makeNote({ body: 'changed', version: 2 }))));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ update }));
    const body = await screen.findByLabelText('Note text');
    await userEvent.clear(body);
    await userEvent.type(body, 'changed');

    await userEvent.keyboard('{Control>}{Enter}{/Control}');

    expect(update).toHaveBeenCalledTimes(1);
  });

  it('previews Markdown without running scripts and blocks an unsafe link', async () => {
    const body = 'Read [this](javascript:alert(1)) <script>window.__pwned = true</script> and [that](https://example.com)';
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get: () => Promise.resolve(ok(makeNote({ body }))) }));

    await userEvent.click(await screen.findByRole('button', { name: 'Preview' }));

    const region = screen.getByRole('region', { name: 'Preview of the note' });
    expect(region.querySelector('script')).toBeNull();
    expect(within(region).queryByRole('link', { name: 'this' })).not.toBeInTheDocument();
    expect(within(region).getByRole('link', { name: 'that' })).toHaveAttribute('href', 'https://example.com');
    expect(screen.getByRole('button', { name: 'Edit' })).toHaveAttribute('aria-pressed', 'true');
  });

  describe('when someone else saved first (412)', () => {
    async function openConflict(update: NotesClient['update']) {
      const server = makeNote({ title: 'Plans', body: 'their edit', version: 2, updatedAt: '2026-03-02T09:00:00Z' });
      const get = vi.fn().mockResolvedValueOnce(ok(makeNote())).mockResolvedValue(ok(server));
      const notes = fakeNotes({ get, update });
      renderAt(`/notes/${NOTE_ID}`, notes);
      const body = await screen.findByLabelText('Note text');
      await userEvent.clear(body);
      await userEvent.type(body, 'my edit');
      await userEvent.click(screen.getByRole('button', { name: 'Save changes' }));
      await screen.findByRole('group', { name: 'Someone saved a different version' });
      return notes;
    }

    it('keeps the draft, shows both versions side by side and announces what happened', async () => {
      await openConflict(vi.fn(() => Promise.resolve(failed({ kind: 'stale' }))) as unknown as NotesClient['update']);

      expect(screen.getByLabelText('Saved version text')).toHaveTextContent('their edit');
      expect(screen.getByLabelText('Your version text')).toHaveTextContent('my edit');
      expect(screen.getByRole('heading', { name: 'Someone saved a different version' })).toHaveFocus();
      expect(screen.getByText(/Your changes are not saved yet/)).toBeInTheDocument();
    });

    it('"Keep my version" saves the draft on top of the version it just saw, never blindly', async () => {
      const update = vi
        .fn()
        .mockResolvedValueOnce(failed({ kind: 'stale' }))
        .mockResolvedValueOnce(ok(makeNote({ body: 'my edit', version: 3 })));
      await openConflict(update);

      await userEvent.click(screen.getByRole('button', { name: 'Keep my version' }));

      expect(update).toHaveBeenLastCalledWith(NOTE_ID, { title: 'Plans', body: 'my edit' }, 2);
      expect(await screen.findByText('Saved your version over the other change.')).toBeInTheDocument();
      expect(screen.queryByRole('group', { name: 'Someone saved a different version' })).not.toBeInTheDocument();
    });

    it('shows the newest version again instead of overwriting when it moved a second time', async () => {
      const update = vi.fn().mockResolvedValue(failed({ kind: 'stale' }));
      await openConflict(update);

      await userEvent.click(screen.getByRole('button', { name: 'Keep my version' }));

      await waitFor(() => {
        expect(update).toHaveBeenCalledTimes(2);
      });
      expect(screen.getByRole('group', { name: 'Someone saved a different version' })).toBeInTheDocument(); // still resolving
    });

    it('"Use the saved version" discards the draft and shows what the server has', async () => {
      await openConflict(vi.fn(() => Promise.resolve(failed({ kind: 'stale' }))) as unknown as NotesClient['update']);

      await userEvent.click(screen.getByRole('button', { name: 'Use the saved version' }));

      expect(screen.getByLabelText('Note text')).toHaveValue('their edit');
      expect(screen.getByText('Your unsaved changes were discarded. Showing the saved version.')).toBeInTheDocument();
    });
  });

  it('shows a trashed note read-only with Restore and a confirmed permanent delete, and no Save', async () => {
    const trashed = makeNote({ status: 'trash', version: 5, trashedAt: '2026-03-03T10:00:00Z' });
    const purge = vi.fn(() => Promise.resolve(ok(null)));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get: () => Promise.resolve(ok(trashed)), purge, list: () => Promise.resolve(ok(page([]))) }));

    expect(await screen.findByLabelText('Note text')).toHaveAttribute('readonly');
    expect(screen.queryByRole('button', { name: 'Save changes' })).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Restore' })).toBeInTheDocument();

    await userEvent.click(screen.getByRole('button', { name: 'Delete permanently…' }));
    expect(purge).not.toHaveBeenCalled();
    await userEvent.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete permanently' }));

    expect(purge).toHaveBeenCalledWith(NOTE_ID, 5);
    expect(await screen.findByRole('heading', { level: 1, name: 'Trash' })).toBeInTheDocument();
  });

  it('archives, pins and trashes with the current version and updates the visible state', async () => {
    const pinned = makeNote({ pinned: true, version: 2 });
    const update = vi.fn(() => Promise.resolve(ok(pinned)));
    const archive = vi.fn(() => Promise.resolve(ok(makeNote({ status: 'archived', version: 3 }))));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ update, archive }));

    await userEvent.click(await screen.findByRole('button', { name: 'Pin' }));
    expect(update).toHaveBeenCalledWith(NOTE_ID, { pinned: true }, 1);
    expect(await screen.findByRole('button', { name: 'Unpin' })).toHaveAttribute('aria-pressed', 'true');

    await userEvent.click(screen.getByRole('button', { name: 'Archive' }));
    expect(archive).toHaveBeenCalledWith(NOTE_ID, 2);
    expect(await screen.findByText('Note archived.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Pin' })).not.toBeInTheDocument(); // only active notes can be pinned
  });

  it('asks before leaving a page with unsaved changes and lets the person stay', async () => {
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ list: () => Promise.resolve(ok(page([]))) }));
    await userEvent.type(await screen.findByLabelText('Note text'), ' and more');

    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    const prompt = await screen.findByRole('alertdialog', { name: 'Leave without saving?' });
    await userEvent.click(within(prompt).getByRole('button', { name: 'Keep editing' }));

    expect(screen.getByLabelText('Note text')).toHaveValue('first draft and more');
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    await userEvent.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Leave and lose changes' }));
    expect(await screen.findByRole('heading', { level: 1, name: 'Inbox' })).toBeInTheDocument();
  });

  it('never shows a remembered copy of a note that changed since it was last open (regression: E2E found a stale archived copy after restoring from the list)', async () => {
    const archived = makeNote({ status: 'archived', version: 3, archivedAt: '2026-03-02T09:00:00Z' });
    const get = vi.fn().mockResolvedValueOnce(ok(archived)).mockResolvedValue(ok(makeNote({ status: 'active', version: 4 })));
    const update = vi.fn(() => Promise.resolve(ok(makeNote({ pinned: true, version: 5 }))));
    const list = vi.fn((view: string) =>
      Promise.resolve(ok(page([makeSummary({ status: view === 'active' ? 'active' : 'archived', version: view === 'active' ? 4 : 3 })]))),
    );
    const restore = vi.fn(() => Promise.resolve(ok(makeNote({ version: 4 }))));
    renderAt(`/notes/${NOTE_ID}`, fakeNotes({ get, list, restore, update }));

    expect(await screen.findByText('Archived')).toBeInTheDocument(); // first visit: it is archived
    await userEvent.click(screen.getByRole('link', { name: 'Back to the list' }));
    await userEvent.click(await screen.findByRole('button', { name: 'Restore' }));
    await screen.findByText('Note restored to your inbox.');
    await userEvent.click(screen.getByRole('link', { name: 'Inbox' }));
    await userEvent.click(await screen.findByRole('link', { name: 'Plans' }));

    await userEvent.click(await screen.findByRole('button', { name: 'Pin' })); // only an active note offers Pin
    expect(screen.queryByRole('button', { name: 'Restore' })).not.toBeInTheDocument();
    expect(update).toHaveBeenCalledWith(NOTE_ID, { pinned: true }, 4); // with the version the server has now, so no false conflict
  });

  it('says so when the note does not exist', async () => {
    renderAt('/notes/00000000-0000-4000-8000-000000000000', fakeNotes({ get: () => Promise.resolve(failed({ kind: 'not_found' })) }));
    expect(await screen.findByRole('heading', { name: 'Note not found' })).toBeInTheDocument();
  });
});
