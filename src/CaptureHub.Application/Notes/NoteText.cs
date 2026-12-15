using System.Text;
using CaptureHub.Domain.Notes;

namespace CaptureHub.Application.Notes;

/// <summary>
/// What may be stored as note text. All user text is untrusted: it is stored exactly as sent (the body is never rewritten),
/// but a value PostgreSQL cannot hold is refused up front with a 422 instead of surfacing as a database error.
/// </summary>
public static class NoteText
{
    /// <summary>Length in Unicode characters (code points), the unit the database column limits count.</summary>
    public static int Length(string text)
    {
        var count = 0;
        foreach (var _ in text.EnumerateRunes())
        {
            count++;
        }

        return count;
    }

    /// <summary>True when the text has at most <paramref name="maxLength"/> characters. Cheap for the common short case.</summary>
    public static bool FitsIn(string text, int maxLength) => text.Length <= maxLength || Length(text) <= maxLength;

    /// <summary>NUL cannot be stored in a PostgreSQL text column, and an unpaired surrogate is not valid text at all.</summary>
    public static bool IsStorable(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '\0')
            {
                return false;
            }

            if (char.IsHighSurrogate(c))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(c))
            {
                return false;
            }
        }

        return true;
    }

    public static bool IsBlank(string? text) => string.IsNullOrWhiteSpace(text);

    /// <summary>
    /// Title normalization: outer whitespace removed, blank becomes absent. The title is a label, so this is the only text the
    /// server normalizes; the body is kept byte for byte.
    /// </summary>
    public static string? NormalizeTitle(string? title) => IsBlank(title) ? null : title!.Trim();

    public const int SnippetLength = 200;

    /// <summary>
    /// A plain-text excerpt for list rows: whitespace runs collapsed to one space, cut at <see cref="SnippetLength"/> characters
    /// on a character boundary, with an ellipsis when something was cut. It is text, never markup; the client renders it as text.
    /// </summary>
    public static string Snippet(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return string.Empty;
        }

        var collapsed = new StringBuilder(Math.Min(body.Length, SnippetLength * 4));
        var pendingSpace = false;
        foreach (var rune in body.EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                pendingSpace = collapsed.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                collapsed.Append(' ');
                pendingSpace = false;
            }

            collapsed.Append(rune.ToString());
            if (collapsed.Length > SnippetLength * 2)
            {
                break; // far more than a snippet needs; never copy a 100 000 character body
            }
        }

        var text = collapsed.ToString();
        return Length(text) <= SnippetLength ? text : Cut(text);
    }

    private static string Cut(string text)
    {
        var count = 0;
        var index = 0;
        foreach (var rune in text.EnumerateRunes())
        {
            if (count == SnippetLength)
            {
                break;
            }

            index += rune.Utf16SequenceLength;
            count++;
        }

        return text[..index].TrimEnd() + "…";
    }
}
