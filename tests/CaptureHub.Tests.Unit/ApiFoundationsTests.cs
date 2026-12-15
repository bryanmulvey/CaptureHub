using System.Reflection;
using System.Text.RegularExpressions;
using CaptureHub.Application.Api;
using CaptureHub.Application.Security;

namespace CaptureHub.Tests.Unit;

/// <summary>T03 building blocks that need no database: error catalog, preconditions, access rule, token format, idempotency fingerprint.</summary>
public sealed partial class ProblemCatalogTests
{
    [GeneratedRegex("^[a-z]+(_[a-z]+)*$")]
    private static partial Regex SnakeCase();

    [Fact]
    public void Codes_are_unique_snake_case_and_travel_with_one_error_status()
    {
        Assert.Equal(ProblemCodes.All.Count, ProblemCodes.All.Select(c => c.Code).Distinct(StringComparer.Ordinal).Count());
        foreach (var code in ProblemCodes.All)
        {
            Assert.Matches(SnakeCase(), code.Code);
            Assert.InRange(code.Status, 400, 599);
            Assert.False(string.IsNullOrWhiteSpace(code.Title));
            Assert.DoesNotContain('{', code.Title); // titles are fixed text, never templates for user input
            Assert.Equal("https://capturehub.local/problems/" + code.Code.Replace('_', '-'), code.TypeUri);
        }
    }

    [Fact]
    public void The_All_list_covers_every_declared_code()
    {
        var declared = typeof(ProblemCodes)
            .GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.FieldType == typeof(ProblemCode))
            .Select(f => (ProblemCode)f.GetValue(null)!)
            .ToHashSet();
        Assert.Equal(declared.Count, ProblemCodes.All.Count);
        Assert.True(declared.SetEquals(ProblemCodes.All));
    }

    [Theory]
    [InlineData(400)]
    [InlineData(401)]
    [InlineData(403)]
    [InlineData(404)]
    [InlineData(405)]
    [InlineData(409)]
    [InlineData(412)]
    [InlineData(413)]
    [InlineData(415)]
    [InlineData(422)]
    [InlineData(428)]
    [InlineData(429)]
    [InlineData(500)]
    [InlineData(503)]
    [InlineData(507)]
    [InlineData(418)]
    public void A_status_only_response_keeps_its_own_status(int status) =>
        Assert.Equal(status, ProblemCodes.ForStatus(status).Status);

    [Fact]
    public void The_contract_status_rules_hold()
    {
        // docs/06-api-mcp.md: 401 invalid auth, 403 scope/CSRF, 404 missing or foreign, 409 conflict, 412 stale, 428 missing If-Match, 413, 507, 429.
        Assert.Equal(401, ProblemCodes.Unauthenticated.Status);
        Assert.Equal(403, ProblemCodes.InsufficientScope.Status);
        Assert.Equal(403, ProblemCodes.CsrfInvalid.Status);
        Assert.Equal(404, ProblemCodes.NotFound.Status);
        Assert.Equal(409, ProblemCodes.Conflict.Status);
        Assert.Equal(409, ProblemCodes.IdempotencyKeyReused.Status);
        Assert.Equal(409, ProblemCodes.MutationIdReused.Status);
        Assert.Equal(412, ProblemCodes.PreconditionFailed.Status);
        Assert.Equal(428, ProblemCodes.PreconditionRequired.Status);
        Assert.Equal(413, ProblemCodes.PayloadTooLarge.Status);
        Assert.Equal(507, ProblemCodes.QuotaExceeded.Status);
        Assert.Equal(429, ProblemCodes.TooManyAttempts.Status);
    }
}

public sealed class PreconditionTests
{
    [Theory]
    [InlineData(0L, "\"0\"")]
    [InlineData(1L, "\"1\"")]
    [InlineData(9223372036854775807L, "\"9223372036854775807\"")]
    public void ETags_are_the_quoted_decimal_version(long version, string expected)
    {
        Assert.Equal(expected, Preconditions.FormatETag(version));
        Assert.True(Preconditions.TryParseETag(expected, out var parsed));
        Assert.Equal(version, parsed);
    }

