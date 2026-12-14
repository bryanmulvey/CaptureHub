namespace CaptureHub.Application.Auth;

/// <summary>Rules for owner usernames created by the operator. Login is lenient so it never reveals them.</summary>
public static class UsernameRules
{
    public const int MinLength = 3;
    public const int MaxLength = 64;
    public const int LoginMaxLength = 100;

    private const string Allowed = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-._@+";

    /// <summary>ASCII only: it keeps usernames unambiguous (no look-alike characters) and comparisons culture-free.</summary>
    public static bool IsValidForCreation(string? username) =>
        username is { Length: >= MinLength and <= MaxLength } && username.All(c => Allowed.Contains(c, StringComparison.Ordinal));

    public static string Describe() =>
        $"Use {MinLength} to {MaxLength} letters, digits or - . _ @ +.";

    /// <summary>The case-insensitive key shared by lookup and throttling. Callers must bound the length first.</summary>
    public static string Normalize(string username) => username.Trim().ToUpperInvariant();
}
