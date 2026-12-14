namespace CaptureHub.Domain;

/// <summary>
/// Every domain row belongs to exactly one owner (spec 04). The owner ID is set from the authenticated identity by the
/// use case, never copied from a request.
/// </summary>
public interface IOwnedEntity
{
    Guid OwnerId { get; }
}
