using Cantibeam.Core.Lyrics;

namespace Cantibeam.Core.Songs;

/// <summary>A song in the library. Lyrics use Quelea's plain-text format.</summary>
public sealed class Song
{
    public long Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Lyrics { get; set; } = string.Empty;
    public string Ccli { get; set; } = string.Empty;
    public string Copyright { get; set; } = string.Empty;
    public string Year { get; set; } = string.Empty;
    public string Publisher { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Capo { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    /// <summary>The song book it comes from, such as "Opwekking", "Psalmen" or "Liedboek"; empty when none.</summary>
    public string SongBook { get; set; } = string.Empty;

    /// <summary>Its number in <see cref="SongBook"/>, such as "733" or "42a"; empty when none.</summary>
    public string SongNumber { get; set; } = string.Empty;

    /// <summary>Book and number as a church writes them: "Opwekking 733"; empty when the song has neither.</summary>
    public string Reference => FormatReference(SongBook, SongNumber);

    /// <summary>
    /// Links to listen to the song or practise it, one web address per line (see <see cref="SongLinks"/>); empty when none.
    /// </summary>
    public string Links { get; set; } = string.Empty;

    /// <summary>Section order such as "V1 C V2 C". Empty means lyric order.</summary>
    public string Sequence { get; set; } = string.Empty;

    /// <summary>Optional theme name; null uses the global default theme.</summary>
    public string? ThemeName { get; set; }

    /// <summary>Translated lyrics keyed by language name.</summary>
    public Dictionary<string, string> Translations { get; set; } = new(StringComparer.Ordinal);

    public DateTimeOffset Modified { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>
    /// The id the song has on every device and on the portal; <see cref="Guid.Empty"/> until the song is first saved.
    /// Never shown to the user.
    /// </summary>
    public Guid SyncId { get; set; }

    /// <summary>
    /// True when <paramref name="other"/> has the same words and details (everything that shows or is printed);
    /// ids, the theme and the modified time do not count.
    /// </summary>
    public bool HasSameContent(Song other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return Title == other.Title && Author == other.Author && Lyrics == other.Lyrics && Ccli == other.Ccli
               && Copyright == other.Copyright && Year == other.Year && Publisher == other.Publisher && Key == other.Key
               && SongBook == other.SongBook && SongNumber == other.SongNumber && Links == other.Links
               && Capo == other.Capo && Notes == other.Notes && Sequence == other.Sequence
               && Translations.Count == other.Translations.Count
               && Translations.All(t => other.Translations.TryGetValue(t.Key, out var text) && text == t.Value);
    }

    /// <summary>
    /// True when <paramref name="other"/> is a copy of the same library song, whatever its words are now. A schedule
    /// from another computer refers to another database, so the database id alone could name a different song: without
    /// equal sync ids the title must be the same too.
    /// </summary>
    public bool IsSameSong(Song other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return (SyncId != Guid.Empty && SyncId == other.SyncId)
               || (Id > 0 && Id == other.Id && string.Equals(Title.Trim(), other.Title.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>"Opwekking 733" from a book and a number, either of which may be empty.</summary>
    public static string FormatReference(string? book, string? number) =>
        string.Join(' ', new[] { book?.Trim(), number?.Trim() }.Where(p => !string.IsNullOrEmpty(p)));

    public IReadOnlyList<SongSection> GetSections() => LyricsParser.Parse(Lyrics);

    public IReadOnlyList<SongSection> GetSectionsInSequence() =>
        LyricsParser.ApplySequence(GetSections(), Sequence);

    public Song Clone()
    {
        var copy = (Song)MemberwiseClone();
        copy.Translations = new Dictionary<string, string>(Translations, StringComparer.Ordinal);
        return copy;
    }

    public override string ToString() => string.IsNullOrEmpty(Author) ? Title : $"{Title} ({Author})";
}
