namespace CaptureHub.Infrastructure.Storage;

/// <summary>
/// The private data volume layout (spec 09): blobs, staging, transfers and the Data Protection key ring.
/// Nothing under this root is ever served directly.
/// </summary>
public sealed class DataRoot
{
    public static readonly string[] SubdirectoryNames = ["blobs", "staging", "transfers", "keys"];

    public DataRoot(string root)
    {
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string Blobs => Path.Combine(Root, "blobs");

    public string Staging => Path.Combine(Root, "staging");

    public string Transfers => Path.Combine(Root, "transfers");

    public string Keys => Path.Combine(Root, "keys");

    /// <summary>Creates the layout and verifies every directory is writable. Throws with a path-only message.</summary>
    public void EnsureWritable()
    {
        foreach (var name in SubdirectoryNames)
        {
            var directory = Path.Combine(Root, name);
            try
            {
                Directory.CreateDirectory(directory);
                Probe(directory);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new InvalidOperationException($"DATA_ROOT is not usable: '{directory}' is not a writable directory.");
            }
        }
    }

    /// <summary>Non-throwing writability check used by readiness.</summary>
    public bool IsWritable()
    {
        try
        {
            foreach (var name in SubdirectoryNames)
            {
                Probe(Path.Combine(Root, name));
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void Probe(string directory)
    {
        var probe = Path.Combine(directory, $".probe-{Guid.NewGuid():N}");
        File.WriteAllBytes(probe, [0]);
        File.Delete(probe);
    }
}
