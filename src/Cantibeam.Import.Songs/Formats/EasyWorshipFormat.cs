using Cantibeam.Core;
using System.Text.RegularExpressions;
using Cantibeam.Core.Songs;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Import.Songs.Formats;

/// <summary>
/// EasyWorship 6 and 7: the Songs.db and SongWords.db SQLite databases in the profile's
/// Databases\Data folder, read-only. EasyWorship 2007 and 2009 keep songs in a Paradox table (Songs.DB with
/// Songs.MB) instead, see <see cref="EasyWorshipParadox"/>. Lyrics are RTF; slides are separated by empty
/// paragraphs and usually start with their name ("Verse 1"), which is the layout Cantibeam reads natively.
/// </summary>
public sealed partial class EasyWorshipFormat : ISongFormat
{
    /// <summary>What lists and screen readers show for this format.</summary>
    public override string ToString() => Name;

    public string Key => "easyworship";

    public string Name => "EasyWorship 2007 to 7";

    public string Hint => CoreText.F("Pick the EasyWorship profile folder, for example {0}, or for EasyWorship 2007 or 2009 the folder with Songs.DB and Songs.MB.", @"C:\Users\Public\Documents\Softouch\EasyWorship\Default");

    public ImportSource Source => ImportSource.Folder;

    public IReadOnlyList<string> Patterns { get; } = [];

    [GeneratedRegex(@"\n[ \t\u00A0]*\n(\s*\n)+")]
    private static partial Regex ExtraBlankLines();

    public Task<SongReadResult> ReadAsync(IReadOnlyList<string> paths, IProgress<int>? progress = null, CancellationToken cancellationToken = default) =>
        Task.Run(() =>
        {
            var songs = new List<ImportedSong>();
            var warnings = new List<string>();
            foreach (var folder in paths)
            {
                if (FindParadox(folder) is { } paradox)
                {
                    try
                    {
                        var index = 0;
                        foreach (var song in EasyWorshipParadox.Read(paradox.Db, paradox.Memo, cancellationToken))
                        {
                            if (song.Lyrics.Length > 0)
                            {
                                songs.Add(new ImportedSong(song, $"{Path.GetFullPath(paradox.Db)}#{index}"));
                                progress?.Report(songs.Count);
                            }
                            else
                            {
                                warnings.Add(CoreText.F("{0}: “{1}” has no lyrics and was skipped.", Path.GetFileName(paradox.Db), song.Title));
                            }

                            index++;
                        }
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        warnings.Add(CoreText.F("The EasyWorship database could not be read: {0}", ex.Message));
                    }

                    continue;
                }

                var (songsDb, wordsDb) = FindDatabases(folder);
                if (songsDb is null || wordsDb is null)
                {
                    warnings.Add(CoreText.F("No EasyWorship song database (Songs.db and SongWords.db, or Songs.DB and Songs.MB) was found in {0}.", folder));
                    continue;
                }

                try
                {
                    Read(songsDb, wordsDb, songs, progress, cancellationToken);
                }
                catch (SqliteException ex)
                {
                    warnings.Add(CoreText.F("The EasyWorship database could not be read: {0}", ex.Message));
                }
            }

            return new SongReadResult(songs, warnings);
        }, cancellationToken);

    /// <summary>Looks for the Paradox song table of EasyWorship 2007 or 2009, with its memo file, in the folder or below it.</summary>
    internal static (string Db, string Memo)? FindParadox(string folder)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true };
        foreach (var db in Directory.EnumerateFiles(folder, "Songs.db", options).OrderBy(p => p.Length))
        {
            var memo = Directory.EnumerateFiles(Path.GetDirectoryName(db)!, "Songs.mb", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault();
            if (memo is not null && EasyWorshipParadox.IsParadox(db))
            {
                return (db, memo);
            }
        }

        return null;
    }

    /// <summary>Looks for Songs.db and SongWords.db in the folder or below it (Databases\Data).</summary>
    internal static (string? Songs, string? Words) FindDatabases(string folder)
    {
        var options = new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true, MaxRecursionDepth = 6, IgnoreInaccessible = true };
        var songs = Directory.EnumerateFiles(folder, "Songs.db", options).OrderBy(p => p.Length).FirstOrDefault();
        if (songs is null)
        {
            return (null, null);
        }

        var words = Directory.EnumerateFiles(Path.GetDirectoryName(songs)!, "SongWords.db", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).FirstOrDefault();
        return (songs, words);
    }

    private static void Read(string songsDb, string wordsDb, List<ImportedSong> result, IProgress<int>? progress, CancellationToken cancellationToken)
    {
        var words = new Dictionary<long, string>();
        using (var connection = Open(wordsDb))
        using (var command = connection.CreateCommand())
        {
            command.CommandText = "SELECT song_id, words FROM word";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(0) && !reader.IsDBNull(1))
                {
                    words.TryAdd(reader.GetInt64(0), reader.GetString(1));
                }
            }
        }

        using var songs = Open(songsDb);
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = songs.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(song)";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }
        }

        string Column(string name) => columns.Contains(name) ? name : "NULL";
        using var select = songs.CreateCommand();
        select.CommandText = $"SELECT rowid, title, {Column("author")}, {Column("copyright")}, {Column("reference_number")}, {Column("administrator")}, {Column("description")} FROM song ORDER BY rowid";
        using var rows = select.ExecuteReader();
        var count = 0;
        while (rows.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var id = rows.GetInt64(0);
            if (!words.TryGetValue(id, out var rtf))
            {
                continue;
            }

            string Text(int i) => rows.IsDBNull(i) ? string.Empty : rows.GetValue(i)?.ToString()?.Trim() ?? string.Empty;
            var song = new Song
            {
                Title = Text(1),
                Author = Text(2),
                Copyright = Text(3),
                Ccli = Text(4),
                Publisher = Text(5),
                Notes = Text(6),
                Lyrics = ConvertLyrics(rtf),
            };

            if (song.Lyrics.Length > 0)
            {
                result.Add(new ImportedSong(song, $"{Path.GetFullPath(songsDb)}#{id}"));
                progress?.Report(++count);
            }
        }
    }

    internal static string ConvertLyrics(string rtf)
    {
        var text = RtfText.ToPlainText(rtf).Replace('\u00A0', ' ').Replace("\t", " ", StringComparison.Ordinal);
        var lines = text.Split('\n').Select(l => l.TrimEnd());
        return ExtraBlankLines().Replace(string.Join('\n', lines), "\n\n").Trim('\n', ' ');
    }

    private static SqliteConnection Open(string path)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        connection.Open();
        return connection;
    }
}
