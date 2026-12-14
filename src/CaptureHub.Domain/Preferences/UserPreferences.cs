using NodaTime;

namespace CaptureHub.Domain.Preferences;

public static class PreferenceValues
{
    public static readonly IReadOnlyList<string> Themes = ["system", "light", "dark"];
    public static readonly IReadOnlyList<string> DefaultViews = ["list", "board", "grid", "calendar", "swipe"];
    public static readonly IReadOnlyList<string> WeekStarts = ["monday", "sunday"];
    public static readonly IReadOnlyList<string> FontScales = ["normal", "large"];
    public static readonly IReadOnlyList<string> ClockFormats = ["12h", "24h"];
}

/// <summary>One row per owner; the owner ID is the key.</summary>
public sealed class UserPreferences : IOwnedEntity
{
    public Guid OwnerId { get; set; }

    /// <summary>IANA zone ID.</summary>
    public string Timezone { get; set; } = "UTC";

    public string Theme { get; set; } = "system";

    public string DefaultView { get; set; } = "list";

    public string WeekStart { get; set; } = "monday";

    public bool HideCompleted { get; set; }

    public string FontScale { get; set; } = "normal";

    public string ClockFormat { get; set; } = "24h";

    public Instant UpdatedAt { get; set; }

    public long Version { get; set; } = 1;
}
