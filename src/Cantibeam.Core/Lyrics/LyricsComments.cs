using System.Text;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Comments in lyrics for the operator: {repeat twice}. Text in braces is a comment unless it is a formatting tag such as
/// {b}, a live field such as {clock}, or a section title on a line of its own such as {Verse 1}. A comment may run over
/// several lines, but not over a blank one. The slides leave it out; the operator sees it as a note of the slide.
/// </summary>
public static partial class LyricsComments
{
    // Stands for a comment while the lyrics are divided in lines: a character from the private use area.
    private const char Mark = '\uF8F0';

    [GeneratedRegex(@"\{(?<text>(?:(?!\n[ \t]*\n)[^{}])*)\}")]
    private static partial Regex Braces();

    [GeneratedRegex(@"^(?:c|comment)\s*:\s*", RegexOptions.IgnoreCase)]
    private static partial Regex Prefix();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();

    [GeneratedRegex(" *\uF8F0(?: *\uF8F0)* *")]
    private static partial Regex Marks();

    /// <summary>Whether a line holds nothing but comments.</summary>
    public static bool IsCommentLine(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return Extract(line) is { Comments.Count: > 0 } marked && TakeMarks(marked.Text, out _).Length == 0;
    }

    /// <summary>A line without its comments, to see what kind of line it is.</summary>
    public static string Bare(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return TakeMarks(Extract(line).Text, out _);
    }

    /// <summary>The comments of a line, in braces, one after the other; empty when it has none.</summary>
    public static string Only(string line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return string.Join(' ', Extract(line).Comments.Select(c => "{" + c + "}"));
    }

    /// <summary>The lyrics (with \n line endings) with each comment that runs over several lines on one line, for work that goes line by line.</summary>
    public static string OnOneLine(string lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        return Braces().Replace(lyrics, match => match.Value.Contains('\n', StringComparison.Ordinal) ? Spaces().Replace(match.Value, " ") : match.Value);
    }

    /// <summary>The lyrics without their comments; a line that held nothing else goes too.</summary>
    public static string Remove(string? lyrics)
    {
        var (text, comments) = Extract((lyrics ?? string.Empty).ReplaceLineEndings("\n"));
        if (comments.Count == 0)
        {
            return lyrics ?? string.Empty;
        }

        var kept = new List<string>();
        foreach (var line in text.Split('\n'))
        {
            var rest = TakeMarks(line, out var count);
            if (count == 0 || rest.Length > 0)
            {
                kept.Add(rest);
            }
        }

        return string.Join('\n', kept);
    }

    /// <summary>The lyrics (with \n line endings) with a mark for each comment, and the comments in order.</summary>
    internal static (string Text, IReadOnlyList<string> Comments) Extract(string lyrics)
    {
        if (!lyrics.Contains('{', StringComparison.Ordinal))
        {
            return (lyrics, []);
        }

        var comments = new List<string>();
        var text = Braces().Replace(lyrics.Replace(Mark.ToString(), string.Empty, StringComparison.Ordinal), match =>
        {
            var inner = match.Groups["text"].Value;
            if (InlineFormat.IsTag(match.Value) || Schedules.SlideFields.HasField(match.Value) || (LineTypeChecker.IsBareTitle(inner) && IsWholeLine(match)))
            {
                return match.Value;
            }

            var comment = Prefix().Replace(Spaces().Replace(inner, " ").Trim(), string.Empty);
            if (comment.Length == 0)
            {
                return match.Value;
            }

            comments.Add(comment);
            return Mark.ToString();
        });
        return (text, comments);

        bool IsWholeLine(Match match)
        {
            var start = match.Index == 0 ? 0 : lyrics.LastIndexOf('\n', match.Index - 1) + 1;
            var end = lyrics.IndexOf('\n', match.Index + match.Length);
            return string.IsNullOrWhiteSpace(lyrics[start..match.Index]) && string.IsNullOrWhiteSpace(lyrics[(match.Index + match.Length)..(end < 0 ? lyrics.Length : end)]);
        }
    }

    /// <summary>A line of <see cref="Extract"/> without its marks, and how many comments it had.</summary>
    internal static string TakeMarks(string line, out int count)
    {
        count = line.Count(c => c == Mark);
        if (count == 0)
        {
            return line;
        }

        // Between two words one space stays; chords keep their places as long as the comment is at the end.
        var text = new StringBuilder();
        var from = 0;
        foreach (Match match in Marks().Matches(line))
        {
            text.Append(line, from, match.Index - from);
            from = match.Index + match.Length;
            if (match.Value.Contains(' ', StringComparison.Ordinal) && match.Index > 0 && from < line.Length)
            {
                text.Append(' ');
            }
        }

        return text.Append(line, from, line.Length - from).ToString() is var rest && string.IsNullOrWhiteSpace(rest) ? string.Empty : rest;
    }
}
