namespace CaptureHub.Application.Api;

/// <summary>
/// One stable error identity: the machine-readable <see cref="Code"/> clients branch on, the HTTP status it travels with,
/// and fixed title text. Titles never contain user input (spec 06: no personal text in errors).
/// </summary>
public sealed record ProblemCode(string Code, int Status, string Title)
{
    /// <summary>The RFC 9457 <c>type</c> URI for this code.</summary>
    public string TypeUri => TypeBase + Code.Replace('_', '-');

    public const string TypeBase = "https://capturehub.local/problems/";
}

/// <summary>
/// The catalog of error codes the API can return. A code is never reused for a different meaning and never removed within
/// v1; <c>ProblemCatalogTests</c> pins the format and the status each code travels with.
/// </summary>
public static class ProblemCodes
{
    // 400: malformed input (unknown field, wrong type, bad JSON, bad UUID or header).
    public static readonly ProblemCode InvalidRequest = new("invalid_request", 400, "Malformed request");

    public static readonly ProblemCode InvalidHost = new("invalid_host", 400, "Invalid host");

    // 401: no or invalid credential. Callers cannot tell "unknown" from "wrong".
    public static readonly ProblemCode Unauthenticated = new("unauthenticated", 401, "Authentication required");
    public static readonly ProblemCode InvalidCredentials = new("invalid_credentials", 401, "Invalid username or password");
    public static readonly ProblemCode InvalidToken = new("invalid_token", 401, "Invalid or expired token");

    // 403: authenticated but not allowed, decided before any object lookup.
    public static readonly ProblemCode Forbidden = new("forbidden", 403, "Access denied");
    public static readonly ProblemCode InsufficientScope = new("insufficient_scope", 403, "The token does not have the required scope");
    public static readonly ProblemCode CredentialNotAllowed = new("credential_not_allowed", 403, "This operation needs a signed-in session");
    public static readonly ProblemCode CsrfInvalid = new("csrf_invalid", 403, "CSRF check failed");
    public static readonly ProblemCode OriginNotAllowed = new("origin_not_allowed", 403, "Origin not allowed");

    // 404: missing or owned by someone else; the two are indistinguishable.
    public static readonly ProblemCode NotFound = new("not_found", 404, "Not found");
    public static readonly ProblemCode MethodNotAllowed = new("method_not_allowed", 405, "Method not allowed");
    public static readonly ProblemCode RequestTimeout = new("request_timeout", 408, "Request timed out");

    // 409/412/428: state conflicts and optimistic concurrency.
    public static readonly ProblemCode Conflict = new("conflict", 409, "The request conflicts with the current state");
    public static readonly ProblemCode IdempotencyKeyReused = new("idempotency_key_reused", 409, "This Idempotency-Key was already used for a different request");
    public static readonly ProblemCode MutationIdReused = new("mutation_id_reused", 409, "This client mutation ID was already used for a different capture");
    public static readonly ProblemCode PreconditionFailed = new("precondition_failed", 412, "The resource changed since you loaded it");
    public static readonly ProblemCode PreconditionRequired = new("precondition_required", 428, "An If-Match header is required");

    public static readonly ProblemCode PayloadTooLarge = new("payload_too_large", 413, "Request body too large");
    public static readonly ProblemCode UnsupportedMediaType = new("unsupported_media_type", 415, "Unsupported media type");

    // 422: well-formed but semantically invalid.
    public static readonly ProblemCode ValidationFailed = new("validation_failed", 422, "Request validation failed");
    public static readonly ProblemCode PasswordPolicy = new("password_policy", 422, "The new password is not acceptable");
    public static readonly ProblemCode InvalidCurrentPassword = new("invalid_current_password", 422, "The current password is incorrect");

    public static readonly ProblemCode TooManyAttempts = new("too_many_attempts", 429, "Too many attempts. Try again later.");
    public static readonly ProblemCode InternalError = new("internal_error", 500, "Unexpected error");
    public static readonly ProblemCode ServiceUnavailable = new("service_unavailable", 503, "Service unavailable");
    public static readonly ProblemCode QuotaExceeded = new("quota_exceeded", 507, "Storage quota exceeded");

    /// <summary>Status-only fallback for a response that carries no code of its own.</summary>
    public static readonly ProblemCode RequestFailed = new("request_failed", 400, "Request failed");

    public static IReadOnlyList<ProblemCode> All { get; } =
    [
        InvalidRequest, InvalidHost, Unauthenticated, InvalidCredentials, InvalidToken, Forbidden, InsufficientScope, CredentialNotAllowed,
        CsrfInvalid, OriginNotAllowed, NotFound, MethodNotAllowed, RequestTimeout, Conflict, IdempotencyKeyReused, MutationIdReused,
        PreconditionFailed, PreconditionRequired, PayloadTooLarge, UnsupportedMediaType, ValidationFailed, PasswordPolicy,
        InvalidCurrentPassword, TooManyAttempts, InternalError, ServiceUnavailable, QuotaExceeded, RequestFailed,
    ];

    /// <summary>The code for a response that has only a status (a framework-generated 405, Kestrel's 413).</summary>
    public static ProblemCode ForStatus(int status) => status switch
    {
        400 => InvalidRequest,
        401 => Unauthenticated,
        403 => Forbidden,
        404 => NotFound,
        405 => MethodNotAllowed,
        408 => RequestTimeout,
        409 => Conflict,
        412 => PreconditionFailed,
        413 => PayloadTooLarge,
        415 => UnsupportedMediaType,
        422 => ValidationFailed,
        428 => PreconditionRequired,
        429 => TooManyAttempts,
        507 => QuotaExceeded,
        503 => ServiceUnavailable,
        >= 500 => InternalError,
        _ => RequestFailed with { Status = status },
    };
}