    [Theory]
    [InlineData("1")]                     // unquoted
    [InlineData("W/\"1\"")]               // weak validators are not accepted
    [InlineData("*")]
    [InlineData("\"1\", \"2\"")]          // lists are not accepted
    [InlineData("\"\"")]
    [InlineData("\"-1\"")]
    [InlineData("\"1.5\"")]
    [InlineData("\" 1\"")]
    [InlineData("\"abc\"")]
    [InlineData("\"99999999999999999999\"")] // overflow
    [InlineData("")]
    public void Anything_but_one_quoted_version_is_malformed(string header)
    {
        Assert.False(Preconditions.TryParseETag(header, out _));
        Assert.Equal(PreconditionOutcome.Malformed, Preconditions.Check(header, 1));
    }

    [Fact]
    public void A_missing_header_is_reported_before_staleness() =>
        Assert.Equal(PreconditionOutcome.Missing, Preconditions.Check(null, 5));

    [Fact]
    public void A_matching_version_is_satisfied_and_a_different_one_is_stale()
    {
        Assert.Equal(PreconditionOutcome.Satisfied, Preconditions.Check("\"5\"", 5));
        Assert.Equal(PreconditionOutcome.Stale, Preconditions.Check("\"4\"", 5));
        Assert.Equal(PreconditionOutcome.Stale, Preconditions.Check("\"6\"", 5));
    }
}

public sealed class OperationCatalogTests
{
    [Fact]
    public void The_catalog_matches_the_contract_counts()
    {
        Assert.Equal(70, OperationCatalog.All.Count);
        Assert.Equal(70, OperationCatalog.ById.Count);
        Assert.Equal("/api/v1", OperationCatalog.BasePath);
        Assert.Equal(16, Scopes.All.Count);
    }

    [Fact]
    public void Every_operation_is_well_formed()
    {
        foreach (var operation in OperationCatalog.All)
        {
            Assert.StartsWith("/", operation.Path, StringComparison.Ordinal);
            Assert.Contains(operation.Method, new[] { "GET", "POST", "PUT", "PATCH", "DELETE" });
            foreach (var parameter in operation.PathParameters)
            {
                Assert.Contains("{" + parameter + "}", operation.Path, StringComparison.Ordinal);
            }

            Assert.All(operation.RequiredScopes, scope => Assert.Contains(scope, Scopes.All));
            if (operation.AllowsPat)
            {
                Assert.NotEmpty(operation.RequiredScopes); // a token-callable operation always names what it needs
            }
        }
    }

    [Fact]
    public void Credential_kinds_follow_the_contract()
    {
        Assert.Equal(2, OperationCatalog.All.Count(o => o.IsPublic));
        Assert.True(OperationCatalog.ById["getCsrf"].IsPublic);
        Assert.True(OperationCatalog.ById["login"].IsPublic);
        Assert.Equal(13, OperationCatalog.All.Count(o => o is { AllowsCookie: true, AllowsPat: false }));
        Assert.Equal(55, OperationCatalog.All.Count(o => o is { AllowsCookie: true, AllowsPat: true }));
        foreach (var cookieOnly in new[] { "getSession", "logout", "changePassword", "createToken", "listTokens", "listOAuthGrants" })
        {
            Assert.False(OperationCatalog.ById[cookieOnly].AllowsPat, cookieOnly);
        }
    }

    [Fact]
    public void Only_transfer_lookup_takes_any_one_of_its_scopes()
    {
        Assert.Equal(["getTransfer"], OperationCatalog.All.Where(o => o.ScopesAnyOf).Select(o => o.OperationId));
    }

    [Fact]
    public void Unsafe_methods_are_the_ones_that_change_state()
    {
        Assert.False(OperationCatalog.ById["getNote"].IsUnsafe);
        Assert.True(OperationCatalog.ById["createNote"].IsUnsafe);
        Assert.True(OperationCatalog.ById["deleteTag"].IsUnsafe);
    }
}

