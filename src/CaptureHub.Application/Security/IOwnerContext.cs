namespace CaptureHub.Application.Security;

/// <summary>
/// The owner the current operation runs for. It is filled from the authenticated identity (cookie session, personal
/// access token or OAuth token) or, for background work, by the job for the owner it processes. It is never read from a
/// request body. Data access fails closed: with no owner set, owned rows are invisible.
/// </summary>
public interface IOwnerContext
{
    bool HasOwner { get; }

    /// <summary>Throws when no owner is set, so code that forgets to scope fails loudly instead of leaking.</summary>
    Guid OwnerId { get; }
}

public sealed class OwnerContext : IOwnerContext
{
    private Guid? _ownerId;

    public bool HasOwner => _ownerId is not null;

    public Guid OwnerId => _ownerId ?? throw new InvalidOperationException("No owner is set for this operation.");

    /// <summary>Sets the owner once per scope. Setting a different owner afterwards is a bug and throws.</summary>
    public void Set(Guid ownerId)
    {
        if (ownerId == Guid.Empty)
        {
            throw new ArgumentException("An owner ID is required.", nameof(ownerId));
        }

        if (_ownerId is { } existing && existing != ownerId)
        {
            throw new InvalidOperationException("The owner of this operation cannot change.");
        }

        _ownerId = ownerId;
    }
}
