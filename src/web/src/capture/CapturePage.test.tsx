import { render, screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import { RouterProvider } from 'react-router/dom';
import { describe, expect, it, vi } from 'vitest';
import { signedIn } from '../auth/testing';
import { fakeNotes } from '../notes/testing';
import { createTestRouter } from '../router';
import { fakeTags, makeTag } from '../tags/testing';
import type { TagsClient } from '../tags/tagsClient';
import type { NotesClient } from '../notes/notesClient';
import type { CaptureClient } from './captureClient';
import { CAPTURED_NOTE_ID, captureFailed, captureOk, fakeCapture, makeResult } from './testing';

const home = makeTag({ id: 'home', name: 'home' });

interface Rig {
  capture: CaptureClient;
  tags: TagsClient;
  notes: NotesClient;
}

function renderCapture(overrides: Partial<Rig> = {}) {
  const rig: Rig = { capture: fakeCapture(), tags: fakeTags([home]), notes: fakeNotes(), ...overrides };
  render(<RouterProvider router={createTestRouter(['/capture'], signedIn, rig.notes, rig.tags, rig.capture)} />);
  return rig;
}

async function openPage(overrides: Partial<Rig> = {}) {
  const rig = renderCapture(overrides);
  await screen.findByRole('heading', { name: 'Capture' });
  await screen.findByRole('checkbox', { name: 'home' });
  return rig;
}

describe('capture page', () => {
  it('has labelled fields, a hint about hashtags and #pin, and the nav link', async () => {
    await openPage();

    expect(screen.getByLabelText('Text')).toBeInTheDocument();
    expect(screen.getByLabelText('Title (optional)')).toBeInTheDocument();
    expect(screen.getByLabelText('Link (optional)')).toHaveAttribute('type', 'url');
    expect(screen.getByText(/Words that start with # become tags\. Start with #pin to pin the note\./)).toBeInTheDocument();
    expect(within(screen.getByRole('navigation', { name: 'Main' })).getByRole('link', { name: 'Capture' })).toHaveAttribute('aria-current', 'page');
  });

  it('sends the text as typed with its title, link and tags, announces the result with a link to the note, and clears the form', async () => {
    const user = userEvent.setup();
    const rig = await openPage();

    await user.type(screen.getByLabelText('Text'), 'Buy batteries #home');
    await user.type(screen.getByLabelText('Title (optional)'), '  Shopping  ');
    await user.type(screen.getByLabelText('Link (optional)'), 'https://example.com/a');
    await user.click(screen.getByRole('checkbox', { name: 'home' }));
    await user.click(screen.getByRole('button', { name: 'Capture' }));

    const status = await screen.findByText('Captured.');
    expect(rig.capture.capture).toHaveBeenCalledWith(
      { text: 'Buy batteries #home', title: 'Shopping', url: 'https://example.com/a', tagIds: ['home'] },
      expect.stringMatching(/^[0-9a-f-]{36}$/),
    );
    expect(status.closest('[role="status"]')).toContainElement(screen.getByRole('link', { name: 'Open the note' }));
    expect(screen.getByRole('link', { name: 'Open the note' })).toHaveAttribute('href', `/notes/${CAPTURED_NOTE_ID}`);
    expect(screen.getByLabelText('Text')).toHaveValue('');
    expect(screen.getByLabelText('Title (optional)')).toHaveValue('');
    expect(screen.getByLabelText('Link (optional)')).toHaveValue('');
    expect(screen.getByRole('checkbox', { name: 'home' })).not.toBeChecked();
    expect(screen.getByLabelText('Text')).toHaveFocus(); // ready for the next capture
  });

  it('shows the server warnings, which are fixed sentences', async () => {
    const result = makeResult({ warnings: [{ code: 'command_unrecognized', message: '#pin needs some text after it, so the text was saved as a plain note.' }] });
    const user = userEvent.setup();
    await openPage({ capture: fakeCapture({ capture: vi.fn(() => Promise.resolve(captureOk(result))) }) });

    await user.type(screen.getByLabelText('Text'), '#pin');
    await user.click(screen.getByRole('button', { name: 'Capture' }));

    expect(await screen.findByText('#pin needs some text after it, so the text was saved as a plain note.')).toBeInTheDocument();
  });

  it('refreshes the tag list after a capture, because a hashtag may have created a tag', async () => {
    const user = userEvent.setup();
    const rig = await openPage();
    const tagCalls = vi.mocked(rig.tags.listAll).mock.calls.length;

    await user.type(screen.getByLabelText('Text'), 'x #fresh');
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    await screen.findByText('Captured.');

    await waitFor(() => {
      expect(vi.mocked(rig.tags.listAll).mock.calls.length).toBeGreaterThan(tagCalls);
    });
  });

  it('shows what the server refused next to the field, keeps what was typed, and announces the failure', async () => {
    const user = userEvent.setup();
    const capture = fakeCapture({
      capture: vi.fn(() => Promise.resolve(captureFailed({ kind: 'validation', fieldErrors: { text: ['Enter some text, a title or a link.'], url: ['Enter a web address that starts with http:// or https://.'] } }))),
    });
    await openPage({ capture });

    await user.type(screen.getByLabelText('Link (optional)'), 'ftp://example.com');
    await user.click(screen.getByRole('button', { name: 'Capture' }));

    expect(await screen.findByText('Could not save the capture: check the fields marked below.')).toBeInTheDocument();
    const text = screen.getByLabelText('Text');
    expect(text).toHaveAttribute('aria-invalid', 'true');
    expect(text).toHaveAccessibleDescription('Enter some text, a title or a link.');
    expect(screen.getByLabelText('Link (optional)')).toHaveAccessibleDescription('Enter a web address that starts with http:// or https://.');
    expect(screen.getByLabelText('Link (optional)')).toHaveValue('ftp://example.com');
    expect(screen.queryByRole('link', { name: 'Open the note' })).not.toBeInTheDocument();
  });

  it('reuses the mutation ID when the same form is sent again after a failure, and uses a new one once anything changes', async () => {
    const user = userEvent.setup();
    const send = vi
      .fn<CaptureClient['capture']>()
      .mockResolvedValueOnce(captureFailed({ kind: 'network' }))
      .mockResolvedValueOnce(captureFailed({ kind: 'network' }))
      .mockResolvedValue(captureOk(makeResult()));
    await openPage({ capture: { capture: send } });

    await user.type(screen.getByLabelText('Text'), 'once');
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    expect(await screen.findByText(/Could not save the capture\. Check your connection and try again; nothing is saved twice\./)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    await waitFor(() => {
      expect(send).toHaveBeenCalledTimes(2);
    });

    await user.type(screen.getByLabelText('Text'), ' more');
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    await screen.findByText('Captured.');

    const [first, second, third] = send.mock.calls.map((call) => call[1]);
    expect(second).toBe(first);
    expect(third).not.toBe(first);

    // After a success the next capture is a new one, even with the same words.
    await user.type(screen.getByLabelText('Text'), 'once more');
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    await waitFor(() => {
      expect(send).toHaveBeenCalledTimes(4);
    });
    expect(send.mock.calls[3]?.[1]).not.toBe(third);
  });

  it('uses a new mutation ID when only the tags changed, because that is a different capture', async () => {
    const user = userEvent.setup();
    const send = vi
      .fn<CaptureClient['capture']>()
      .mockResolvedValueOnce(captureFailed({ kind: 'network' }))
      .mockResolvedValue(captureOk(makeResult()));
    await openPage({ capture: { capture: send } });

    await user.type(screen.getByLabelText('Text'), 'same words');
    await user.click(screen.getByRole('checkbox', { name: 'home' }));
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    await screen.findByText(/Could not save the capture\./);
    await user.click(screen.getByRole('checkbox', { name: 'home' }));
    await user.click(screen.getByRole('button', { name: 'Capture' }));
    await screen.findByText('Captured.');

    expect(send.mock.calls[0]?.[0].tagIds).toEqual(['home']);
    expect(send.mock.calls[1]?.[0].tagIds).toBeUndefined();
    expect(send.mock.calls[1]?.[1]).not.toBe(send.mock.calls[0]?.[1]);
  });

  it('captures with Ctrl+Enter from the text box', async () => {
    const user = userEvent.setup();
    const rig = await openPage();

    await user.type(screen.getByLabelText('Text'), 'quick');
    await user.keyboard('{Control>}{Enter}{/Control}');

    await screen.findByText('Captured.');
    expect(rig.capture.capture).toHaveBeenCalledTimes(1);
  });

  it('does not send twice while a capture is in flight', async () => {
    const user = userEvent.setup();
    let finish: () => void = () => undefined;
    const send = vi.fn<CaptureClient['capture']>(
      () =>
        new Promise((resolve) => {
          finish = () => {
            resolve(captureOk(makeResult()));
          };
        }),
    );
    await openPage({ capture: { capture: send } });

    await user.type(screen.getByLabelText('Text'), 'slow');
    await user.keyboard('{Control>}{Enter}{/Control}');
    const busy = await screen.findByRole('button', { name: 'Capturing…' });
    expect(busy).toBeDisabled();
    await user.keyboard('{Control>}{Enter}{/Control}'); // the text box still has focus, so this reaches the form
    expect(send).toHaveBeenCalledTimes(1);

    finish();
    await screen.findByText('Captured.');
  });

  it('sends a visitor whose session ended to the sign-in form', async () => {
    const user = userEvent.setup();
    const capture = fakeCapture({ capture: vi.fn(() => Promise.resolve(captureFailed({ kind: 'unauthenticated' }))) });
    await openPage({ capture });

    await user.type(screen.getByLabelText('Text'), 'x');
    await user.click(screen.getByRole('button', { name: 'Capture' }));

    expect(await screen.findByRole('heading', { name: 'Sign in to Capture Hub' })).toBeInTheDocument();
  });
});
