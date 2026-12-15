import type { ReactNode } from 'react';
import Markdown from 'react-markdown';

/**
 * Protocols a link in a note may use. Anything else (javascript:, data:, vbscript:, file:, blob: and every unknown scheme) is
 * not a link in the preview. Relative and scheme-less addresses are refused too: a note is untrusted text and must not be able
 * to point the browser at another page of this app.
 */
const SAFE_PROTOCOLS = new Set(['http:', 'https:', 'mailto:', 'tel:']);

export function isSafeUrl(value: string): boolean {
  // Browsers ignore tabs, newlines and control characters inside a scheme ("java\tscript:"), so strip them before judging.
  const cleaned = Array.from(value)
    .filter((character) => {
      const code = character.codePointAt(0) ?? 0;
      return code > 0x20 && (code < 0x7f || code > 0x9f);
    })
    .join('');
  try {
    return SAFE_PROTOCOLS.has(new URL(cleaned).protocol);
  } catch {
    return false;
  }
}

function SafeLink({ href, children }: { href?: string | undefined; children?: ReactNode }) {
  if (href === undefined || !isSafeUrl(href)) {
    return (
      <span className="unsafe-link" title="This link was blocked because its address is not safe to open.">
        {children}
        <span className="visually-hidden"> (link blocked: unsafe address)</span>
      </span>
    );
  }
  return (
    <a href={href} target="_blank" rel="noopener noreferrer nofollow ugc">
      {children}
    </a>
  );
}

/**
 * Renders a note's Markdown as React elements, never as an HTML string. Raw HTML inside the text is shown as plain text, so a
 * script or event handler in a note is inert; links pass an allowlist; and images are not loaded (a remote image would tell its
 * host when the note was opened), only their description is shown.
 */
export function MarkdownPreview({ source }: { source: string }) {
  return (
    <div className="markdown-preview">
      <Markdown
        urlTransform={(url) => (isSafeUrl(url) ? url : '')}
        components={{
          a: ({ href, children }) => <SafeLink href={href}>{children}</SafeLink>,
          img: ({ alt }) => <span className="image-placeholder">[image{alt ? `: ${alt}` : ''}]</span>,
        }}
      >
        {source}
      </Markdown>
    </div>
  );
}
