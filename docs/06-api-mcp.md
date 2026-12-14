# 06 | API and MCP interface contract

## REST conventions

Base `/api/v1`, JSON UTF-8 camelCase, UUID strings, RFC 3339 UTC instants, local schedule strings without offset. Contract `contracts/openapi.yaml` defines shapes and operation IDs. `x-required-scopes` is all-of except job-kind on transfer lookup. Cookie session has full owner scopes but still needs CSRF; PAT scoped; cookie-only operations reject PAT even if valid. Never accept owner ID in requests. Versioning by path; additive optional fields only within v1. Reject unknown input fields, invalid enum/type/UUID, malformed JSON as 400; semantic validation as 422, invalid auth 401, scope/CSRF 403, missing or foreign 404, conflicts 409, missing If-Match 428, stale 412, body too large 413, quota 507, rate 429 with Retry-After. 500/503 sanitized. Problem Details (RFC 9457) with stable code, traceId, optional field errors; no personal text or stack traces. GET list defaults to page 30/max 100; response `{items,nextCursor}` with null at end. Query arrays are repeated parameters (`tagIds=a&tagIds=b`). Other small owner lists are bounded: max 100 webhooks/tokens/push subscriptions each, 100 rules, 500 checklist items, 500 tags; calendar max 92 days, max 50k entries (reject larger with 422). Sort for tags tree order, reminders next due null last then ID, notifications newest then ID, rules priority then ID, deliveries newest then ID. Scope-aware omission of related metadata as security spec. Calendar notes only when notes:read; reminder entries only with reminders:read; history only notifications:read. IDs for scoped capture results minimal, no underlying content.

`ETag: "<version>"`; `If-Match` required as declared. Nested attachment/item write uses parent note version; response ETag returns parent version (Item.version remains item version). Reminder has its own version, not parent note; no note version bump for reminder lifecycle; creation requires active note and owner, locks note and verifies limits. Mutation results current version except idempotent replay returns original response. Idempotency-Key supported on marked operations; route includes target ID, owner and verb; hash canonical JSON plus file content hashes, size, order and filename; same key different fingerprint -> 409; store successful response (not errors) for 7 days, atomic with mutation. Replay before ETag check but after auth/scope. Capture requires durable clientMutationId instead; same fingerprint returns original 201 outcome and Location even if target purged (get result returns IDs, not note contents); fingerprint includes semantic body and files but not transient multipart boundary. First create returns 201 + Location; asynchronous jobs 202 + Location. `POST /notes` explicit note creation does not parse commands or run rules; `POST /capture` is universal ingestion. Default optional fields: note type note, pinned/completed false, body empty when capture has other content; capture intent auto, empty tags/items, timezone taken from preferences only for text parser, schedule interval 1, weekdays empty, dayOfMonth null; tag color #64748b, order append, parent null; webhook enabled true; export CSV/Markdown false. Null title allowed, checklist requires nonempty title. PATCH omitted fields unchanged, explicit null only where nullable. View config all fields returned, empty arrays/default newest when irrelevant. Create/update returned data normalized server-side.

Auth flow: GET `/auth/csrf` sets anti-CSRF cookie and returns token; login with header; success sets session cookie and returns owner identity/CSRF; cookie writes including logout use header; login requires anonymous token. No bearer in UI. Password change invalidates existing sessions and requires login again. REST auth and OAuth are distinct token audiences. `/health/live` and `/health/ready` outside API base return 200 or 503 with minimal status. OAuth endpoints and discovery outside REST contract governed by pinned MCP/OAuth standards, not custom JSON endpoints. PWA `/share-target` is a client route and does not substitute for authenticated `/capture`.

