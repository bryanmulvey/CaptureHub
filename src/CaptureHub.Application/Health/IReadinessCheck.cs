namespace CaptureHub.Application.Health;

/// <summary>
/// One named readiness probe. Implementations must never put personal data, paths, hostnames or
/// credentials into exceptions that could surface; the host only reports ok/fail per check name.
/// </summary>
public interface IReadinessCheck
{
    string Name { get; }

    Task<bool> CheckAsync(CancellationToken cancellationToken);
}
