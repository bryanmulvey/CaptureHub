# 11 | Implementation roadmap

Use dependency-ordered `planning/backlog.json`. Each task owns feature IDs, dependencies and completion criteria. Tasks should produce working vertical slices; do not implement every layer for every feature before delivering a usable feature. No fixed calendar estimates: complexity and environment are not yet measured. P0/P1 both required by v1.0.

| Gate | Deliverable | Evidence required |
|---|---|---|
| G0 Foundation | Reproducible local build, DB, auth, baseline contracts | T01–T03; migration/auth tests, stack spike including OAuth SDK and PWA manifest, version pins. |
| G1 Core | Notes, tags, capture, files, lists, search, deterministic rules | T04–T09; end-to-end authenticated capture, ownership and race tests; baseline API available. |
| G2 Mobile & time | Android PWA, offline queue, schedules, notifications | T10–T12; browser automated suite plus actual Android manual evidence, deterministic clock tests and worker restart. |
| G3 Interface & power features | Views, integration settings, MCP, webhooks, portability | T13–T17; contract parity, OAuth client, export/import, view accessibility, SSRF test. |
| G4 Release | Deployable, recoverable, secure full product | T18–T19; Compose smoke, backup restore, performance, all feature acceptance IDs, documentation, vulnerability disposition. |

Release blockers include real Android share and offline flow failure, inability to authenticate a standards-compatible external MCP client, cross-owner leaks, missing/potentially lost data, contract mismatches, unmet critical accessibility or performance targets. If owner has no device/client environment available, software may be labeled release candidate but not v1 verified. No later-stage scope creep into AI, inbound SMS, native app, extensions or billing. Record new requests as post-v1 candidates.
