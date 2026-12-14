using CaptureHub.Application.Health;

namespace CaptureHub.Infrastructure.Storage;

public sealed class StorageReadinessCheck(DataRoot dataRoot) : IReadinessCheck
{
    public string Name => "storage";

    public Task<bool> CheckAsync(CancellationToken cancellationToken) => Task.FromResult(dataRoot.IsWritable());
}
