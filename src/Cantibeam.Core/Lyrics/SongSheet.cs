using System.Text.RegularExpressions;
using Cantibeam.Core.Songs;

namespace Cantibeam.Core.Lyrics;

/// <summary>A lyric line with the chord line written above it; either may be empty.</summary>
public sealed record SheetLine(string Chords, string Lyrics);

public sealed record SheetSection(string Title, IReadOnlyList<SheetLine> Lines);

/// <summary>
/// A song laid out for printing or for musicians: sections with each chord line kept above its
/// lyric line, optionally transposed. Built from the raw Quelea-format lyrics.
/// </summary>
public sealed partial class SongSheet
{
    private SongSheet(Song song, string key, IReadOnlyList<SheetSection> sections)
    {
        Song = song;
        Key = key;
        Sections = sections;
    }

    public Song Song { get; }

    /// <summary>The key after transposing, or empty when the song has no key.</summary>
    public string Key { get; }

    public IReadOnlyList<SheetSection> Sections { get; }

    public bool HasChords => Sections.Any(s => s.Lines.Any(l => l.Chords.Length > 0));

    [GeneratedRegex(@"\r\n|\r")]
    private static partial Regex LineEndings();

    [GeneratedRegex(@"\n[ \t]*\n(?:[ \t]*\n)*")]
    private static partial Regex SectionSeparator();

    /// <param name="semitones">Semitones to transpose by; 0 keeps the written key.</param>
    /// <param name="includeChords">False drops chord lines, for a lyrics-only sheet.</param>
    public static SongSheet Create(Song song, int semitones = 0, bool includeChords = true)
    {
        ArgumentNullException.ThrowIfNull(song);
        var key = ChordTransposer.TransposeKey(song.Key, semitones);
        bool? flats = string.IsNullOrWhiteSpace(key) ? null : ChordTransposer.PrefersFlats(key);
        var sections = new List<SheetSection>();
        var raw = LineEndings().Replace(LyricsComments.Remove(song.Lyrics), "\n").Trim('\n');
        foreach (var block in SectionSeparator().Split(raw))
        {
            var lines = block.Split('\n');
            if (lines.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            var title = string.Empty;
            var start = 0;
            if (LineTypeChecker.IsTitle(lines[0]))
            {
                title = LineTypeChecker.StripMarkers(lines[0].Trim());
                start = 1;
            }

            var result = new List<SheetLine>();
            string? pending = null;
            for (var i = start; i < lines.Length; i++)
            {
                var line = lines[i];
                switch (LineTypeChecker.GetLineType(line))
                {
                    case LineType.Chords:
                        if (pending is not null && includeChords)
                        {
                            result.Add(new SheetLine(pending, string.Empty));
                        }

                        pending = ChordTransposer.TransposeLine(LineTypeChecker.StripMarkers(line).TrimEnd(), semitones, flats);
                        break;
                    case LineType.NonBreak:
                        result.Add(new SheetLine(includeChords ? pending ?? string.Empty : string.Empty, string.Empty));
                        pending = null;
                        break;
                    default:
                        result.Add(new SheetLine(includeChords ? pending ?? string.Empty : string.Empty, InlineFormat.Strip(LineTypeChecker.StripMarkers(line)).TrimEnd()));
                        pending = null;
                        break;
                }
            }

            if (pending is not null && includeChords)
            {
                result.Add(new SheetLine(pending, string.Empty));
            }

            if (result.Count > 0 || title.Length > 0)
            {
                sections.Add(new SheetSection(title, result));
            }
        }

        return new SongSheet(song, key, sections);
    }

    /// <summary>Plain text with chords above lyrics, for copying or a text file.</summary>
    public string ToText()
    {
        var builder = new System.Text.StringBuilder();
        builder.AppendLine(Song.Title);
        if (!string.IsNullOrWhiteSpace(Song.Author))
        {
            builder.AppendLine(Song.Author);
        }

        if (Key.Length > 0)
        {
            builder.AppendLine("Key: " + Key);
        }

        foreach (var section in Sections)
        {
            builder.AppendLine();
            if (section.Title.Length > 0)
            {
                builder.AppendLine(section.Title);
            }

            foreach (var line in section.Lines)
            {
                if (line.Chords.Length > 0)
                {
                    builder.AppendLine(line.Chords);
                }

                if (line.Lyrics.Length > 0 || line.Chords.Length == 0)
                {
                    builder.AppendLine(line.Lyrics);
                }
            }
        }

        return builder.ToString();
    }
}