Attachment uploads multipart: `payload` JSON text + `files` repeated binary fields for capture; note upload `files`; import `file`. JSON capture supports text/title/url/items/reminder only, no remote file URL ingestion. MCP capture supports JSON only; file content via REST authenticated upload, attachment MCP metadata only. Download returns actual safe Content-Type, Content-Disposition and nosniff; binary response contract generic; only verified raster inline when explicitly requested in UI via authenticated fetch. Export binary ZIP. Errors never leak filesystem paths. Upload with no files invalid; no URL fetch. Transfer status checks job-specific scope after owner lookup, without leaking foreign records.

### Examples (illustrative IDs)

```http
POST /api/v1/capture
Authorization: Bearer <PAT>
Content-Type: application/json

{"clientMutationId":"b7fdcb96-ad23-4a4a-b0d2-bce11c5ad5fb","text":"Buy batteries #home"}
```

```json
{"noteId":"4085f170-cc79-4bbc-a9f1-cd7c1d307501","itemId":null,"reminderId":null,"version":1,"outcome":"note","appliedRuleIds":[],"warnings":[]}
```

```http
PATCH /api/v1/notes/4085f170-cc79-4bbc-a9f1-cd7c1d307501
Authorization: Bearer <PAT>
If-Match: "1"
Content-Type: application/json

{"completed":true}
```

```json
{"type":"https://capturehub.local/problems/stale-version","title":"Version conflict","status":412,"code":"stale_version","traceId":"example"}
```

## MCP contract

`contracts/mcp-tools.json` is a transport-neutral tool catalog with input and output JSON Schemas, annotations, required scopes and REST operation mapping; `x-*` metadata is implementation-only, strip from tools/list. Use official SDK Streamable HTTP at `/mcp`, supported stable revision negotiated in initialize; implement protocol-required headers, capabilities, and auth discovery for pinned revision. Stateless handlers preferred; do not depend on a conversational session for state. No resources/prompts capability required; tools only. No agent/model hosted. Authenticate transport before tools; per-tool scope validation inside use case; advertise stable tool list, enforce permissions on call, unless selected protocol requires other behavior. Tool names snake_case, arguments camelCase; nested `input` matches REST DTO; route/query parameters are top-level; `expectedVersion` maps to If-Match; optional idempotencyKey maps to shared ledger. Tool `capture` source is mcp and uses required clientMutationId. Tools `get_attachment_metadata` maps to getNote read then attachment selection, no bytes or public links. Expose no permanent purge, rule mutation, import/export, credentials, webhooks, file upload, arbitrary network or shell. `trash_note` requires notes:delete and is recoverable; destructive annotation true. Tool output `structuredContent` object follows outputSchema, add text JSON representation for compatibility. Domain failures return tool error (`isError:true`, text JSON with Problem fields; do not return success-shaped structuredContent); protocol errors follow SDK. Tool annotations are hints, not authorization. Pagination same as REST. No automatic calls or writes from tool descriptions, no execution of stored text. Test with one actual authorized MCP client, not just mock JSON. Cloud client requires operator-approved reachable TLS endpoint; no guarantee specific ChatGPT plan/app accepts self-hosted endpoint.

### Example tool call arguments

```json
{"input":{"clientMutationId":"b7fdcb96-ad23-4a4a-b0d2-bce11c5ad5fb","text":"Remember the router config #home"}}
```

Tool `search_notes` arguments: `{"q":"router config","status":"active","limit":20}`. `update_note` arguments: `{"noteId":"4085f170-cc79-4bbc-a9f1-cd7c1d307501","expectedVersion":1,"input":{"completed":true}}`.

## Contract governance

During T01 validate OpenAPI with a 3.1-aware validator and tool catalog with JSON Schema 2020-12. Generate TS clients/types or use typed wrapper; verify generated schema drift in CI. Tests enforce operation IDs, paths, scopes, tool names and output fields. Contract contains generic error responses for all operations; only applicable ones expected. Conditional invariants not expressible simply in JSON Schema are enforced by business rules. Keep both contracts and requirements synchronized; breaking changes require ADR and new major API version, not silent edits.
