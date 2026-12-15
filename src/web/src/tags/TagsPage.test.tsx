import { fireEvent, render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it, vi } from 'vitest';
import { signedIn } from '../auth/testing';
import { fakeNotes } from '../notes/testing';
import { createTestRouter } from '../router';
import { fakeTags, makeTag, tagFailed, tagOk } from './testing';
import type { Tag, TagsClient } from './tagsClient';

const work = makeTag({ id: 'work', name: 'work', version: 3 });
const repairs = makeTag({ id: 'repairs', name: 'repairs', parentId: 'work', version: 2, color: '#aa0000' });
const roof = makeTag({ id: 'roof', name: 'roof', parentId: 'repairs' });
const home = makeTag({ id: 'home', name: 'home' });
const tree = [work, repairs, roof, home];

const renderTags = (tags: TagsClient) => render(<RouterProvider router={createTestRouter(['/tags'], signedIn, fakeNotes(), tags)} />);

async function openPage(tags: Tag[] = tree, overrides: Partial<TagsClient> = {}) {
  const client = fakeTags(tags, overrides);
  renderTags(client);
  await screen.findByRole('heading', { name: 'Tags' });
  return client;
}

describe('tags page', () => {
  it('lists the tree in order, with each tag’s level as text and its own edit and delete buttons', async () => {
    await openPage();

    const list = await screen.findByRole('list', { name: 'Tags' });
    const items = within(list).getAllByRole('listitem');
    expect(items.map((item) => item.textContent)).toEqual([
      'work, level 1Edit workDelete work…',
      'repairs, level 2Edit repairsDelete repairs…',
      'roof, level 3Edit roofDelete roof…',
      'home, level 1Edit homeDelete home…',
    ]);
    expect(within(items[1] as HTMLElement).getByRole('button', { name: 'Edit repairs' })).toBeInTheDocument();
    expect(within(items[1] as HTMLElement).getByRole('button', { name: 'Delete repairs…' })).toBeInTheDocument();
  });

  it('says so when there are no tags yet', async () => {
    await openPage([]);
    expect(await screen.findByText('You have no tags yet. Create one above.')).toBeInTheDocument();
  });

  it('offers a retry when the tags cannot be loaded, and loads them after it', async () => {
    const listAll = vi
      .fn<TagsClient['listAll']>()
      .mockResolvedValueOnce(tagFailed({ kind: 'network' }))
      .mockResolvedValue(tagOk([home]));
    renderTags(fakeTags([], { listAll }));

    expect(await screen.findByRole('alert')).toHaveTextContent('Could not load your tags. Check your connection and try again.');
    await userEvent.click(screen.getByRole('button', { name: 'Try again' }));

    expect(await screen.findByRole('button', { name: 'Edit home' })).toBeInTheDocument();
  });

  it('creates a tag under a chosen parent, announces it, refreshes the list and keeps the parent for the next one', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.type(screen.getByLabelText('Name'), 'kitchen');
    await user.selectOptions(screen.getByLabelText('Parent tag'), 'home');
    await user.click(screen.getByRole('button', { name: 'Create tag' }));

    expect(await screen.findByText('Tag “kitchen” created.')).toBeInTheDocument();
    expect(client.create).toHaveBeenCalledWith({ name: 'kitchen', parentId: 'home', color: '#64748b' }, expect.any(String));
    await waitFor(() => {
      expect(client.listAll).toHaveBeenCalledTimes(2);
    });
    expect(screen.getByLabelText('Name')).toHaveValue('');
    await waitFor(() => {
      expect(screen.getByLabelText('Name')).toHaveFocus();
    });
    expect(screen.getByLabelText('Parent tag')).toHaveValue('home');
  });

  it('sends a recoloured tag with the colour the owner picked', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.type(screen.getByLabelText('Name'), 'garden');
    fireEvent.change(screen.getByLabelText('Color'), { target: { value: '#00aa55' } });
    await user.click(screen.getByRole('button', { name: 'Create tag' }));

    await screen.findByText('Tag “garden” created.');
    expect(client.create).toHaveBeenCalledWith({ name: 'garden', parentId: null, color: '#00aa55' }, expect.any(String));
  });

  it('retries a create that got no answer with the same key, and a changed form with a new one', async () => {
    const user = userEvent.setup();
    const create = vi
      .fn<TagsClient['create']>()
      .mockResolvedValueOnce(tagFailed({ kind: 'network' }))
      .mockResolvedValueOnce(tagFailed({ kind: 'network' }))
      .mockResolvedValue(tagOk(makeTag({ id: 'n', name: 'garden!' })));
    await openPage(tree, { create });

    await user.type(screen.getByLabelText('Name'), 'garden');
    await user.click(screen.getByRole('button', { name: 'Create tag' }));
    await screen.findByText('Could not create the tag. Check your connection and try again.');
    await user.click(screen.getByRole('button', { name: 'Create tag' }));
    await waitFor(() => {
      expect(create).toHaveBeenCalledTimes(2);
    });
    await user.type(screen.getByLabelText('Name'), '!');
    await user.click(screen.getByRole('button', { name: 'Create tag' }));
    await screen.findByText('Tag “garden!” created.');

    const keys = create.mock.calls.map((call) => call[1]);
    expect(keys[0]).toBe(keys[1]);
    expect(keys[2]).not.toBe(keys[0]);
  });

  it('shows the server’s reason for a duplicate name, and keeps what was typed', async () => {
    const user = userEvent.setup();
    const create = vi.fn<TagsClient['create']>(() =>
      Promise.resolve(tagFailed({ kind: 'wrong_state', detail: 'A tag with this name already exists in that place.' })),
    );
    await openPage(tree, { create });

    await user.type(screen.getByLabelText('Name'), 'home');
    await user.click(screen.getByRole('button', { name: 'Create tag' }));

    expect(await screen.findByText('A tag with this name already exists in that place.')).toBeInTheDocument();
    expect(screen.getByLabelText('Name')).toHaveValue('home');
  });

  it('marks the field a validation error names and describes it', async () => {
    const user = userEvent.setup();
    const create = vi.fn<TagsClient['create']>(() =>
      Promise.resolve(tagFailed({ kind: 'validation', fieldErrors: { name: ['Use at most 64 characters.'] } })),
    );
    await openPage(tree, { create });

    await user.type(screen.getByLabelText('Name'), 'x');
    await user.click(screen.getByRole('button', { name: 'Create tag' }));

    const name = await screen.findByLabelText('Name');
    await waitFor(() => {
      expect(name).toHaveAttribute('aria-invalid', 'true');
    });
    expect(name).toHaveAccessibleDescription('Use at most 64 characters.');
  });

  it('does not offer a create form that cannot succeed when the owner is at the 500-tag limit', async () => {
    const many = Array.from({ length: 500 }, (_, index) => makeTag({ id: `t${String(index)}`, name: `tag ${String(index)}`, sortOrder: index }));
    await openPage(many);

    expect(await screen.findByText(/You have reached the limit of 500 tags/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Create tag' })).toBeDisabled();
  });

  it('edits a tag, sending only what changed and the version it last saw', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.click(await screen.findByRole('button', { name: 'Edit repairs' }));
    const form = screen.getByRole('form', { name: 'Edit repairs' });
    const name = within(form).getByLabelText('Name');
    await user.clear(name);
    await user.type(name, 'fixes');
    await user.click(within(form).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('Tag “fixes” saved.')).toBeInTheDocument();
    expect(client.update).toHaveBeenCalledWith('repairs', { name: 'fixes' }, 2);
  });

  it('moves a tag to the top level, and offers neither the tag nor its own children as a new parent', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.click(await screen.findByRole('button', { name: 'Edit repairs' }));
    const form = screen.getByRole('form', { name: 'Edit repairs' });
    const parent = within(form).getByLabelText('Parent tag');
    const offered = within(parent).getAllByRole('option').map((option) => option.textContent);
    expect(offered).toEqual(['None (top level)', 'work', 'home']);

    await user.selectOptions(parent, '');
    await user.click(within(form).getByRole('button', { name: 'Save' }));

    await screen.findByText(/saved\./);
    expect(client.update).toHaveBeenCalledWith('repairs', { parentId: null }, 2);
  });

  it('closes an edit that changed nothing without calling the server', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.click(await screen.findByRole('button', { name: 'Edit home' }));
    await user.click(within(screen.getByRole('form', { name: 'Edit home' })).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText('No changes to save.')).toBeInTheDocument();
    expect(client.update).not.toHaveBeenCalled();
    expect(screen.queryByRole('form', { name: 'Edit home' })).not.toBeInTheDocument();
  });

  it('cancels an edit with the button or Escape and leaves the tag alone', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.click(await screen.findByRole('button', { name: 'Edit home' }));
    await user.click(within(screen.getByRole('form', { name: 'Edit home' })).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('form', { name: 'Edit home' })).not.toBeInTheDocument();

    await user.click(screen.getByRole('button', { name: 'Edit home' }));
    await user.keyboard('{Escape}');
    expect(screen.queryByRole('form', { name: 'Edit home' })).not.toBeInTheDocument();
    expect(client.update).not.toHaveBeenCalled();
  });

  it('closes the edit and reloads the list when someone else changed the tag first', async () => {
    const user = userEvent.setup();
    const update = vi.fn<TagsClient['update']>(() => Promise.resolve(tagFailed({ kind: 'stale' })));
    const client = await openPage(tree, { update });

    await user.click(await screen.findByRole('button', { name: 'Edit home' }));
    const form = screen.getByRole('form', { name: 'Edit home' });
    await user.type(within(form).getByLabelText('Name'), 's');
    await user.click(within(form).getByRole('button', { name: 'Save' }));

    expect(await screen.findByText(/the tag was changed somewhere else/)).toBeInTheDocument();
    expect(screen.queryByRole('form', { name: 'Edit home' })).not.toBeInTheDocument();
    await waitFor(() => {
      expect(client.listAll).toHaveBeenCalledTimes(2);
    });
  });

  it('asks before deleting, says what happens to notes and child tags, and does nothing when cancelled', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    const trigger = await screen.findByRole('button', { name: 'Delete work…' });
    await user.click(trigger);

    const dialog = screen.getByRole('alertdialog', { name: 'Delete the tag “work”?' });
    expect(dialog).toHaveTextContent('It is removed from every note that has it.');
    expect(dialog).toHaveTextContent('The tags directly below it move up one level.');
    expect(within(dialog).getByRole('button', { name: 'Cancel' })).toHaveFocus();

    await user.click(within(dialog).getByRole('button', { name: 'Cancel' }));
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
    expect(client.remove).not.toHaveBeenCalled();
  });

  it('does not mention child tags for a tag that has none', async () => {
    const user = userEvent.setup();
    await openPage();

    await user.click(await screen.findByRole('button', { name: 'Delete home…' }));

    expect(screen.getByRole('alertdialog')).not.toHaveTextContent('move up one level');
  });

  it('deletes with the version it last saw, announces it, refreshes the list and moves focus to the heading', async () => {
    const user = userEvent.setup();
    const client = await openPage();

    await user.click(await screen.findByRole('button', { name: 'Delete work…' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete tag' }));

    expect(await screen.findByText('Tag “work” deleted.')).toBeInTheDocument();
    expect(client.remove).toHaveBeenCalledWith('work', 3);
    await waitFor(() => {
      expect(client.listAll).toHaveBeenCalledTimes(2);
    });
    expect(screen.getByRole('heading', { name: 'Tags' })).toHaveFocus();
  });

  it('explains a delete that a child tag’s name blocks, and keeps the tag', async () => {
    const user = userEvent.setup();
    const remove = vi.fn<TagsClient['remove']>(() =>
      Promise.resolve(tagFailed({ kind: 'wrong_state', detail: 'A tag below this one has the same name as a tag one level up. Rename it first.' })),
    );
    await openPage(tree, { remove });

    await user.click(await screen.findByRole('button', { name: 'Delete work…' }));
    await user.click(within(screen.getByRole('alertdialog')).getByRole('button', { name: 'Delete tag' }));

    expect(await screen.findByText('A tag below this one has the same name as a tag one level up. Rename it first.')).toBeInTheDocument();
    expect(screen.queryByRole('alertdialog')).not.toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Edit work' })).toBeInTheDocument();
  });
});
