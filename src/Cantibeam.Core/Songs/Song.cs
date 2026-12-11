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
