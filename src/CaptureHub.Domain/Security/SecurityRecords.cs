using NodaTime;

namespace CaptureHub.Domain.Security;

/// <summary>Remembers a capture's outcome so a retried client mutation never creates a second note (spec 06).</summary>
public sealed class CaptureLedgerEntry : IOwnedEntity
{
    public Guid OwnerId { get; set; }

    /// <summary>Chosen by the client, durable across retries.</summary>
    public Guid ClientMutationId { get; set; }

    /// <summary>SHA-256 of the canonical request, lowercase hex.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>Minimal IDs and the original outcome as JSON; never note text.</summary>
    public string Result { get; set; } = "{}";

    public Instant CreatedAt { get; set; }
}

/// <summary>A stored successful response for an Idempotency-Key, replayed for seven days.</summary>
public sealed class IdempotencyRecord : IOwnedEntity
{
    public Guid OwnerId { get; set; }

    public string Method { get; set; } = string.Empty;

    /// <summary>The concrete request path including target IDs, so the same key on another target is a different record.</summary>
    public string Route { get; set; } = string.Empty;

    public string Key { get; set; } = string.Empty;

    public string Fingerprint { get; set; } = string.Empty;

    public int ResponseStatus { get; set; }

    /// <summary>The response body exactly as first sent (possibly empty), stored as text so a replay is byte-identical.</summary>
    public string Response { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }

    public Instant ExpiresAt { get; set; }
}

/// <summary>Personal access token. Only a hash is stored; the raw token is shown once at creation (T14).</summary>
public sealed class ApiToken : IOwnedEntity
{
    public Guid Id { get; set; }

    public Guid OwnerId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>Public, random lookup prefix (not secret).</summary>
    public string Prefix { get; set; } = string.Empty;

    /// <summary>SHA-256 of the secret part.</summary>
    public byte[] Hash { get; set; } = [];

    public string[] Scopes { get; set; } = [];

    public Instant CreatedAt { get; set; }

    public Instant? ExpiresAt { get; set; }

    public Instant? LastUsedAt { get; set; }

    public Instant? RevokedAt { get; set; }
}

/// <summary>Security-relevant event. Never carries note text, credentials or private URLs.</summary>
public sealed class AuditEvent
{
    public Guid Id { get; set; }

    /// <summary>Null when no owner is known (for example a failed login for an unknown name).</summary>
    public Guid? OwnerId { get; set; }

    public string ActorKind { get; set; } = string.Empty;

    public Guid? ActorId { get; set; }

    public string Action { get; set; } = string.Empty;

    public string? TargetType { get; set; }

    public Guid? TargetId { get; set; }

    public string Outcome { get; set; } = string.Empty;

    public string CorrelationId { get; set; } = string.Empty;

    public Instant CreatedAt { get; set; }
}
