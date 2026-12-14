using System.Text;
using CaptureHub.Host.Configuration;

namespace CaptureHub.Tests.Unit;

public sealed class RuntimeSelfCheckTests
{
    [Fact]
    public void Runtime_can_perform_NFKC_normalization()
    {
        // Guards the data model's tag-name uniqueness: without ICU Normalize() silently does nothing.
        Assert.Equal("Home", "Ｈｏｍｅ".Normalize(NormalizationForm.FormKC));
        Assert.Equal("fi", "ﬁ".Normalize(NormalizationForm.FormKC));
        RuntimeSelfCheck.EnsureOrThrow();
    }
}
