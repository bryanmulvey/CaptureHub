import { useEffect, useRef, type ReactNode } from 'react';

/**
 * An inline confirmation for an irreversible action. It is an alert dialog region rather than a modal <dialog>, so it works with
 * every assistive technology and test environment: focus moves to the safe choice (Cancel) when it opens, Escape cancels, and
 * the caller returns focus to the control that opened it.
 */
export function ConfirmPanel({
  title,
  confirmLabel,
  onConfirm,
  onCancel,
  busy,
  children,
}: {
  title: string;
  confirmLabel: string;
  onConfirm: () => void;
  onCancel: () => void;
  busy: boolean;
  children: ReactNode;
}) {
  const cancel = useRef<HTMLButtonElement>(null);
  useEffect(() => {
    cancel.current?.focus();
  }, []);

  return (
    <div
      role="alertdialog"
      aria-labelledby="confirm-title"
      aria-describedby="confirm-description"
      className="confirm-panel"
      onKeyDown={(event) => {
        if (event.key === 'Escape') onCancel();
      }}
    >
      <h2 id="confirm-title">{title}</h2>
      <div id="confirm-description">{children}</div>
      <div className="actions">
        <button type="button" ref={cancel} onClick={onCancel} disabled={busy}>
          Cancel
        </button>
        <button type="button" className="destructive" onClick={onConfirm} disabled={busy}>
          {confirmLabel}
        </button>
      </div>
    </div>
  );
}
