namespace CaptureHub.Domain.Notes;

public static class NoteType
{
    public const string Note = "note";
    public const string Checklist = "checklist";

    public static readonly IReadOnlyList<string> All = [Note, Checklist];
}

public static class NoteStatus
{
    public const string Active = "active";
    public const string Archived = "archived";
    public const string Trash = "trash";

    public static readonly IReadOnlyList<string> All = [Active, Archived, Trash];
}

public static class NoteSource
{
    public const string Web = "web";
    public const string Share = "share";
    public const string Api = "api";
    public const string Mcp = "mcp";
    public const string Import = "import";

    public static readonly IReadOnlyList<string> All = [Web, Share, Api, Mcp, Import];
}

public static class NoteTagOrigin
{
    public const string Manual = "manual";
    public const string Hashtag = "hashtag";
    public const string Rule = "rule";

    public static readonly IReadOnlyList<string> All = [Manual, Hashtag, Rule];
}

/// <summary>Length limits stated in spec 04, shared by the use cases and the database check constraints.</summary>
public static class NoteLimits
{
    public const int TitleMaxLength = 200;
    public const int BodyMaxLength = 100_000;
    public const int TagNameMaxLength = 64;
    public const int ChecklistItemTextMaxLength = 1000;
    public const int FilenameMaxLength = 255;
    public const int MediaTypeMaxLength = 128;
}
