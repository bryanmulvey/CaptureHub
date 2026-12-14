using CaptureHub.Infrastructure.Storage;

namespace CaptureHub.Tests.Unit;

public sealed class DataRootTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"ch-root-{Guid.NewGuid():N}");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
        else if (File.Exists(_root))
        {
            File.Delete(_root);
        }
    }

    [Fact]
    public void Creates_the_private_layout_and_is_writable()
    {
        var root = new DataRoot(_root);
        root.EnsureWritable();
        Assert.All(DataRoot.SubdirectoryNames, n => Assert.True(Directory.Exists(Path.Combine(_root, n))));
        Assert.True(root.IsWritable());
        Assert.Empty(Directory.GetFiles(root.Blobs)); // probe files are cleaned up
    }

    [Fact]
    public void Inaccessible_root_fails_with_a_path_only_message()
    {
        File.WriteAllText(_root, "i am a file, not a directory");
        var ex = Assert.Throws<InvalidOperationException>(() => new DataRoot(_root).EnsureWritable());
        Assert.StartsWith("DATA_ROOT is not usable", ex.Message);
    }

    [Fact]
    public void Readiness_detects_a_subdirectory_replaced_by_a_file()
    {
        var root = new DataRoot(_root);
        root.EnsureWritable();
        Directory.Delete(root.Blobs);
        File.WriteAllText(root.Blobs, "x");
        Assert.False(root.IsWritable());
    }
}
