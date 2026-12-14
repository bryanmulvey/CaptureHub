# 12 | Technical references and implementation checks

Consult upstream docs at implementation time; this specification deliberately pins a supported major runtime, not unverified exact patch releases. URLs checked/retrieved during planning 2026-12-13; no live compatibility test was performed.

- Microsoft .NET support: https://learn.microsoft.com/en-us/dotnet/core/releases-and-support (.NET 10 LTS through November 2028).
- MCP C# SDK: https://github.com/modelcontextprotocol/csharp-sdk and https://csharp.sdk.modelcontextprotocol.io/ ; HTTP hosting via ModelContextProtocol.AspNetCore. Confirm stable release and transport/auth integration.
- MCP specification: https://modelcontextprotocol.io/specification/ ; revision announcement https://blog.modelcontextprotocol.io/posts/2026-07-28/ (transport/header and authorization changes). Pin a stable revision supported by SDK and target client, record revision and any interoperability limitations. Do not implement draft-only behavior as if mandatory.
- Chrome Web Share Target: https://developer.chrome.com/docs/capabilities/web-apis/web-share-target ; installed PWA + manifest + POST handling for files. Real Android device test needed.
- Additional implementation references (consult and verify during T01): https://documentation.openiddict.com/ ; https://www.postgresql.org/docs/17/textsearch.html ; https://docs.hangfire.io/ ; https://github.com/hangfire-postgres/Hangfire.PostgreSql ; https://nodatime.org/ ; https://spec.openapis.org/oas/v3.1.0 ; https://www.w3.org/TR/WCAG22/ ; https://developer.mozilla.org/en-US/docs/Web/API/Push_API ; https://developer.mozilla.org/en-US/docs/Web/API/StorageManager/persist ; https://caddyserver.com/docs/ ; https://cheatsheetseries.owasp.org/ .

Explicit validation spikes: .NET 10/EF/Npgsql/Hangfire/PostgreSQL compatibility; OpenIddict authorization discovery and MCP official SDK; Android installed share target with images/PDF; browser Web Push; trusted TLS over LAN; IndexedDB persistence and failure UX. Resolve through tested stable packages or ADR before dependent tasks. Do not require a paid cloud account or proprietary SaaS to pass core tests.
