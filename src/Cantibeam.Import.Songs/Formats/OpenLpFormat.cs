using Cantibeam.Core;
using System.Text.RegularExpressions;
using System.Xml;
using Cantibeam.Core.Lyrics;
using Cantibeam.Core.Songs;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// OpenLP's song database (songs.sqlite in OpenLP's data folder), read directly and read-only.
/// Handles OpenLP 2 and 3: lyrics stored as a small XML document, inline [chords], formatting tags.
/// </summary>
public sealed partial class OpenLpFormat : ISongFormat
{
    /// <summary>What lists and screen readers show for this format.</summary>
    public override string ToString() => Name;

    public string Key => "openlp";

    public string Name => CoreText.T("OpenLP song database");

    public string Hint => CoreText.F("Pick songs.sqlite, in {0} on Windows or {1} on Linux.", @"%APPDATA%\openlp\data\songs", "~/.local/share/openlp/songs");

    public ImportSource Source => ImportSource.DatabaseFile;

    public IReadOnlyList<string> Patterns { get; } = ["*.sqlite"];

    // OpenLP formatting tags such as {r}, {/r}, {st}, {br} and optional-split markers.
    [GeneratedRegex(@"\{/?[a-zA-Z0-9_-]{1,12}\}")]
    private static partial Regex FormattingTag();

    [GeneratedRegex(@"^\s*\[-+(\}\{-+)?\]\s*$")]
    private static partial Regex SplitMarker();

    public Task<SongReadResult> ReadAsync(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var songs = new List<ImportedSong>();
            var warnings = new List<string>();
            foreach (var path in paths)
            {
                var builder = new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false };
                using var connection = new SqliteConnection(builder.ToString());
                try
                {
                    connection.Open();
                    ReadSongs(connection, path, songs, warnings, progress, cancellationToken);
                }
                catch (SqliteException ex)
                {
                    warnings.Add(CoreText.F("{0} is not an OpenLP song database: {1}", Path.GetFileName(path), ex.Message));
                }
            }

            return new SongReadResult(songs, warnings);
        }, cancellationToken);

    private static void ReadSongs(SqliteConnection connection, string path, List<ImportedSong> songs, List<string> warnings, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var authors = new Dictionary<long, List<string>>();
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT s.song_id, a.display_name FROM authors_songs s JOIN authors a ON a.id = s.author_id";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (!authors.TryGetValue(id, out var list))
                {
                    authors[id] = list = [];
                }

                if (!reader.IsDBNull(1) && !list.Contains(reader.GetString(1)))
                {
                    list.Add(reader.GetString(1));
                }
            }
        }

        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "PRAGMA table_info(songs)";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }
        }

        string Column(string name) => columns.Contains(name) ? name : "NULL";
        using var select = connection.CreateCommand();
        select.CommandText = $"""
            SELECT id, title, lyrics, {Column("verse_order")}, {Column("copyright")}, {Column("comments")}, {Column("ccli_number")}, {Column("alternate_title")}
            FROM songs {(columns.Contains("temporary") ? "WHERE temporary = 0 OR temporary IS NULL" : string.Empty)}
            ORDER BY id
            """;
        using var rows = select.ExecuteReader();
        var count = 0;
        while (rows.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = rows.GetInt64(0);
            string Text(int i) => rows.IsDBNull(i) ? string.Empty : rows.GetValue(i)?.ToString()?.Trim() ?? string.Empty;
            var song = new Song
            {
                Title = Text(1),
                Copyright = Text(4),
                Notes = Text(5),
                Ccli = Text(6),
                Author = authors.TryGetValue(id, out var names) ? string.Join(", ", names) : string.Empty,
            };

            try
            {
                var (lyrics, codeToTitle) = ConvertLyrics(Text(2));
                song.Lyrics = lyrics;
                song.Sequence = ImportText.Sequence(Text(3), codeToTitle);
            }
            catch (XmlException ex)
            {
                warnings.Add(CoreText.F("“{0}”: the lyrics could not be read ({1}).", song.Title, ex.Message));
                continue;
            }

            if (string.IsNullOrWhiteSpace(song.Lyrics))
            {
                continue;
            }

            songs.Add(new ImportedSong(song, $"{Path.GetFullPath(path)}#{id}"));
            progress?.Report(++count);
        }
    }

    /// <summary>OpenLP lyrics: &lt;song&gt;&lt;lyrics&gt;&lt;verse type="v" label="1"&gt;text&lt;/verse&gt;...; very old songs hold plain text.</summary>
    internal static (string Lyrics, Dictionary<string, string> CodeToTitle) ConvertLyrics(string stored)
    {
        var codeToTitle = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!stored.TrimStart().StartsWith('<'))
        {
            return (Clean(stored), codeToTitle);
        }

        using var stream = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(stored));
        var document = ImportText.LoadXml(stream);
        var sections = new List<(string, IEnumerable<string>)>();
        foreach (var verse in document.Descendants("verse"))
        {
            var code = ((string?)verse.Attribute("type") ?? "v") + ((string?)verse.Attribute("label") ?? string.Empty);
            var title = ImportText.SectionName(code);
            codeToTitle.TryAdd(code, title);
            var lines = Clean(verse.Value).Split('\n');
            sections.Add((title, InlineChords.ToChordLines(lines).ToList()));
        }

        return (ImportText.JoinSections(sections), codeToTitle);
    }

    private static string Clean(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n')
            .Where(l => !SplitMarker().IsMatch(l))
            .Select(l => FormattingTag().Replace(l, string.Empty).TrimEnd());
        return string.Join('\n', lines).Trim('\n');
    }
}
