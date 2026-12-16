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

    /// <summary>
    /// The opposite of <see cref="Split"/>: puts each chord of <paramref name="chordLine"/> into <paramref name="lyric"/>
    /// at its column, as [G]. Chords past the end of the lyric are added after it, a space apart.
    /// </summary>
    public static string Merge(string chordLine, string lyric)
    {
        ArgumentNullException.ThrowIfNull(chordLine);
        ArgumentNullException.ThrowIfNull(lyric);
        var chords = new List<(int Column, string Chord)>();
        var i = 0;
        while (i < chordLine.Length)
        {
            if (char.IsWhiteSpace(chordLine[i]))
            {
                i++;
                continue;
            }

            var start = i;
            while (i < chordLine.Length && !char.IsWhiteSpace(chordLine[i]))
            {
                i++;
            }

            chords.Add((start, chordLine[start..i]));
        }

        if (chords.Count == 0)
        {
            return lyric;
        }

        var merged = new StringBuilder(lyric.Length + (chords.Count * 4));
        var at = 0;
        foreach (var (column, chord) in chords)
        {
            if (column > at && at < lyric.Length)
            {
                var upTo = Math.Min(column, lyric.Length);
                merged.Append(lyric, at, upTo - at);
                at = upTo;
            }

            if (at >= lyric.Length && merged.Length > 0 && merged[^1] != ' ')
            {
                merged.Append(' ');
            }

            merged.Append('[').Append(chord).Append(']');
        }

        if (at < lyric.Length)
        {
            merged.Append(lyric, at, lyric.Length - at);
        }

        return merged.ToString();
    }

    /// <summary>
    /// Lyrics as typed in the song editor, with chords inline as in "[G]Amazing [C]grace", turned into a chord line
    /// above each such lyric line. Only lines where every [...] is a chord name are changed, so "[Chorus]" or "[2x]"
    /// stay as typed; lines without brackets, chord lines and section titles are left alone.
    /// </summary>
    public static string FromTyped(string lyrics)
    {
        ArgumentNullException.ThrowIfNull(lyrics);
        if (!lyrics.Contains('[', StringComparison.Ordinal))
        {
            return lyrics;
        }

        var newline = lyrics.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var output = new List<string>();
        foreach (var line in lyrics.Split('\n'))
        {
            var text = line.TrimEnd('\r');
            if (!HasOnlyChordsInBrackets(text))
            {
                output.Add(text);
                continue;
            }

            output.AddRange(ToChordLines([text]));
        }

        return string.Join(newline, output);
    }

    private static bool HasOnlyChordsInBrackets(string line)
    {
        var any = false;
        var i = line.IndexOf('[', StringComparison.Ordinal);
        while (i >= 0)
        {
            var end = line.IndexOf(']', i + 1);
            if (end < 0)
            {
                return false;
            }

            if (!LineTypeChecker.IsChordName(line[(i + 1)..end].Trim()))
            {
                return false;
            }

            any = true;
            i = line.IndexOf('[', end + 1);
        }

        return any;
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
