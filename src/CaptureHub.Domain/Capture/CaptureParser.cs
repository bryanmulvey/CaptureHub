using System.Text;
using CaptureHub.Domain.Notes;

namespace CaptureHub.Domain.Capture;

/// <summary>Codes of the non-fatal findings a capture can report next to its result (spec 05).</summary>
public static class CaptureWarningCodes
{
    /// <summary>The text looked like a command this server does not (or cannot yet) carry out; it was saved as a plain note.</summary>
    public const string CommandUnrecognized = "command_unrecognized";

    /// <summary>Some hashtags were left in the text because they would have passed a tag limit.</summary>
    public const string TagLimitReached = "tag_limit_reached";

    /// <summary>A hashtag named a tag that does not exist and the caller may not create tags, so the hashtag stayed in the text.</summary>
    public const string TagNotCreated = "tag_not_created";
}

/// <summary>A finding to report with the result. The message is fixed text and never contains anything the person wrote.</summary>
public readonly record struct CaptureWarning(string Code, string Message);

/// <summary>One recognised hashtag: the name as typed (without <c>#</c>) and where <c>#name</c> sits in <see cref="ParsedCapture.Text"/>.</summary>
public readonly record struct HashtagToken(string Name, int Start, int End)
{
    public string NormalizedName => TagRules.NormalizeName(Name);
}

/// <summary>What the parser found. <see cref="Text"/> is the capture text with any leading command removed and outer whitespace trimmed.</summary>
public sealed record ParsedCapture(string Text, bool Pin, IReadOnlyList<HashtagToken> Hashtags, IReadOnlyList<CaptureWarning> Warnings)
{
    /// <summary>
    /// The note body: <see cref="Text"/> without the hashtags named in <paramref name="applied"/> (compared on the normalised name).
    /// The space a removed hashtag leaves behind goes with it, so "Buy #home batteries" reads "Buy batteries". A hashtag that was
    /// not applied stays in the text exactly as typed.
    /// </summary>
    public string BuildBody(IReadOnlySet<string> applied)
    {
        var text = Text;
        var removals = Hashtags.Where(h => applied.Contains(h.NormalizedName)).OrderByDescending(h => h.Start).ToList();
        if (removals.Count == 0)
        {
            return text;
        }

        var builder = new StringBuilder(text);
        foreach (var token in removals)
        {
            var start = token.Start;
            var end = token.End;
            var before = start;
            while (before > 0 && IsHorizontalSpace(builder[before - 1]))
            {
                before--;
            }

            var after = end;
            while (after < builder.Length && IsHorizontalSpace(builder[after]))
            {
                after++;
            }

            var atLineStart = before == 0 || builder[before - 1] == '\n';
            var atLineEnd = after == builder.Length || builder[after] is '\r' or '\n';
            if (atLineStart)
            {
                end = after; // "#home Buy": the space after the tag goes, the indentation before it stays
            }
            else if (atLineEnd)
            {
                start = before; // "Buy #home": the space before the tag goes
                end = after;
            }
            else if (after > end)
            {
                end = after; // "Buy #home batteries": one of the two gaps goes
            }
            else if (before < start)
            {
                start = before; // "(see #home)" and "Buy #home, then": the tag leaves with the space before it
            }

            builder.Remove(start, end - start);
        }

        return builder.ToString().Trim();
    }

    private static bool IsHorizontalSpace(char c) => c is ' ' or '\t';
}

