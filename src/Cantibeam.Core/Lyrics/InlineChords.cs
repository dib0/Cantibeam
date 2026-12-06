using System.Text;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Converts lyrics with inline chords ("A[G]mazing [C]grace", as in ChordPro and OpenLP) to the
/// chords-above-lyrics lines Cantibeam and Quelea use.
/// </summary>
public static class InlineChords
{
    /// <summary>Splits one line into a chord line (empty when there are no chords) and the lyric.</summary>
    public static (string Chords, string Lyrics) Split(string line, char open = '[', char close = ']')
    {
        ArgumentNullException.ThrowIfNull(line);
        if (line.IndexOf(open, StringComparison.Ordinal) < 0)
        {
            return (string.Empty, line);
        }

        var lyric = new StringBuilder(line.Length);
        var chords = new StringBuilder();
        var i = 0;
        while (i < line.Length)
        {
            var c = line[i];
            var end = c == open ? line.IndexOf(close, i + 1) : -1;
            if (end < 0)
            {
                lyric.Append(c);
                i++;
                continue;
            }

            var chord = line[(i + 1)..end].Trim();
            i = end + 1;
            if (chord.Length == 0)
            {
                continue;
            }

            // A chord goes at the lyric's current column, or a space after the previous chord.
            var column = Math.Max(lyric.Length, chords.Length == 0 ? 0 : chords.Length + 1);
            // Two chords over one syllable shift right; the lyric itself is never padded, since it is projected.
            chords.Append(' ', column - chords.Length).Append(chord);
        }

        return (chords.ToString(), lyric.ToString().TrimEnd());
    }

    /// <summary>Converts every line of a block; lines with chords get a chord line above them.</summary>
    public static IEnumerable<string> ToChordLines(IEnumerable<string> lines, char open = '[', char close = ']')
    {
        ArgumentNullException.ThrowIfNull(lines);
        foreach (var line in lines)
        {
            var (chords, lyric) = Split(line, open, close);
            if (chords.Length > 0)
            {
                // Mark it explicitly: a chord line must never be mistaken for lyrics or a title.
                yield return LineTypeChecker.IsChords(chords) ? chords : chords + "//chords";
            }

            if (lyric.Length > 0 || chords.Length == 0)
            {
                yield return lyric;
            }
        }
    }
}
