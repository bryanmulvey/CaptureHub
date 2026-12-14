namespace CaptureHub.Application.Auth;

/// <summary>Why a candidate password was refused. Codes are stable; wording belongs to the caller.</summary>
public enum PasswordViolation
{
    TooShort,
    TooLong,
    Blank,
    ContainsUsername,
    SameAsCurrent,
}

/// <summary>
/// Password rules (spec 08): at least 14 characters, no composition rules, no truncation. The upper bound exists
/// only so an attacker cannot make the server hash megabytes (the contract caps at 1024).
/// </summary>
public static class PasswordPolicy
{
    public const int MinLength = 14;
    public const int MaxLength = 1024;

    public static IReadOnlyList<PasswordViolation> Validate(string username, string password, string? currentPassword = null)
    {
        var violations = new List<PasswordViolation>();

        // Reject absurd input before enumerating it: no password legitimately exceeds the cap by this much.
        if (password.Length > MaxLength * 2)
        {
            return [PasswordViolation.TooLong];
        }

        var characters = CountCharacters(password);
        if (characters < MinLength)
        {
            violations.Add(PasswordViolation.TooShort);
        }
        else if (characters > MaxLength)
        {
            violations.Add(PasswordViolation.TooLong);
        }

        if (string.IsNullOrWhiteSpace(password))
        {
            violations.Add(PasswordViolation.Blank);
        }

        if (username.Length >= 3 && password.Contains(username, StringComparison.OrdinalIgnoreCase))
        {
            violations.Add(PasswordViolation.ContainsUsername);
        }

        if (currentPassword is not null && string.Equals(password, currentPassword, StringComparison.Ordinal))
        {
            violations.Add(PasswordViolation.SameAsCurrent);
        }

        return violations;
    }

    /// <summary>Counts Unicode characters (code points), the unit the contract's minLength/maxLength use.</summary>
    public static int CountCharacters(string value)
    {
        var count = 0;
        foreach (var _ in value.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    public static string Describe(PasswordViolation violation) => violation switch
    {
        PasswordViolation.TooShort => $"Use at least {MinLength} characters.",
        PasswordViolation.TooLong => $"Use at most {MaxLength} characters.",
        PasswordViolation.Blank => "The password cannot be blank.",
        PasswordViolation.ContainsUsername => "The password cannot contain the username.",
        PasswordViolation.SameAsCurrent => "Choose a password different from the current one.",
        _ => "The password is not acceptable.",
    };
}