public sealed class OperationAccessTests
{
    private static IReadOnlySet<string> Set(params string[] scopes) => scopes.ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void A_cookie_session_may_call_every_operation_that_allows_cookies_whatever_the_scopes()
    {
        foreach (var operation in OperationCatalog.All.Where(o => o.AllowsCookie))
        {
            Assert.Equal(AccessDecision.Allowed, OperationAccess.Evaluate(operation, CredentialKind.Cookie, Set()));
        }
    }

    [Fact]
    public void A_token_never_reaches_a_cookie_only_operation_even_with_every_scope()
    {
        foreach (var operation in OperationCatalog.All.Where(o => !o.AllowsPat))
        {
            Assert.Equal(AccessDecision.CredentialNotAllowed, OperationAccess.Evaluate(operation, CredentialKind.PersonalAccessToken, Set([.. Scopes.All])));
        }
    }

    [Fact]
    public void A_token_needs_every_scope_the_operation_lists()
    {
        var createReminder = OperationCatalog.ById["createReminder"]; // notes:write + reminders:write
        Assert.Equal(AccessDecision.Allowed, OperationAccess.Evaluate(createReminder, CredentialKind.PersonalAccessToken, Set("notes:write", "reminders:write")));
        Assert.Equal(AccessDecision.InsufficientScope, OperationAccess.Evaluate(createReminder, CredentialKind.PersonalAccessToken, Set("notes:write")));
        Assert.Equal(AccessDecision.InsufficientScope, OperationAccess.Evaluate(createReminder, CredentialKind.PersonalAccessToken, Set("reminders:write")));
        Assert.Equal(AccessDecision.InsufficientScope, OperationAccess.Evaluate(createReminder, CredentialKind.PersonalAccessToken, Set()));
    }

    [Fact]
    public void Read_scope_does_not_grant_write_and_write_does_not_grant_delete_or_read()
    {
        var update = OperationCatalog.All.First(o => o is { AllowsPat: true, IsUnsafe: true } && o.RequiredScopes.SequenceEqual(["notes:write"]));
        Assert.Equal(AccessDecision.InsufficientScope, OperationAccess.Evaluate(update, CredentialKind.PersonalAccessToken, Set("notes:read")));
        Assert.Equal(AccessDecision.Allowed, OperationAccess.Evaluate(update, CredentialKind.PersonalAccessToken, Set("notes:write")));
        Assert.Equal(AccessDecision.InsufficientScope, OperationAccess.Evaluate(OperationCatalog.ById["getNote"], CredentialKind.PersonalAccessToken, Set("notes:write")));
    }

    [Fact]
    public void Transfer_lookup_accepts_either_job_scope_but_not_neither()
    {
        var getTransfer = OperationCatalog.ById["getTransfer"];
        Assert.Equal(AccessDecision.Allowed, OperationAccess.Evaluate(getTransfer, CredentialKind.PersonalAccessToken, Set("data:export")));
        Assert.Equal(AccessDecision.Allowed, OperationAccess.Evaluate(getTransfer, CredentialKind.PersonalAccessToken, Set("data:import")));
        Assert.Equal(AccessDecision.InsufficientScope, OperationAccess.Evaluate(getTransfer, CredentialKind.PersonalAccessToken, Set("notes:read")));
    }
}

public sealed class ApiTokenFormatTests
{
    [Fact]
    public void A_minted_token_has_the_documented_shape_and_hash()
    {
        var minted = ApiTokenFormat.Mint();

        Assert.Equal(ApiTokenFormat.TokenLength, minted.Token.Length);
        Assert.StartsWith("ch_" + minted.Prefix + "_", minted.Token, StringComparison.Ordinal);
        Assert.Equal(32, minted.Hash.Length);
        Assert.True(ApiTokenFormat.TryParse(minted.Token, out var prefix, out var secret));
        Assert.Equal(minted.Prefix, prefix);
        Assert.Equal(minted.Hash, ApiTokenFormat.Hash(secret));
    }

