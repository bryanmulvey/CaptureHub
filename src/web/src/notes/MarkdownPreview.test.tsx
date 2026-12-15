import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import { isSafeUrl, MarkdownPreview } from './MarkdownPreview';

describe('NTE-001-C link and markup safety in the preview', () => {
  it('NTE-001-C shows a script as inert text and never creates a script element', () => {
    const { container } = render(<MarkdownPreview source={'Hello <script>window.__pwned = true</script> <img src=x onerror="window.__pwned = true"> world'} />);

    expect(container.querySelector('script')).toBeNull();
    expect(container.querySelector('img')).toBeNull();
    expect(container.querySelector('[onerror]')).toBeNull();
    expect(container).toHaveTextContent('<script>window.__pwned = true</script>'); // visible as text, so the author sees what they pasted
    expect((window as unknown as Record<string, unknown>).__pwned).toBeUndefined();
  });

  it.each([
    ['javascript:alert(1)'],
    ['JaVaScRiPt:alert(1)'],
    ['  javascript:alert(1)'],
    ['java\tscript:alert(1)'],
    ['data:text/html;base64,PHNjcmlwdD5hbGVydCgxKTwvc2NyaXB0Pg=='],
    ['vbscript:msgbox(1)'],
    ['file:///etc/passwd'],
    ['blob:https://example.com/x'],
    ['//evil.example/phish'],
    ['/inbox'],
    ['relative/path'],
  ])('NTE-001-C blocks the link address %j', (address) => {
    const { container } = render(<MarkdownPreview source={`[click me](<${address}>)`} />);

    expect(container.querySelector('a')).toBeNull();
    expect(screen.getByText('click me')).toHaveClass('unsafe-link');
    expect(screen.getByText('(link blocked: unsafe address)')).toBeInTheDocument(); // not colour alone: text for assistive technology too
  });

  it('NTE-001-C keeps safe links and opens them without giving the page to the target', () => {
    render(<MarkdownPreview source="[site](https://example.com/a?b=1) and [mail](mailto:me@example.com) and [call](tel:+15555550100)" />);

    const site = screen.getByRole('link', { name: 'site' });
    expect(site).toHaveAttribute('href', 'https://example.com/a?b=1');
    expect(site).toHaveAttribute('target', '_blank');
    expect(site.getAttribute('rel')).toContain('noopener');
    expect(site.getAttribute('rel')).toContain('noreferrer');
    expect(screen.getByRole('link', { name: 'mail' })).toHaveAttribute('href', 'mailto:me@example.com');
    expect(screen.getByRole('link', { name: 'call' })).toHaveAttribute('href', 'tel:+15555550100');
  });

  it('does not load images: only the description is shown', () => {
    const { container } = render(<MarkdownPreview source="![a cat](https://tracker.example/pixel.png) and ![](https://tracker.example/p2.png)" />);

    expect(container.querySelector('img')).toBeNull();
    expect(container).toHaveTextContent('[image: a cat]');
    expect(container).toHaveTextContent('[image]');
  });

  it('renders ordinary Markdown structure', () => {
    render(<MarkdownPreview source={'# Heading\n\nSome *emphasis* and `code`.\n\n- one\n- two'} />);

    expect(screen.getByRole('heading', { level: 1, name: 'Heading' })).toBeInTheDocument();
    expect(screen.getAllByRole('listitem')).toHaveLength(2);
    expect(screen.getByText('emphasis').tagName).toBe('EM');
  });

  it('classifies addresses', () => {
    expect(isSafeUrl('https://example.com')).toBe(true);
    expect(isSafeUrl('HTTP://EXAMPLE.COM')).toBe(true);
    expect(isSafeUrl('mailto:a@b.c')).toBe(true);
    expect(isSafeUrl('javascript:alert(1)')).toBe(false);
    expect(isSafeUrl('ja\u0000vascript:alert(1)')).toBe(false);
    expect(isSafeUrl('')).toBe(false);
    expect(isSafeUrl('example.com')).toBe(false);
  });
});
