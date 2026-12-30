using System.Text;
using System.Text.RegularExpressions;

namespace Cantibeam.Core.Lyrics;

/// <summary>
/// Transposes chord lines (Quelea's chords-above-lyrics format) while keeping every chord above
/// the syllable it belonged to. Accepts sharps and flats in ASCII (#, b) and Unicode (♯, ♭), and
/// German H for B.
/// </summary>
public static partial class ChordTransposer
{
    private static readonly string[] Sharps = ["C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B"];
    private static readonly string[] Flats = ["C", "Db", "D", "Eb", "E", "F", "Gb", "G", "Ab", "A", "Bb", "B"];

    // The steps of a major scale and the notes between them, as the Nashville number system writes them.
    private static readonly string[] Degrees = ["1", "b2", "2", "b3", "3", "4", "#4", "5", "b6", "6", "b7", "7"];

    // Keys that are written with flats; any other key uses sharps.
    private static readonly HashSet<string> FlatKeys = new(StringComparer.Ordinal) { "F", "Bb", "Eb", "Ab", "Db", "Gb", "Dm", "Gm", "Cm", "Fm", "Bbm", "Ebm" };

    // A root note at the start of a chord or after a slash (bass note) or an opening bracket.
    [GeneratedRegex(@"(?<=^|[/(\[])([A-H])([#b♯♭]?)")]
    private static partial Regex RootNote();

    [GeneratedRegex(@"\S+")]
    private static partial Regex Token();

    /// <summary>Semitone index 0-11 of a note name, or -1 when it is not a note.</summary>
    public static int NoteIndex(string note)
    {
        if (string.IsNullOrEmpty(note))
        {
            return -1;
        }

        var index = char.ToUpperInvariant(note[0]) switch
        {
            'C' => 0, 'D' => 2, 'E' => 4, 'F' => 5, 'G' => 7, 'A' => 9, 'B' or 'H' => 11,
            _ => -1,
        };
        if (index < 0)
        {
            return -1;
        }

        if (note.Length > 1)
        {
            index += note[1] switch { '#' or '♯' => 1, 'b' or '♭' => -1, _ => 0 };
        }

        return (index + 12) % 12;
    }

    /// <summary>Transposes a key such as "G", "F#m" or "Bb". Unrecognised text is returned unchanged.</summary>
    public static string TransposeKey(string key, int semitones)
    {
        if (string.IsNullOrWhiteSpace(key) || semitones % 12 == 0)
        {
            return key ?? string.Empty;
        }

        var trimmed = key.Trim();
        var match = RootNote().Match(trimmed);
        if (!match.Success || match.Index != 0)
        {
            return key;
        }

        var rest = trimmed[match.Length..];
        var minor = rest.StartsWith('m') && !rest.StartsWith("maj", StringComparison.Ordinal);
        var index = Shift(NoteIndex(match.Value), semitones);
        var flat = Flats[index] + (minor ? "m" : string.Empty);
        return (FlatKeys.Contains(flat) ? Flats[index] : Sharps[index]) + rest;
    }

    /// <summary>Whether a key is conventionally written with flats.</summary>
    public static bool PrefersFlats(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return false;
        }

        var trimmed = key.Trim();
        var match = RootNote().Match(trimmed);
        if (!match.Success || match.Index != 0)
        {
            return false;
        }

        // A written sharp (F#, C#m) is a sharp key even where the enharmonic flat name is a flat key.
        if (match.Groups[2].Value is "#" or "♯")
        {
            return false;
        }

        var rest = trimmed[match.Length..];
        var minor = rest.StartsWith('m') && !rest.StartsWith("maj", StringComparison.Ordinal);
        return FlatKeys.Contains(Flats[NoteIndex(match.Value)] + (minor ? "m" : string.Empty));
    }

    /// <summary>Transposes one chord, such as "Am7", "D/F#" or "(Bb)".</summary>
    public static string TransposeChord(string chord, int semitones, bool? preferFlats = null)
    {
        ArgumentNullException.ThrowIfNull(chord);
        if (semitones % 12 == 0)
        {
            return chord;
        }

        return RootNote().Replace(chord, m =>
        {
            var index = Shift(NoteIndex(m.Value), semitones);
            var flats = preferFlats ?? m.Groups[2].Value is "b" or "♭";
            return (flats ? Flats : Sharps)[index];
        });
    }

    /// <summary>
    /// Transposes every chord in a chord line. Each chord stays at its column; when a chord grows
    /// longer, the chords after it move right just enough to keep one space between them.
    /// </summary>
    public static string TransposeLine(string line, int semitones, bool? preferFlats = null)
    {
        ArgumentNullException.ThrowIfNull(line);
        return semitones % 12 == 0 ? line : MapLine(line, chord => TransposeChord(chord, semitones, preferFlats));
    }

    /// <summary>
    /// The semitone index of the note that is "1" in <paramref name="key"/>: its root, or for a minor key the root of
    /// the major key with the same notes (Am counts from C, so Am is "6m"). -1 when the key is not recognised.
    /// </summary>
    public static int NumberRoot(string? key)
    {
        var trimmed = key?.Trim() ?? string.Empty;
        var match = RootNote().Match(trimmed);
        if (!match.Success || match.Index != 0)
        {
            return -1;
        }

        var rest = trimmed[match.Length..];
        var minor = rest.StartsWith('m') && !rest.StartsWith("maj", StringComparison.Ordinal);
        return Shift(NoteIndex(match.Value), minor ? 3 : 0);
    }

    /// <summary>
    /// One chord in the Nashville number system: "D/F#" in the key of D is "1/3", "Bm7" is "6m7". Returned
    /// unchanged when the key is not recognised.
    /// </summary>
    public static string ToNumber(string chord, string? key)
    {
        ArgumentNullException.ThrowIfNull(chord);
        var root = NumberRoot(key);
        return root < 0 ? chord : RootNote().Replace(chord, m => Degrees[Shift(NoteIndex(m.Value), -root)]);
    }

    /// <summary>Every chord of a chord line as a number, each at its column as in <see cref="TransposeLine"/>.</summary>
    public static string ToNumberLine(string line, string? key)
    {
        ArgumentNullException.ThrowIfNull(line);
        return NumberRoot(key) < 0 ? line : MapLine(line, chord => ToNumber(chord, key));
    }

    private static string MapLine(string line, Func<string, string> change)
    {
        var builder = new StringBuilder(line.Length + 8);
        foreach (Match token in Token().Matches(line))
        {
            var column = token.Index;
            if (builder.Length > 0 && builder.Length >= column)
            {
                column = builder.Length + 1;
            }

            builder.Append(' ', column - builder.Length);
            builder.Append(LineTypeChecker.IsChords(token.Value) ? change(token.Value) : token.Value);
        }

        return builder.ToString();
    }

    private static int Shift(int index, int semitones) => (((index + semitones) % 12) + 12) % 12;
}
