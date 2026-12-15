import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { Link } from 'react-router';
import { useAuth } from '../auth/AuthProvider';
import { TagPicker } from '../tags/TagPicker';
import { TAGS_KEY } from '../tags/TagsProvider';
import { useCaptureClient } from './CaptureProvider';
import type { CaptureFailure, CaptureInput, CaptureResult } from './captureClient';
import { describeCaptureFailure } from './format';

/** `/capture`: the quickest way to save something. Hashtags in the text become tags (spec 05); `#pin` as the first word pins the note. */
export function CapturePage() {
  const client = useCaptureClient();
  const auth = useAuth();
  const queryClient = useQueryClient();

  const [title, setTitle] = useState('');
  const [text, setText] = useState('');
  const [url, setUrl] = useState('');
  const [tagIds, setTagIds] = useState<string[]>([]);
  const [busy, setBusy] = useState(false);
  const [message, setMessage] = useState('');
  const [saved, setSaved] = useState<CaptureResult | null>(null);
  const [fieldErrors, setFieldErrors] = useState<Record<string, string[]>>({});
  const textBox = useRef<HTMLTextAreaElement>(null);
  // A retry of the same unsent form reuses its mutation ID, so a lost response can never save the capture twice (spec 06).
  // Changing anything makes it a different capture with a new ID.
  const attempt = useRef<{ fingerprint: string; id: string } | null>(null);

  const dirty = title !== '' || text !== '' || url !== '' || tagIds.length > 0;

  useEffect(() => {
    if (!dirty) return;
    const warn = (event: BeforeUnloadEvent) => {
      event.preventDefault();
    };
    window.addEventListener('beforeunload', warn);
    return () => {
      window.removeEventListener('beforeunload', warn);
    };
  }, [dirty]);

  function handleFailure(failure: CaptureFailure) {
    if (failure.kind === 'unauthenticated') auth.expire();
    if (failure.kind === 'validation') {
      setFieldErrors(failure.fieldErrors);
      // A tag that no longer exists is the usual cause: reload the list so the picker stops offering it.
      if (failure.fieldErrors.tagIds) void queryClient.invalidateQueries({ queryKey: TAGS_KEY });
    }
    setMessage(describeCaptureFailure(failure));
  }

  async function submit() {
    if (busy) return;
    setBusy(true);
    setMessage('');
    setSaved(null);
    setFieldErrors({});

    const fingerprint = JSON.stringify([title, text, url, [...tagIds].sort()]);
    if (attempt.current?.fingerprint !== fingerprint) attempt.current = { fingerprint, id: crypto.randomUUID() };
    const trimmedTitle = title.trim();
    const trimmedUrl = url.trim();
    const input: CaptureInput = {
      text,
      ...(trimmedTitle !== '' ? { title: trimmedTitle } : {}),
      ...(trimmedUrl !== '' ? { url: trimmedUrl } : {}),
      ...(tagIds.length > 0 ? { tagIds } : {}),
    };
    const result = await client.capture(input, attempt.current.id);
    setBusy(false);
    if (!result.ok) {
      handleFailure(result.failure);
      return;
    }

    attempt.current = null;
    setSaved(result.value);
    setMessage('Captured.');
    setTitle('');
    setText('');
    setUrl('');
    setTagIds([]);
    textBox.current?.focus();
    // The new note appears in the lists, and a hashtag may have created a tag.
    void queryClient.invalidateQueries({ queryKey: ['notes'] });
    void queryClient.invalidateQueries({ queryKey: TAGS_KEY });
  }

  return (
    <>
      <h1>Capture</h1>
      <div role="status" aria-live="polite" className="status-line">
        {message}
        {saved && (
          <>
            {' '}
            <Link to={`/notes/${saved.noteId}`}>Open the note</Link>
            {saved.warnings.length > 0 && (
              <ul className="capture-warnings">
                {saved.warnings.map((warning) => (
                  <li key={warning.code}>{warning.message}</li>
                ))}
              </ul>
            )}
          </>
        )}
      </div>

      <form
        onSubmit={(event) => {
          event.preventDefault();
          void submit();
        }}
        onKeyDown={(event) => {
          if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) {
            event.preventDefault();
            void submit();
          }
        }}
        noValidate
      >
        <div className="field">
          <label htmlFor="capture-text">Text</label>
          <textarea
            id="capture-text"
            ref={textBox}
            rows={8}
            value={text}
            readOnly={busy}
            aria-invalid={fieldErrors.text ? true : undefined}
            aria-describedby={fieldErrors.text ? 'capture-text-error' : 'capture-text-hint'}
            onChange={(event) => {
              setText(event.target.value);
            }}
          />
          {fieldErrors.text && (
            <p id="capture-text-error" className="field-error">
              {fieldErrors.text.join(' ')}
            </p>
          )}
          <p id="capture-text-hint" className="muted">
            Words that start with # become tags. Start with #pin to pin the note. Press Ctrl+Enter (or ⌘+Enter) to capture.
          </p>
        </div>

        <div className="field">
          <label htmlFor="capture-title">Title (optional)</label>
          <input
            id="capture-title"
            value={title}
            maxLength={200}
            readOnly={busy}
            aria-invalid={fieldErrors.title ? true : undefined}
            aria-describedby={fieldErrors.title ? 'capture-title-error' : undefined}
            onChange={(event) => {
              setTitle(event.target.value);
            }}
          />
          {fieldErrors.title && (
            <p id="capture-title-error" className="field-error">
              {fieldErrors.title.join(' ')}
            </p>
          )}
        </div>

        <div className="field">
          <label htmlFor="capture-url">Link (optional)</label>
          <input
            id="capture-url"
            type="url"
            inputMode="url"
            value={url}
            maxLength={4096}
            readOnly={busy}
            aria-invalid={fieldErrors.url ? true : undefined}
            aria-describedby={fieldErrors.url ? 'capture-url-error' : undefined}
            onChange={(event) => {
              setUrl(event.target.value);
            }}
          />
          {fieldErrors.url && (
            <p id="capture-url-error" className="field-error">
              {fieldErrors.url.join(' ')}
            </p>
          )}
        </div>

        <TagPicker selected={tagIds} onChange={setTagIds} disabled={busy} errors={fieldErrors.tagIds} />

        <div className="actions">
          <button type="submit" className="primary" disabled={busy}>
            {busy ? 'Capturing…' : 'Capture'}
          </button>
          {dirty && <span className="muted">Not captured yet</span>}
        </div>
      </form>
    </>
  );
}
