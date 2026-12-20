using System.Globalization;

namespace Cantibeam.Core.Songs;

/// <summary>A detail of a song that can be looked up.</summary>
public enum SongDetail
{
    Author,
    Ccli,
    Copyright,
    Year,
    Publisher,
}

/// <summary>A value found for a detail that a song lacks.</summary>
public sealed record FoundDetail(Song Song, SongDetail Detail, string Value);

/// <summary>Reads, checks and fills in the details of songs: author, CCLI number, copyright, year and publisher.</summary>
public static class SongDetails
{
    private const int MaxLength = 300;

    public static IReadOnlyList<SongDetail> All { get; } = Enum.GetValues<SongDetail>();

    public static string Get(Song song, SongDetail detail)
    {
        ArgumentNullException.ThrowIfNull(song);
        return detail switch
        {
            SongDetail.Author => song.Author,
            SongDetail.Ccli => song.Ccli,
            SongDetail.Copyright => song.Copyright,
            SongDetail.Year => song.Year,
            _ => song.Publisher,
        };
    }

    public static bool IsMissing(Song song, SongDetail detail) => string.IsNullOrWhiteSpace(Get(song, detail));

    /// <summary>Fills in a detail that is still missing; what a song has is never replaced. Returns whether it changed.</summary>
    public static bool Fill(Song song, SongDetail detail, string? value)
    {
        if (!IsMissing(song, detail) || Clean(detail, value) is not { } clean)
        {
            return false;
        }

        switch (detail)
        {
            case SongDetail.Author: song.Author = clean; break;
            case SongDetail.Ccli: song.Ccli = clean; break;
            case SongDetail.Copyright: song.Copyright = clean; break;
            case SongDetail.Year: song.Year = clean; break;
            default: song.Publisher = clean; break;
        }

        return true;
    }

    /// <summary>The value on one line when it can be right for the detail: a CCLI number has 3 to 8 digits, a year 4; otherwise null.</summary>
    public static string? Clean(SongDetail detail, string? value)
    {
        var text = string.Join(' ', (value ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length is 0 or > MaxLength)
        {
            return null;
        }

        return detail switch
        {
            SongDetail.Ccli => text.TrimStart('#') is { Length: >= 3 and <= 8 } number && number.All(char.IsAsciiDigit) ? number : null,
            SongDetail.Year => text.Length == 4 && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year >= 1000 && year <= DateTime.Today.Year ? text : null,
            _ => text,
        };
    }

    /// <summary>
    /// Details that songs lack and another copy of the same song in the library has. Copies that do not agree with each
    /// other say nothing, and neither does a version with other words, such as a translation with the same CCLI number.
    /// </summary>
    public static IReadOnlyList<FoundDetail> FromCopies(IReadOnlyList<Song> songs, CancellationToken cancellationToken = default)
    {
        var found = new List<FoundDetail>();
        foreach (var group in SongDuplicates.Find(songs, cancellationToken))
        {
            foreach (var song in group.Songs.Where(s => All.Any(d => IsMissing(s, d))))
            {
                var copies = group.Songs.Where(s => s != song && SongDuplicates.SameWords(s, song)).ToList();
                foreach (var detail in All.Where(d => IsMissing(song, d)))
                {
                    var values = copies.Select(s => Clean(detail, Get(s, detail))).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                    if (values is [var value])
                    {
                        found.Add(new FoundDetail(song, detail, value));
                    }
                }
            }
        }

        return found;
    }
}
