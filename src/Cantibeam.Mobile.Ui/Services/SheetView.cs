using System.Globalization;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>
/// How a musician reads the chords of a song on this phone: in their own key, with their capo, as chord names or
/// as numbers, in one column or two.
/// </summary>
/// <param name="Transpose">Semitones above (or below) the key the song is written in, from -11 to 11.</param>
/// <param name="Capo">The fret the capo is on, from 0 (none) to <see cref="MaxCapo"/>: the chords shown are that much lower.</param>
/// <param name="Numbers">Numbers of the Nashville number system instead of chord names.</param>
/// <param name="Columns">Two columns instead of one.</param>
public sealed record SheetView(int Transpose = 0, int Capo = 0, bool Numbers = false, bool Columns = false)
{
    /// <summary>The highest fret offered for a capo.</summary>
    public const int MaxCapo = 9;

    /// <summary>How far the chords as written are moved to get the ones shown.</summary>
    public int Shift => Transpose - Capo;
}

/// <summary>
/// The sheet views kept on the phone. Key and capo are kept for each song, since they differ from song to song;
/// numbers and columns are how this musician reads every song.
/// </summary>
public sealed class SheetViews
{
    /// <summary>The most songs remembered; the ones opened longest ago go first.</summary>
    public const int MaxSongs = 300;

    // Oldest first, so the song last changed is at the end.
    private readonly List<(Guid Song, int Transpose, int Capo)> _songs = [];
    private bool _numbers;
    private bool _columns;

    /// <summary>The view of a song; a song that was not changed here gets the written key and no capo.</summary>
    public SheetView Of(Guid? song)
    {
        var kept = _songs.FirstOrDefault(s => s.Song == song);
        return new SheetView(kept.Transpose, kept.Capo, _numbers, _columns);
    }

    /// <summary>Keeps <paramref name="view"/> for a song (key and capo) and for every song (numbers and columns).</summary>
    public void Keep(Guid? song, SheetView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        (_numbers, _columns) = (view.Numbers, view.Columns);
        if (song is not { } id)
        {
            return;
        }

        _songs.RemoveAll(s => s.Song == id);
        var transpose = ((view.Transpose % 12) + 12) % 12 is var up && up > 6 ? up - 12 : up;
        var capo = Math.Clamp(view.Capo, 0, SheetView.MaxCapo);
        if (transpose != 0 || capo != 0)
        {
            _songs.Add((id, transpose, capo));
            _songs.RemoveRange(0, Math.Max(0, _songs.Count - MaxSongs));
        }
    }

    /// <summary>The views as one line of text, to keep on the phone.</summary>
    public string Write() => string.Join('|',
        [(_numbers ? "n" : string.Empty) + (_columns ? "c" : string.Empty),
            .. _songs.Select(s => string.Create(CultureInfo.InvariantCulture, $"{s.Song:N}:{s.Transpose}:{s.Capo}"))]);

    /// <summary>The views from <see cref="Write"/>; text that is not understood is left out.</summary>
    public static SheetViews Read(string? text)
    {
        var views = new SheetViews();
        var parts = (text ?? string.Empty).Split('|');
        (views._numbers, views._columns) = (parts[0].Contains('n', StringComparison.Ordinal), parts[0].Contains('c', StringComparison.Ordinal));
        foreach (var part in parts.Skip(1).TakeLast(MaxSongs))
        {
            var fields = part.Split(':');
            if (fields.Length == 3 && Guid.TryParseExact(fields[0], "N", out var song)
                && int.TryParse(fields[1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var transpose) && transpose is > -12 and < 12
                && int.TryParse(fields[2], NumberStyles.None, CultureInfo.InvariantCulture, out var capo) && capo <= SheetView.MaxCapo
                && views._songs.All(s => s.Song != song))
            {
                views._songs.Add((song, transpose, capo));
            }
        }

        return views;
    }
}
