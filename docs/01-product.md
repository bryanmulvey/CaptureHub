# 01 | Product requirements

## Vision

Capture Hub gives an individual one trusted place to capture, organize, retrieve and act on information. The core workflow is capture first, organize later. The product should feel like a fast inbox, not a project-management suite. It is an original implementation; do not copy MindChuk branding, assets, source, or proprietary visual design.

## User and jobs

Primary user: a technically capable owner who uses Android throughout the day and a desktop browser for deeper review; willing to self-host but not to maintain unnecessary infrastructure. Jobs: (1) save a fleeting thought without losing focus, (2) share a link, screenshot or PDF from another app, (3) find saved information weeks later, (4) maintain lightweight lists and reminders, (5) process an inbox in batches, (6) connect scripts and external assistants without relying on an AI service inside the product. Secondary future scenario: isolated accounts on the same installation, not collaboration.

## Product boundaries

v1 includes plain text/Markdown notes, links, image/PDF/file attachments, quick capture and Android share, offline capture queue, tags and nested tags, deterministic categorization/routing, lists, one-time and recurring reminders, web push and in-app notifications, search, five views (list, board, flexible grid, calendar, swipe), REST API, MCP, outbound signed webhooks, portable import/export, configuration and backups. Basic link display is supported without scraping or server-side previews. User-entered title optional; no rich text editor requirement. Desktop browser and Android Chrome are supported; other browsers use capability-detected fallbacks. No required SMS, WhatsApp, inbound email, native Android app or browser extension in v1; these may use API later. No AI, OCR, semantic search, audio transcription, external calendar sync, collaboration, public sharing, remote URL fetch, billing or SaaS marketplace. No public signup. No full offline browsing/editing of server content in v1.

## Success criteria and quality targets

- From installed Android launcher, open capture and save a text note in at most two app actions after typing; share from Android menu in one save action after selecting app. Classification optional. Capture acknowledgment distinguishes queued vs server-confirmed.
- Online text capture p95 under 750 ms server time and under 2 seconds user-visible on LAN, with 10,000 notes and 5 concurrent requests on 2 vCPU/4 GiB host. Search p95 under 500 ms server time at 25,000 notes (excluding network/file download). Measure against seeded data, not estimates.
- Offline text and eligible files persist across reload and app restart, subject to browser storage availability; no duplicate notes from retries; storage failures visible. Online capture is never blocked by categorization or a transient outbound notification failure.
- All data can be exported and imported into a fresh installation; owner IDs and secrets never travel in exports. Backups restore the full owner data, configuration and files. No mandatory external cloud account.
- Accessibility target WCAG 2.2 AA for critical flows, keyboard operability, reduced motion, visible focus, touch targets at least 44 CSS px where practical. Dark and light themes.
- Zero unauthenticated personal data access and zero cross-owner object access in test suite. No embedded AI traffic or unapproved telemetry.

## Release priorities

P0 = release foundation/core, P1 = required for complete v1, P2 = explicitly deferred. Milestones deliver vertical slices; an early build is not the complete v1. Feature IDs and tests in planning are the scope authority. All P0 and P1 requirements are release-blocking unless revised by documented decision.
