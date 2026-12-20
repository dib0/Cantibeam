namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Lays lyrics out again in blocks of a fixed number of lines: every blank line is removed, then a blank line
/// is put after each group of lines. A section title such as "Verse 1" or "Chorus" always starts a new block,
/// and chord lines and lines with only a {comment} stay with the lyric line under them without counting as a line. A non-breaking space line
/// (an empty line meant to stay inside a slide) is kept and counts as a line.
/// </summary>
public static class LyricsFormatter
{
    public const int MinLines = 1;
    public const int MaxLines = 10;

    /// <param name="lyrics">The lyrics, in the usual format with blank lines between blocks.</param>
    /// <param name="linesPerBlock">How many lyric lines go in a block.</param>
    /// <param name="firstLineIsTitle">
    /// True to keep the first line on its own, as the song's title. Ignored when the first line is a section title.
    /// </param>
    public static string Reformat(string? lyrics, int linesPerBlock, bool firstLineIsTitle)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(linesPerBlock, MinLines);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(linesPerBlock, MaxLines);
        if (string.IsNullOrWhiteSpace(lyrics))
        {
            return lyrics ?? string.Empty;
        }

        var raw = LyricsComments.OnOneLine(lyrics.ReplaceLineEndings("\n")).Split('\n');
        var lines = new List<string>();
        var closing = new HashSet<int>(); // The comments that end a block: they stay with the line above them.
        for (var i = 0; i < raw.Length; i++)
        {
            if (IsBlank(raw[i]))
            {
                continue;
            }

            if (EndsBlock(raw, i))
            {
                closing.Add(lines.Count);
            }

            lines.Add(raw[i].TrimEnd() is { Length: > 0 } trimmed ? trimmed : raw[i]);
        }

        var blocks = new List<List<string>>();
        var block = new List<string>();
        var count = 0;
        var pending = new List<string>(); // Chords and comments waiting for the line they belong to.

        void Flush()
        {
            if (block.Count > 0)
            {
                blocks.Add(block);
            }

            block = [];
            count = 0;
        }

        var start = 0;
        if (firstLineIsTitle)
        {
            // The title, with any chord lines above it.
            var first = lines.FindIndex(l => TypeOf(l) != LineType.Chords && !LyricsComments.IsCommentLine(l));
            if (first >= 0 && TypeOf(lines[first]) != LineType.Title)
            {
                start = first + 1;
                blocks.Add(lines.GetRange(0, start));
            }
        }

        for (var i = start; i < lines.Count; i++)
        {
            var line = lines[i];
            if (LyricsComments.IsCommentLine(line))
            {
                (closing.Contains(i) ? block : pending).Add(line);
                continue;
            }

            switch (TypeOf(line))
            {
                case LineType.Title:
                    // Chords without words end the section before; a comment above the title goes with the title.
                    var comment = pending.FindIndex(LyricsComments.IsCommentLine);
                    block.AddRange(comment < 0 ? pending : pending.Take(comment));
                    Flush();
                    block.AddRange(comment < 0 ? [] : pending.Skip(comment));
                    pending.Clear();
                    block.Add(line);
                    break;
                case LineType.Chords:
                    pending.Add(line);
                    break;
                default:
                    if (count == linesPerBlock)
                    {
                        Flush();
                    }

                    block.AddRange(pending);
                    pending.Clear();
                    block.Add(line);
                    count++;
                    break;
            }
        }

        block.AddRange(pending);
        Flush();
        return string.Join("\n\n", blocks.Select(b => string.Join('\n', b)));
    }

    // A comment behind a title or chords does not make it another line.
    private static LineType TypeOf(string line) => LineTypeChecker.GetLineType(LyricsComments.Bare(line));

    private static bool IsBlank(string line) => string.IsNullOrWhiteSpace(line) && !line.Contains((char)0xA0, StringComparison.Ordinal);

    /// <summary>Whether line <paramref name="i"/> is a comment under other lines of its block, with none after it.</summary>
    private static bool EndsBlock(string[] lines, int i)
    {
        if (!LyricsComments.IsCommentLine(lines[i]))
        {
            return false;
        }

        var (before, after) = (i - 1, i + 1);
        while (before >= 0 && LyricsComments.IsCommentLine(lines[before]))
        {
            before--;
        }

        while (after < lines.Length && LyricsComments.IsCommentLine(lines[after]))
        {
            after++;
        }

        return before >= 0 && !IsBlank(lines[before]) && (after == lines.Length || IsBlank(lines[after]));
    }
}
