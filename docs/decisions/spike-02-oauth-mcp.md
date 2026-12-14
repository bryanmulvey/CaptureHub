# Spike 2: OpenIddict authorization server with the official MCP C# SDK resource server

Task: T01. Status: **PASS** for the in-process, same-host pair driven by the SDK's own OAuth client.
**Not covered:** any third-party MCP client (that is manual test MCP-001-A, which stays BLOCKED until someone runs
a real client against a deployed instance).

Evidence: `tests/CaptureHub.Tests.Integration/Spikes/OAuthMcpSpikeTests.cs` (15 tests, real PostgreSQL 17, real
Kestrel on a loopback port, green on consecutive runs). Throwaway host: `spikes/CaptureHub.Spike.OAuthMcp/`.
The production wiring is task T15; this spike fixes the shape of it.

## Pinned versions

OpenIddict 7.10.1 (8.x is a preview line, excluded by the no-preview rule), `ModelContextProtocol.AspNetCore` 2.4.1.

## MCP protocol revisions

The SDK supports `2024-11-05`, `2025-03-26`, `2025-06-18`, `2025-11-25` and `2026-07-28`. The last one removes the
`initialize` handshake and `Mcp-Session-Id`, so it needs a stateless server.

| Server mode | Client pin | Result |
|---|---|---|
| stateless | none | negotiates `2026-07-28` |
| stateless | `2025-11-25` | negotiates `2025-11-25` |
| stateless | `2026-07-28` | negotiates `2026-07-28` |
| stateful | none | negotiates `2025-11-25` (client falls back) |
| stateful | `2025-11-25` | negotiates `2025-11-25` |
| stateful | `2026-07-28` | **fails**, as designed by the revision |

**Decision:** Capture Hub runs `Stateless = true` and leaves the server protocol version unset. One build then serves
older clients (`2025-11-25` and earlier, which still use `initialize`) and newer ones (`2026-07-28`). The set of
revisions tested is the two above; the SDK version is locked, so the supported set cannot change without a visible
dependency change. The spec's wording "stable revision" is satisfied by recording this matrix, not by narrowing the server.

## What the spike proved

- Discovery: unauthenticated `POST /mcp` returns 401 with `WWW-Authenticate: Bearer ... resource_metadata=...`;
  `/.well-known/oauth-protected-resource/mcp` and `/.well-known/oauth-authorization-server` resolve.
- The SDK client completes discovery, authorization code with PKCE S256, token exchange, `tools/list` and
  `tools/call`, and the token subject reaches the tool (`whoami` returns the `sub` claim, not anything from a request body).
- Access token audience is the canonical MCP URI (`resource` parameter, RFC 8707). A token for another registered
  resource gets 401 at `/mcp`. A token without `mcp:tools` gets 403 `insufficient_scope`. Garbage, PAT-shaped, empty
  and oversize bearer values get 401, never 500.
- Refused at the authorization endpoint: no PKCE, an unregistered or path-tricked redirect URI, a foreign host, an
  unregistered `resource`.
- Refused at the token endpoint: wrong verifier, replayed code (and the replay revokes the token already issued).
- Refresh tokens rotate; reusing a rotated-out one is refused and revokes the whole grant, killing the access tokens.
  Explicit revocation kills an access token immediately (needs token and authorization entry validation, enabled).
- OpenIddict tables can follow the shared snake_case convention (`oauth_*`), but only with explicit `ToTable` renames,
  because OpenIddict maps PascalCase table names that the naming convention does not touch.

## Findings that change T15 and the acceptance criteria

1. **Issuer string must match exactly.** The SDK compares the `issuer` in authorization server metadata with the
   `authorization_servers` entry from protected resource metadata as strings (RFC 8414 section 3.3). OpenIddict emits a
   trailing slash for a bare origin. Configure the issuer once (`SetIssuer`) and reuse the same string in both places.
2. **A stock client requests every scope the resource advertises** (WWW-Authenticate scope, then `scopes_supported`,
   then client fallback), and appends `offline_access` when the server advertises it. Least privilege therefore
   cannot rely on the client. The consent screen must show requested scopes, let the owner narrow them, cap them to
   the client's registered allowed scopes, and the granted set (not the requested set) goes in the token.
3. **Resources are allow-listed twice**: `RegisterResources` on the server and an `rsrc:` permission on each client.
   Without both the authorization endpoint returns `invalid_target`.
4. The challenge for `/mcp` needs a custom `IAuthorizationMiddlewareResultHandler`: the default challenge comes from
   OpenIddict validation and lacks the `resource_metadata` hint. The handler is about 20 lines.
5. Tokens for REST and MCP must be separated by audience (REST PAT is not accepted here: shown with PAT-shaped input;
   the reverse direction is covered by T14/T15 tests).

## Client registration (limitation, stated plainly)

Only **pre-registered public clients** were tested (client id and exact redirect URI registered by CLI). Dynamic Client
Registration and Client ID Metadata Documents were **not** implemented or tested, and the spec forbids open dynamic
registration by default. Consequence: a remote MCP client that insists on dynamic registration will not work until
that is added behind an ADR with SSRF controls. This is recorded as an interoperability limitation, not as a pass.

## Not proved here

TLS and the real public origin (spike 6 covers the proxy), consent UI, the Identity-backed login (T02), production key
management (the spike uses ephemeral keys; the real host must persist signing and encryption keys, and that is a T15
and T18 item), token pruning, and any third-party client.