    [Fact]
    public void Tokens_are_unique_and_carry_256_bits_of_secret()
    {
        var tokens = Enumerable.Range(0, 200).Select(_ => ApiTokenFormat.Mint().Token).ToHashSet();
        Assert.Equal(200, tokens.Count);
        Assert.Equal(43, ApiTokenFormat.TokenLength - 3 - ApiTokenFormat.PrefixLength - 1); // 32 bytes in unpadded base64url
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ch_")]
    [InlineData("not-a-token")]
    [InlineData("ch_ABCDEF12_0123456789012345678901234567890123456789012")]  // upper-case prefix
    [InlineData("ch_abcdef12-0123456789012345678901234567890123456789012")]  // wrong separator
    [InlineData("ch_abcdef12_012345678901234567890123456789012345678901+2")] // not base64url
    [InlineData("xx_abcdef12_0123456789012345678901234567890123456789012")]  // wrong marker
    public void Anything_that_is_not_exactly_the_shape_is_rejected(string? presented) =>
        Assert.False(ApiTokenFormat.TryParse(presented, out _, out _));

    [Fact]
    public void An_overlong_token_is_rejected_without_hashing_it() =>
        Assert.False(ApiTokenFormat.TryParse(ApiTokenFormat.Mint().Token + new string('a', 100_000), out _, out _));
}

public sealed class IdempotencyFingerprintTests
{
    [Fact]
    public void Property_order_and_whitespace_do_not_change_the_fingerprint()
    {
        var a = IdempotencyFingerprint.Compute("POST", "/api/v1/notes", "{ \"title\": \"x\", \"body\": {\"b\": 1, \"a\": [1, 2]} }");
        var b = IdempotencyFingerprint.Compute("post", "/api/v1/notes", "{\"body\":{\"a\":[1,2],\"b\":1},\"title\":\"x\"}");
        Assert.Equal(a, b);
        Assert.Matches("^[0-9a-f]{64}$", a);
    }

    [Fact]
    public void Array_order_is_significant()
    {
        Assert.NotEqual(
            IdempotencyFingerprint.Compute("POST", "/r", "{\"a\":[1,2]}"),
            IdempotencyFingerprint.Compute("POST", "/r", "{\"a\":[2,1]}"));
    }

    [Fact]
    public void A_different_body_route_or_method_is_a_different_request()
    {
        var baseline = IdempotencyFingerprint.Compute("POST", "/api/v1/notes/a/archive", "{}");
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("POST", "/api/v1/notes/b/archive", "{}"));
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("DELETE", "/api/v1/notes/a/archive", "{}"));
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("POST", "/api/v1/notes/a/archive", "{\"x\":1}"));
    }

    [Fact]
    public void File_hash_size_order_and_name_are_part_of_the_request()
    {
        var one = new FileFingerprint("a.png", 10, new string('a', 64));
        var two = new FileFingerprint("b.png", 20, new string('b', 64));
        var baseline = IdempotencyFingerprint.Compute("POST", "/r", null, [one, two]);

        Assert.Equal(baseline, IdempotencyFingerprint.Compute("POST", "/r", null, [one, two]));
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("POST", "/r", null, [two, one]));
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("POST", "/r", null, [one with { Sha256 = new string('c', 64) }, two]));
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("POST", "/r", null, [one with { FileName = "z.png" }, two]));
        Assert.NotEqual(baseline, IdempotencyFingerprint.Compute("POST", "/r", null, [one with { Size = 11 }, two]));
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("0f8fad5b-d9cb-469f-a165-70867728950e", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("line\nbreak", false)]
    public void Key_rules(string? key, bool valid) => Assert.Equal(valid, IdempotencyRules.IsValidKey(key));

    [Fact]
    public void Keys_are_limited_to_128_characters()
    {
        Assert.True(IdempotencyRules.IsValidKey(new string('k', 128)));
        Assert.False(IdempotencyRules.IsValidKey(new string('k', 129)));
    }
}