/// <summary>
/// The deterministic command and hashtag grammar of <c>capture</c> (spec 05). It is a pure function of the text: no clock, no
/// database, no network, nothing that varies between runs, so a retried capture is parsed the same way every time.
/// <para>
/// Recognised here: <c>#pin</c> as the first word, and <c>#tag</c> tokens anywhere outside URLs, code and escaped <c>\#</c>.
/// The list and reminder commands (<c>#createlist</c>, <c>Add X to Y</c>, <c>Remind me …</c>) belong to T08 and T12; until then
/// <c>#createlist</c> is reserved (never a tag) and falls back to a plain note with a warning, and the other two are plain text.
/// </para>
/// </summary>
public static class CaptureParser
{
    public const string PinCommand = "pin";
    public const string CreateListCommand = "createlist";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.Ordinal) { PinCommand, CreateListCommand };

    /// <summary>Text that may directly follow a hashtag: the end, whitespace, or closing/sentence punctuation.</summary>
    private const string TrailingPunctuation = ".,;:!?)]}\"'";

    /// <summary>Text that may directly precede one, besides the start of a line and whitespace.</summary>
    private const string LeadingPunctuation = "([{\"'";

    public static ParsedCapture Parse(string? rawText, bool recognizeCommands)
    {
        var text = (rawText ?? string.Empty).Trim();
        if (!recognizeCommands || text.Length == 0)
        {
            return new ParsedCapture(text, false, [], []);
        }

        var warnings = new List<CaptureWarning>();
        var pin = false;

        var first = FirstWord(text, out var firstEnd);
        if (first.Equals("#" + PinCommand, StringComparison.OrdinalIgnoreCase))
        {
            var rest = text[firstEnd..].TrimStart();
            if (rest.Length == 0)
            {
                warnings.Add(new CaptureWarning(CaptureWarningCodes.CommandUnrecognized, "#pin needs some text after it, so the text was saved as a plain note."));
            }
            else
            {
                pin = true;
                text = rest;
            }
        }
        else if (first.Equals("#" + CreateListCommand, StringComparison.OrdinalIgnoreCase))
        {
            warnings.Add(new CaptureWarning(CaptureWarningCodes.CommandUnrecognized, "Creating a checklist from text is not available yet, so the text was saved as a plain note."));
        }

        return new ParsedCapture(text, pin, FindHashtags(text), warnings);
    }

    private static string FirstWord(string text, out int end)
    {
        end = 0;
        while (end < text.Length && !char.IsWhiteSpace(text[end]))
        {
            end++;
        }

        return text[..end];
    }

    /// <summary>All valid hashtags in <paramref name="text"/>, in order of appearance, each occurrence once (the same tag twice is two occurrences).</summary>
    private static List<HashtagToken> FindHashtags(string text)
    {
        var excluded = ExcludedSpans(text);
        var found = new List<HashtagToken>();
        var spanIndex = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '#')
            {
                continue;
            }

            while (spanIndex < excluded.Count && excluded[spanIndex].End <= i)
            {
                spanIndex++;
            }

            if (spanIndex < excluded.Count && excluded[spanIndex].Start <= i)
            {
                i = excluded[spanIndex].End - 1;
                continue;
            }

            if (!StartsToken(text, i) || ReadToken(text, i) is not { } token)
            {
                continue;
            }

            found.Add(token);
            i = token.End - 1;
        }

        return found;
    }

    private static bool StartsToken(string text, int hash)
    {
        if (hash == 0)
        {
            return true;
        }

        var previous = text[hash - 1];
        return char.IsWhiteSpace(previous) || LeadingPunctuation.Contains(previous, StringComparison.Ordinal); // `\#` and `word#` are not hashtags
    }

    private static HashtagToken? ReadToken(string text, int hash)
    {
        var end = hash + 1;
        var hasLetter = false;
        while (end < text.Length && IsTagCharacter(text[end]))
        {
            hasLetter |= char.IsLetter(text[end]);
            end++;
        }

        var length = end - hash - 1;
        if (length is 0 or > NoteLimits.TagNameMaxLength || !hasLetter)
        {
            return null; // "#", "# heading", "#123" (an issue number, not a tag) and anything too long stay plain text
        }

        if (end < text.Length && !char.IsWhiteSpace(text[end]) && !TrailingPunctuation.Contains(text[end], StringComparison.Ordinal))
        {
            return null; // "#home/work", "#a#b": not a clean token
        }

        var name = text.Substring(hash + 1, length);
        return ReservedNames.Contains(name.ToLowerInvariant()) ? null : new HashtagToken(name, hash, end);
    }

    private static bool IsTagCharacter(char c) => char.IsLetterOrDigit(c) || c is '_' or '-';

    private readonly record struct Span(int Start, int End);

    /// <summary>Fenced code blocks, inline code and URLs: a '#' inside any of them is never a hashtag. Sorted, non-overlapping.</summary>
    private static List<Span> ExcludedSpans(string text)
    {
        var spans = new List<Span>();
        FindFences(text, spans);
        FindInlineCode(text, spans);
        FindUrls(text, spans);
        spans.Sort((a, b) => a.Start.CompareTo(b.Start));

        var merged = new List<Span>(spans.Count);
        foreach (var span in spans)
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End)
            {
                merged[^1] = new Span(merged[^1].Start, Math.Max(merged[^1].End, span.End));
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    /// <summary>A line that starts (after up to three spaces) with three or more backticks or tildes opens a block that a line with at least as many closes; an unclosed block runs to the end.</summary>
    private static void FindFences(string text, List<Span> spans)
    {
        var lineStart = 0;
        var openStart = -1;
        var fenceChar = '\0';
        var fenceLength = 0;
        while (lineStart <= text.Length)
        {
            var lineEnd = text.IndexOf('\n', lineStart);
            var next = lineEnd < 0 ? text.Length : lineEnd + 1;
            var line = text.AsSpan(lineStart, (lineEnd < 0 ? text.Length : lineEnd) - lineStart);
            var indent = 0;
            while (indent < line.Length && indent < 4 && line[indent] == ' ')
            {
                indent++;
            }

            var run = 0;
            if (indent < 4 && indent < line.Length && line[indent] is '`' or '~')
            {
                var c = line[indent];
                while (indent + run < line.Length && line[indent + run] == c)
                {
                    run++;
                }

                if (run >= 3 && openStart < 0)
                {
                    openStart = lineStart;
                    fenceChar = c;
                    fenceLength = run;
                }
                else if (run >= 3 && openStart >= 0 && c == fenceChar && run >= fenceLength && line[(indent + run)..].Trim().IsEmpty)
                {
                    spans.Add(new Span(openStart, next));
                    openStart = -1;
                }
            }

            if (lineEnd < 0)
            {
                break;
            }

            lineStart = next;
        }

        if (openStart >= 0)
        {
            spans.Add(new Span(openStart, text.Length));
        }
    }

    /// <summary>`code` and ``code with ` inside``: a run of backticks closes at the next run of exactly the same length; an unmatched one is just text.</summary>
    private static void FindInlineCode(string text, List<Span> spans)
    {
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '`' || (i > 0 && text[i - 1] == '\\'))
            {
                continue;
            }

            var run = 1;
            while (i + run < text.Length && text[i + run] == '`')
            {
                run++;
            }

            var search = i + run;
            var close = -1;
            while (search < text.Length)
            {
                var candidate = text.IndexOf('`', search);
                if (candidate < 0)
                {
                    break;
                }

                var length = 1;
                while (candidate + length < text.Length && text[candidate + length] == '`')
                {
                    length++;
                }

                if (length == run)
                {
                    close = candidate + length;
                    break;
                }

                search = candidate + length;
            }

            if (close > 0)
            {
                spans.Add(new Span(i, close));
                i = close - 1;
            }
            else
            {
                i += run - 1;
            }
        }
    }

    /// <summary>An http(s) URL runs to the next whitespace or angle bracket, so `#section` inside it is a fragment, not a tag.</summary>
    private static void FindUrls(string text, List<Span> spans)
    {
        var search = 0;
        while (search < text.Length)
        {
            var found = text.IndexOf("http", search, StringComparison.OrdinalIgnoreCase);
            if (found < 0)
            {
                return;
            }

            var schemeEnd = found + 4;
            if (schemeEnd < text.Length && char.ToLowerInvariant(text[schemeEnd]) == 's')
            {
                schemeEnd++;
            }

            if (string.CompareOrdinal(text, schemeEnd, "://", 0, 3) == 0)
            {
                var end = schemeEnd + 3;
                while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not '<' and not '>')
                {
                    end++;
                }

                spans.Add(new Span(found, end));
                search = end;
            }
            else
            {
                search = found + 4;
            }
        }
    }
}
