# Spike 3: PWA manifest, service worker and share target under Vite

Task: T01. Status: **PASS in desktop Chromium** (Playwright 1.63.0, the bundled build, a real ASP.NET Core host).
**Not covered, and stays BLOCKED until someone runs it:** a real Android device, an installed PWA, and the OS share
sheet (manual tests PWA-001-A, PWA-002-A, PWA-002-C, PWA-003-A). Desktop Chromium does not offer the share sheet; the
spike submits the same multipart navigation POST the browser sends.

Evidence: `tests/E2E/specs/pwa-share-target.spec.ts` (8 tests, green on 3 consecutive runs). Code kept for T10-T12:
`src/web/src/sw/`, `src/web/src/storage/db.ts`, `src/web/build/swPlugin.ts`, `src/web/public/manifest.webmanifest`.

## Results

- The manifest parses without errors and Chromium reports **no installability errors**. It declares `id /`, `start_url
  /capture`, standalone, three icons (192, 512, maskable), shortcuts, and `share_target` with POST, multipart and the
  four accepted file types from spec 07. Icons are generated placeholders (`scripts/make-icons.py`), not branding.
- The service worker is its own bundle, compiled after the app build by a small Vite plugin. Its precache list and cache
  name come from a hash of every emitted file, so any change gives a new cache name and an unchanged build gives an
  identical worker. Old caches are deleted on activation. There is **no automatic `skipWaiting`**: an update waits for a
  `SKIP_WAITING` message so a user in the middle of a capture is not interrupted.
- The app shell opens offline from the cache. Server routes (`/api`, `/connect`, `/mcp`, `/.well-known`, `/health`,
  `/auth`) are never answered or cached by the worker, so authenticated reads are never stored.
- A share POST is answered **by the worker** (303 to `/capture?draft=<uuid>`, `fromServiceWorker` true): the draft
  (title, text, url, file blobs) is written to IndexedDB in one transaction and nothing goes to the server.
- Files over 25 MiB or beyond ten files are not stored and are listed as `rejected`, so the capture page can say so.
- Hostile content (script tags, `javascript:` URLs) is stored as inert text and never echoed into any page.
- When the draft cannot be stored (quota override to 1 KiB) the worker returns a static failure page with status 507,
  says nothing was saved, echoes nothing, and no draft exists afterwards.
- If the POST reaches the host anyway (no worker), the host returns a controlled static HTML page with status 409.
  It reads no body, saves nothing and echoes nothing.

## Findings that changed the build

- The Host's cache policy sent `no-store` for everything that was not HTML or `/assets`. That would have made the
  browser refetch the icons and manifest every time. It is now: server routes `no-store`, hashed assets immutable,
  everything else from `wwwroot` (shell, `sw.js`, manifest, icons) `no-cache` (revalidate with ETag).
- A `tsconfig` that extends another one inherits `exclude`. The worker project (`src/sw/tsconfig.json`, WebWorker
  library, no DOM) must reset it or the typed-lint project service finds no files.
- Playwright reports the page-level request for a navigation POST even when the worker answers it, so "the server never
  saw it" cannot be asserted from request events. The test asserts `fromServiceWorker()` and the 303 instead.

## Left for the PWA tasks (T10 to T12)

Draft-confirmation UI on `/capture`, update prompt that sends `SKIP_WAITING`, a unit-tested draft cleanup (age and
cancel), and the real Android run.
