using System.Text;

namespace CaptureHub.Host.Configuration;

/// <summary>
/// Fails startup if the runtime cannot do the Unicode work the data model depends on. In .NET's
/// invariant-globalization mode (or without ICU) string.Normalize silently returns its input unchanged,
/// which would let visually identical tag names coexist and break uniqueness without any error.
/// </summary>
public static class RuntimeSelfCheck
{
    public static void EnsureOrThrow()
    {
        var problems = new List<string>();

        // Fullwidth "Home" must fold to ASCII under NFKC (spec 04: tag names are NFKC-normalized).
        if (!"Ｈｏｍｅ".Normalize(NormalizationForm.FormKC).Equals("Home", StringComparison.Ordinal))
        {
            problems.Add("Unicode normalization (NFKC) is not functional: ICU is missing or InvariantGlobalization is enabled. Use a runtime image that includes ICU.");
        }

        if (problems.Count > 0)
        {
            throw new AppConfigurationException(problems);
        }
    }
}
