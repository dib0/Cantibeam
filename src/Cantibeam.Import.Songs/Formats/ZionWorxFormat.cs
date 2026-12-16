using System.Globalization;
using System.Text;
using Cantibeam.Core;
using Cantibeam.Core.Songs;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// ZionWorx songs, from a CSV dump of its MainTable.dat database (made with a TurboDB data exchange tool, as for
/// OpenLP): no header row, comma-separated, quoted, with the columns SongNum, Title1, Title2, Lyrics, Writer,
/// Copyright, Keywords and DefaultStyle. Verses are separated by blank lines.
/// </summary>
public sealed class ZionWorxFormat : FileSongFormat
{
    public override string Key => "zionworx";

    public override string Name => "ZionWorx";

    public override string Hint => CoreText.T("Pick the CSV file made from ZionWorx's MainTable.dat with a TurboDB data exchange tool.");

    public override IReadOnlyList<string> Patterns { get; } = ["*.csv"];

    protected override async Task<IReadOnlyList<Song>> ReadFileAsync(string path, CancellationToken cancellationToken) =>
        Parse(await ImportText.ReadAsync(path, cancellationToken).ConfigureAwait(false));

    public static IReadOnlyList<Song> Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var songs = new List<Song>();
        foreach (var record in Records(text))
        {
            if (record.Count == 1 && record[0].Trim().Length == 0)
            {
                continue;
            }

            if (record.Count < 6)
            {
                throw new InvalidDataException(CoreText.T("This is not a ZionWorx CSV file: each line needs at least the song number, titles, lyrics, writer and copyright."));
            }

            var verses = new List<(string Title, IEnumerable<string> Lines)>();
            var lines = new List<string>();
            foreach (var line in record[3].ReplaceLineEndings("\n").Split('\n').Append(string.Empty))
            {
                if (line.Trim().Length > 0)
                {
                    lines.Add(line.TrimEnd());
                }
                else if (lines.Count > 0)
                {
                    verses.Add(("Verse " + (verses.Count + 1).ToString(CultureInfo.InvariantCulture), lines));
                    lines = [];
                }
            }

            var alternative = record[2].Trim();
            songs.Add(new Song
            {
                Title = record[1].Trim(),
                Author = record[4].Trim(),
                Copyright = record[5].Trim(),
                Notes = alternative.Length > 0 ? CoreText.F("Also known as: {0}", alternative) : string.Empty,
                Lyrics = ImportText.JoinSections(verses),
            });
        }

        return songs;
    }

    /// <summary>The records of CSV text: quoted fields may hold commas, line breaks and doubled quotes.</summary>
    internal static IEnumerable<List<string>> Records(string text)
    {
        var record = new List<string>();
        var field = new StringBuilder();
        var quoted = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (quoted)
            {
                if (c != '"')
                {
                    field.Append(c);
                }
                else if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i++;
                }
                else
                {
                    quoted = false;
                }
            }
            else if (c == '"')
            {
                quoted = true;
            }
            else if (c == ',')
            {
                record.Add(field.ToString());
                field.Clear();
            }
            else if (c is '\n' or '\r')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
                {
                    i++;
                }

                record.Add(field.ToString());
                field.Clear();
                yield return record;
                record = [];
            }
            else
            {
                field.Append(c);
            }
        }

        if (quoted)
        {
            throw new InvalidDataException(CoreText.T("This is not a ZionWorx CSV file: a quoted field is not closed."));
        }

        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            yield return record;
        }
    }
}
