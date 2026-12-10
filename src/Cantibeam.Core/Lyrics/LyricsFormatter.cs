namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Lays lyrics out again in blocks of a fixed number of lines: every blank line is removed, then a blank line
/// is put after each group of lines. A section title such as "Verse 1" or "Chorus" always starts a new block,
/// and chord lines stay with the lyric line under them without counting as a line. A non-breaking space line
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

        var lines = lyrics.ReplaceLineEndings("\n").Split('\n')
            .Where(l => !string.IsNullOrWhiteSpace(l) || l.Contains((char)0xA0, StringComparison.Ordinal))
            .Select(l => l.TrimEnd() is { Length: > 0 } trimmed ? trimmed : l)
            .ToList();
        var blocks = new List<List<string>>();
        var block = new List<string>();
        var count = 0;
        var pendingChords = new List<string>();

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
            var first = lines.FindIndex(l => LineTypeChecker.GetLineType(l) != LineType.Chords);
            if (first >= 0 && LineTypeChecker.GetLineType(lines[first]) != LineType.Title)
            {
                start = first + 1;
                blocks.Add(lines.GetRange(0, start));
            }
        }

        for (var i = start; i < lines.Count; i++)
        {
            var line = lines[i];
            switch (LineTypeChecker.GetLineType(line))
            {
                case LineType.Title:
                    block.AddRange(pendingChords);
                    pendingChords.Clear();
                    Flush();
                    block.Add(line);
                    break;
                case LineType.Chords:
                    pendingChords.Add(line);
                    break;
                default:
                    if (count == linesPerBlock)
                    {
                        Flush();
                    }

                    block.AddRange(pendingChords);
                    pendingChords.Clear();
                    block.Add(line);
                    count++;
                    break;
            }
        }

        block.AddRange(pendingChords);
        Flush();
        return string.Join("\n\n", blocks.Select(b => string.Join('\n', b)));
    }
}
