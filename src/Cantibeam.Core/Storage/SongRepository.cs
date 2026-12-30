using System.Globalization;
using System.Text;
using System.Text.Json;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Core.Storage;

/// <summary>
/// Song and theme storage on SQLite, with an FTS5 index over title, author and lyrics.
/// All SQL is parameterised. Microsoft.Data.Sqlite performs I/O synchronously, so work is
/// moved off the calling thread to keep the UI responsive.
/// </summary>
public sealed partial class SongRepository : IDisposable
{
    private const int SchemaVersion = 6;
    private readonly string _connectionString;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public SongRepository(string databaseFile)
    {
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databaseFile,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = true,
            ForeignKeys = true,
        }.ToString();
    }

    /// <summary>Raised after any change to the song table.</summary>
    public event EventHandler? SongsChanged;

    public Task InitialiseAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var tx = connection.BeginTransaction();
        var version = Convert.ToInt32(Scalar(connection, "PRAGMA user_version;"), CultureInfo.InvariantCulture);
        if (version < 1)
        {
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS songs (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    title TEXT NOT NULL,
                    author TEXT NOT NULL DEFAULT '',
                    lyrics TEXT NOT NULL DEFAULT '',
                    ccli TEXT NOT NULL DEFAULT '',
                    copyright TEXT NOT NULL DEFAULT '',
                    year TEXT NOT NULL DEFAULT '',
                    publisher TEXT NOT NULL DEFAULT '',
                    song_key TEXT NOT NULL DEFAULT '',
                    capo TEXT NOT NULL DEFAULT '',
                    notes TEXT NOT NULL DEFAULT '',
                    sequence TEXT NOT NULL DEFAULT '',
                    theme_name TEXT NULL,
                    translations TEXT NOT NULL DEFAULT '{}',
                    modified TEXT NOT NULL,
                    source TEXT NULL,
                    source_id TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_songs_title ON songs(title COLLATE NOCASE);
                CREATE UNIQUE INDEX IF NOT EXISTS ix_songs_source ON songs(source, source_id) WHERE source IS NOT NULL;
                CREATE VIRTUAL TABLE IF NOT EXISTS songs_fts USING fts5(
                    title, author, lyrics, content='songs', content_rowid='id',
                    tokenize='unicode61 remove_diacritics 2', prefix='2 3');
                CREATE TRIGGER IF NOT EXISTS songs_ai AFTER INSERT ON songs BEGIN
                    INSERT INTO songs_fts(rowid, title, author, lyrics) VALUES (new.id, new.title, new.author, new.lyrics);
                END;
                CREATE TRIGGER IF NOT EXISTS songs_ad AFTER DELETE ON songs BEGIN
                    INSERT INTO songs_fts(songs_fts, rowid, title, author, lyrics) VALUES ('delete', old.id, old.title, old.author, old.lyrics);
                END;
                CREATE TRIGGER IF NOT EXISTS songs_au AFTER UPDATE ON songs BEGIN
                    INSERT INTO songs_fts(songs_fts, rowid, title, author, lyrics) VALUES ('delete', old.id, old.title, old.author, old.lyrics);
                    INSERT INTO songs_fts(rowid, title, author, lyrics) VALUES (new.id, new.title, new.author, new.lyrics);
                END;
                CREATE TABLE IF NOT EXISTS themes (
                    name TEXT PRIMARY KEY COLLATE NOCASE,
                    data TEXT NOT NULL
                );
                """);
        }

        if (version < 2)
        {
            // Version 2: the song usage log, for CCLI reporting. No foreign key: the log keeps deleted songs.
            Execute(connection, """
                CREATE TABLE IF NOT EXISTS song_usage (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    song_id INTEGER NULL,
                    title TEXT NOT NULL,
                    author TEXT NOT NULL DEFAULT '',
                    ccli TEXT NOT NULL DEFAULT '',
                    copyright TEXT NOT NULL DEFAULT '',
                    used_at TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS ix_song_usage_used_at ON song_usage(used_at);
                """);
        }

        if (version < 3)
        {
            // Version 3: portal sync. Every song and every use gets a stable id shared with the portal, a flag for
            // changes not yet sent, and deleted songs leave a tombstone so the deletion reaches the portal too.
            // Columns are added only when missing, so a database whose version number was lowered still opens.
            AddColumnIfMissing(connection, "songs", "sync_id", "TEXT NULL");
            AddColumnIfMissing(connection, "songs", "sync_pending", "INTEGER NOT NULL DEFAULT 1");
            AddColumnIfMissing(connection, "song_usage", "sync_id", "TEXT NULL");
            AddColumnIfMissing(connection, "song_usage", "sync_pending", "INTEGER NOT NULL DEFAULT 1");
            Execute(connection, """
                UPDATE songs SET sync_id = lower(hex(randomblob(16))) WHERE sync_id IS NULL;
                CREATE UNIQUE INDEX IF NOT EXISTS ix_songs_sync_id ON songs(sync_id);
                CREATE TABLE IF NOT EXISTS song_tombstones (
                    sync_id TEXT PRIMARY KEY,
                    deleted_at TEXT NOT NULL
                );
                UPDATE song_usage SET sync_id = lower(hex(randomblob(16))) WHERE sync_id IS NULL;
                CREATE UNIQUE INDEX IF NOT EXISTS ix_song_usage_sync_id ON song_usage(sync_id);
                """);
        }

        if (version < 4)
        {
            // Version 4: the song book and number ("Opwekking 733"), searched as "opw 733".
            AddColumnIfMissing(connection, "songs", "song_book", "TEXT NOT NULL DEFAULT ''");
            AddColumnIfMissing(connection, "songs", "song_number", "TEXT NOT NULL DEFAULT ''");
            Execute(connection, "CREATE INDEX IF NOT EXISTS ix_songs_number ON songs(song_number COLLATE NOCASE) WHERE song_number <> '';");
        }

        if (version < 5)
        {
            // Version 5: the file with the sheet music, in the sheet music folder. Kept on this computer only.
            AddColumnIfMissing(connection, "songs", "sheet_music", "TEXT NOT NULL DEFAULT ''");
        }

        if (version < 6)
        {
            // Version 6: links to listen to a song or practise it, one web address per line.
            AddColumnIfMissing(connection, "songs", "links", "TEXT NOT NULL DEFAULT ''");
        }

        Execute(connection, $"PRAGMA user_version = {SchemaVersion};");
        tx.Commit();
    }, cancellationToken);

    /// <summary>The name of the file with a song's sheet music; null when it has none or is not in the library.</summary>
    public Task<string?> SheetMusicAsync(Guid syncId, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT sheet_music FROM songs WHERE sync_id = $syncId AND sheet_music <> '';";
        cmd.Parameters.AddWithValue("$syncId", syncId.ToString("N"));
        return cmd.ExecuteScalar() as string;
    }, cancellationToken);

    /// <summary>Remembers a song's sheet music; false when the song is not in the library. No change to send to the portal.</summary>
    public Task<bool> SetSheetMusicAsync(Guid syncId, string file, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "UPDATE songs SET sheet_music = $file WHERE sync_id = $syncId;";
        cmd.Parameters.AddWithValue("$file", file);
        cmd.Parameters.AddWithValue("$syncId", syncId.ToString("N"));
        return cmd.ExecuteNonQuery() > 0;
    }, cancellationToken);

    /// <summary>The song books the library uses, most used first.</summary>
    public Task<IReadOnlyList<string>> SongBooksAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<string>>(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT song_book FROM songs WHERE song_book <> '' GROUP BY song_book COLLATE NOCASE ORDER BY COUNT(*) DESC, song_book COLLATE NOCASE LIMIT 50;";
        var books = new List<string>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            books.Add(reader.GetString(0));
        }

        return books;
    }, cancellationToken);

    public Task<IReadOnlyList<SongSummary>> GetAllSummariesAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<SongSummary>>(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT id, title, author, song_book, song_number FROM songs ORDER BY title COLLATE NOCASE, author COLLATE NOCASE;";
        return ReadSummaries(cmd, cancellationToken);
    }, cancellationToken);

    /// <summary>
    /// Full-text search. Every word must match the start of a word in title, author or lyrics;
    /// title matches rank first. User input never reaches FTS syntax unescaped.
    /// </summary>
    public Task<IReadOnlyList<SongSummary>> SearchAsync(string query, int limit = 500, CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<SongSummary>>(() =>
    {
        // Chinese, Japanese and Korean are written without spaces, so the word index sees a whole line as
        // one word and part of a title is never found (Quelea #323). Search those by substring instead.
        if (!string.IsNullOrEmpty(query) && Schedules.BiblePassageItem.DisplayLength(query) != query.Length)
        {
            return SubstringSearch(query, limit, cancellationToken);
        }

        using var connection = Open();

        // "opw 733", "Ps. 42" or "868": songs by book and number come first.
        var byNumber = NumberSearch(connection, query, cancellationToken);
        var match = BuildMatchExpression(query);
        if (match is null)
        {
            return byNumber;
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT s.id, s.title, s.author, s.song_book, s.song_number
            FROM songs_fts f JOIN songs s ON s.id = f.rowid
            WHERE songs_fts MATCH $match
            ORDER BY bm25(songs_fts, 10.0, 3.0, 1.0), s.title COLLATE NOCASE
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$match", match);
        cmd.Parameters.AddWithValue("$limit", limit);
        var found = ReadSummaries(cmd, cancellationToken);
        return byNumber.Count == 0 ? found : [.. byNumber.Concat(found.Where(f => byNumber.All(n => n.Id != f.Id))).Take(limit)];
    }, cancellationToken);

    /// <summary>Every song with all its details, by title.</summary>
    public Task<IReadOnlyList<Song>> GetAllAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<Song>>(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM songs ORDER BY title COLLATE NOCASE, author COLLATE NOCASE, id;";
        using var reader = cmd.ExecuteReader();
        var songs = new List<Song>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            songs.Add(ReadSong(reader));
        }

        return songs;
    }, cancellationToken);

    public Task<Song?> GetAsync(long id, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM songs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadSong(reader) : null;
    }, cancellationToken);

    /// <summary>The library song with this sync id, the same on every device; null when there is none.</summary>
    public Task<Song?> GetBySyncIdAsync(Guid syncId, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT * FROM songs WHERE sync_id = $id;";
        cmd.Parameters.AddWithValue("$id", syncId.ToString("N"));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadSong(reader) : null;
    }, cancellationToken);

    /// <summary>
    /// The library song with this CCLI number, or else with exactly this title (case ignored); null when there is none.
    /// </summary>
    public Task<Song?> FindAsync(string? ccli, string? title, CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        foreach (var (sql, value) in new[] { ("SELECT * FROM songs WHERE trim(ccli) = $v AND $v <> '' ORDER BY id LIMIT 1;", ccli), ("SELECT * FROM songs WHERE title = $v COLLATE NOCASE ORDER BY id LIMIT 1;", title) })
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            using var cmd = connection.CreateCommand();
            cmd.CommandText = sql;
            cmd.Parameters.AddWithValue("$v", value.Trim());
            using var reader = cmd.ExecuteReader();
            if (reader.Read())
            {
                return ReadSong(reader);
            }
        }

        return (Song?)null;
    }, cancellationToken);

    public Task<int> CountAsync(CancellationToken cancellationToken = default) => Task.Run(() =>
    {
        using var connection = Open();
        return Convert.ToInt32(Scalar(connection, "SELECT COUNT(*) FROM songs;"), CultureInfo.InvariantCulture);
    }, cancellationToken);

    /// <summary>Inserts the song when Id is 0, otherwise updates it. Returns the id.</summary>
    public async Task<long> SaveAsync(Song song, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var id = await Task.Run(() =>
            {
                using var connection = Open();
                return Upsert(connection, null, song, null, null);
            }, cancellationToken).ConfigureAwait(false);
            song.Id = id;
        }
        finally
        {
            _writeGate.Release();
        }

        SongsChanged?.Invoke(this, EventArgs.Empty);
        return song.Id;
    }

    /// <summary>
    /// Changes songs of the library and deletes others, all or nothing. <paramref name="changes"/> gets each song to
    /// change as it is now and returns whether to save it. Returns false, with nothing changed, when one of the songs
    /// that must be <paramref name="kept"/> is not there any more.
    /// </summary>
    public async Task<bool> UpdateAsync(IReadOnlyDictionary<long, Func<Song, bool>> changes, IReadOnlyCollection<long> deleted, IReadOnlyCollection<long>? kept = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        ArgumentNullException.ThrowIfNull(deleted);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var done = await Task.Run(() =>
            {
                using var connection = Open();
                using var tx = connection.BeginTransaction();
                if (kept?.Any(id => Read(connection, tx, id) is null) == true)
                {
                    return false;
                }

                foreach (var (id, change) in changes)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (Read(connection, tx, id) is { } song && change(song))
                    {
                        Upsert(connection, tx, song, null, null);
                    }
                }

                foreach (var id in deleted)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Delete(connection, tx, id);
                }

                tx.Commit();
                return true;
            }, cancellationToken).ConfigureAwait(false);
            if (!done)
            {
                return false;
            }
        }
        finally
        {
            _writeGate.Release();
        }

        SongsChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private static Song? Read(SqliteConnection connection, SqliteTransaction tx, long id)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT * FROM songs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? ReadSong(reader) : null;
    }

    /// <summary>
    /// Imports many songs in one transaction. Songs with a (source, sourceId) already present
    /// are updated in place, so re-running an import does not create duplicates.
    /// </summary>
    public async Task<int> ImportAsync(IEnumerable<(Song Song, string Source, string SourceId)> songs, IProgress<int>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(songs);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        int count;
        try
        {
            count = await Task.Run(() =>
            {
                using var connection = Open();
                using var tx = connection.BeginTransaction();
                var n = 0;
                foreach (var (song, source, sourceId) in songs)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    song.Id = FindBySource(connection, tx, source, sourceId) ?? 0;
                    song.Id = Upsert(connection, tx, song, source, sourceId);
                    if (++n % 50 == 0)
                    {
                        progress?.Report(n);
                    }
                }

                tx.Commit();
                progress?.Report(n);
                return n;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }

        SongsChanged?.Invoke(this, EventArgs.Empty);
        return count;
    }

    public async Task DeleteAsync(long id, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var connection = Open();
                using var tx = connection.BeginTransaction();
                Delete(connection, tx, id);
                tx.Commit();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }

        SongsChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void Delete(SqliteConnection connection, SqliteTransaction tx, long id)
    {
        using (var tomb = connection.CreateCommand())
        {
            // The tombstone tells the portal, on the next sync, that the song is gone.
            tomb.Transaction = tx;
            tomb.CommandText = """
                INSERT OR REPLACE INTO song_tombstones(sync_id, deleted_at)
                SELECT sync_id, $at FROM songs WHERE id = $id AND sync_id IS NOT NULL;
                """;
            tomb.Parameters.AddWithValue("$id", id);
            tomb.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            tomb.ExecuteNonQuery();
        }

        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "DELETE FROM songs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        cmd.ExecuteNonQuery();
    }

    // ---- Song usage log ----

    // Sortable as text: always UTC, always the same length.
    private static string UsageTime(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// Notes that <paramref name="song"/> was put on the screen at <paramref name="at"/>. Returns false, and notes
    /// nothing, when the same song was already noted within <see cref="SongUsageReport.SameService"/> before.
    /// </summary>
    public async Task<bool> RecordUseAsync(Song song, DateTimeOffset at, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var connection = Open();
                using var seen = connection.CreateCommand();
                seen.CommandText = """
                    SELECT 1 FROM song_usage
                    WHERE (($id > 0 AND song_id = $id) OR title = $title COLLATE NOCASE) AND used_at > $since AND used_at <= $at
                    LIMIT 1;
                    """;
                seen.Parameters.AddWithValue("$id", song.Id);
                seen.Parameters.AddWithValue("$title", song.Title);
                seen.Parameters.AddWithValue("$since", UsageTime(at - SongUsageReport.SameService));
                seen.Parameters.AddWithValue("$at", UsageTime(at));
                if (seen.ExecuteScalar() is not null)
                {
                    return false;
                }

                using var cmd = connection.CreateCommand();
                cmd.CommandText = "INSERT INTO song_usage (song_id, title, author, ccli, copyright, used_at, sync_id) VALUES ($id, $title, $author, $ccli, $copyright, $at, $syncId);";
                cmd.Parameters.AddWithValue("$syncId", Guid.NewGuid().ToString("N"));
                cmd.Parameters.AddWithValue("$id", song.Id > 0 ? song.Id : DBNull.Value);
                cmd.Parameters.AddWithValue("$title", song.Title);
                cmd.Parameters.AddWithValue("$author", song.Author);
                cmd.Parameters.AddWithValue("$ccli", song.Ccli);
                cmd.Parameters.AddWithValue("$copyright", song.Copyright);
                cmd.Parameters.AddWithValue("$at", UsageTime(at));
                cmd.ExecuteNonQuery();
                return true;
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>The songs used from <paramref name="from"/> up to (not including) <paramref name="to"/>, oldest first.</summary>
    public Task<IReadOnlyList<SongUse>> GetUsesAsync(DateTimeOffset from, DateTimeOffset to, CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<SongUse>>(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT song_id, title, author, ccli, copyright, used_at FROM song_usage WHERE used_at >= $from AND used_at < $to ORDER BY used_at;";
        cmd.Parameters.AddWithValue("$from", UsageTime(from));
        cmd.Parameters.AddWithValue("$to", UsageTime(to));
        using var reader = cmd.ExecuteReader();
        var uses = new List<SongUse>();
        while (reader.Read())
        {
            uses.Add(new SongUse(
                reader.IsDBNull(0) ? null : reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                DateTimeOffset.Parse(reader.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal)));
        }

        return uses;
    }, cancellationToken);

    /// <summary>Deletes the uses older than <paramref name="before"/> (the log is kept for a number of years); returns how many were removed.</summary>
    public async Task<int> DeleteUsesBeforeAsync(DateTimeOffset before, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var connection = Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "DELETE FROM song_usage WHERE used_at < $before;";
                cmd.Parameters.AddWithValue("$before", UsageTime(before));
                return cmd.ExecuteNonQuery();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Deletes the whole song usage log; returns how many uses were removed.</summary>
    public async Task<int> ClearUsesAsync(CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() =>
            {
                using var connection = Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "DELETE FROM song_usage;";
                return cmd.ExecuteNonQuery();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<IReadOnlyList<Theme>> GetThemesAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<Theme>>(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT name, data FROM themes ORDER BY name COLLATE NOCASE;";
        using var reader = cmd.ExecuteReader();
        var themes = new List<Theme>();
        while (reader.Read())
        {
            themes.Add(QueleaThemeFormat.Parse(reader.GetString(1)) with { Name = reader.GetString(0) });
        }

        return themes;
    }, cancellationToken);

    public async Task SaveThemeAsync(Theme theme, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var connection = Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "INSERT INTO themes(name, data) VALUES ($name, $data) ON CONFLICT(name) DO UPDATE SET data = excluded.data;";
                cmd.Parameters.AddWithValue("$name", theme.Name);
                cmd.Parameters.AddWithValue("$data", QueleaThemeFormat.Format(theme));
                cmd.ExecuteNonQuery();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task DeleteThemeAsync(string name, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await Task.Run(() =>
            {
                using var connection = Open();
                using var cmd = connection.CreateCommand();
                cmd.CommandText = "DELETE FROM themes WHERE name = $name;";
                cmd.Parameters.AddWithValue("$name", name);
                cmd.ExecuteNonQuery();
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>
    /// Songs whose book and number match a query such as "opw 733", "Ps. 42", "liedboek 868" or a bare "868":
    /// the number must match exactly, and the words before it the start of the book's name (accents and case
    /// ignored). Empty when the query does not end in a number.
    /// </summary>
    private static List<SongSummary> NumberSearch(SqliteConnection connection, string query, CancellationToken cancellationToken)
    {
        if (SongReference.Parse(query) is not { } wanted)
        {
            return [];
        }

        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, author, song_book, song_number FROM songs
            WHERE song_number = $number COLLATE NOCASE
            ORDER BY song_book COLLATE NOCASE, title COLLATE NOCASE
            LIMIT 200;
            """;
        cmd.Parameters.AddWithValue("$number", wanted.Number);
        var list = new List<SongSummary>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (SongReference.BookMatches(reader.GetString(3), wanted.Book))
            {
                list.Add(new SongSummary(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), Song.FormatReference(reader.GetString(3), reader.GetString(4))));
            }
        }

        return list;
    }

    /// <summary>Turns free text into a safe FTS5 expression: each word becomes a quoted prefix term.</summary>
    internal static string? BuildMatchExpression(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return null;
        }

        var terms = new StringBuilder();
        var word = new StringBuilder();
        foreach (var c in query.Normalize(NormalizationForm.FormC))
        {
            if (char.IsLetterOrDigit(c) || c == '\'' || c == '’')
            {
                word.Append(c);
            }
            else
            {
                AppendTerm();
            }

            if (terms.Length > 1000)
            {
                break;
            }
        }

        AppendTerm();
        return terms.Length == 0 ? null : terms.ToString();

        void AppendTerm()
        {
            if (word.Length == 0)
            {
                return;
            }

            if (terms.Length > 0)
            {
                terms.Append(' ');
            }

            // Double quotes are the only special character inside an FTS5 string; we never let one through.
            terms.Append('"').Append(word.Replace("\"", string.Empty)).Append("\"*");
            word.Clear();
        }
    }

    private List<SongSummary> SubstringSearch(string query, int limit, CancellationToken cancellationToken)
    {
        var terms = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(10).ToArray();
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        var where = new StringBuilder();
        for (var i = 0; i < terms.Length; i++)
        {
            if (i > 0)
            {
                where.Append(" AND ");
            }

            // LIKE wildcards in user input are escaped; the value itself is always a parameter.
            where.Append(CultureInfo.InvariantCulture, $"(title LIKE $t{i} ESCAPE '!' OR author LIKE $t{i} ESCAPE '!' OR lyrics LIKE $t{i} ESCAPE '!')");
            var escaped = terms[i].Replace("!", "!!").Replace("%", "!%").Replace("_", "!_");
            cmd.Parameters.AddWithValue($"$t{i}", $"%{escaped}%");
        }

        cmd.CommandText = $"""
            SELECT id, title, author, song_book, song_number FROM songs
            WHERE {where}
            ORDER BY (title LIKE $t0 ESCAPE '!') DESC, title COLLATE NOCASE
            LIMIT $limit;
            """;
        cmd.Parameters.AddWithValue("$limit", limit);
        return ReadSummaries(cmd, cancellationToken);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        try
        {
            connection.Open();
            Execute(connection, "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;");
            return connection;
        }
        catch
        {
            // A file that is no database fails here: without this the connection keeps the file locked.
            connection.Dispose();
            throw;
        }
    }

    private static long? FindBySource(SqliteConnection connection, SqliteTransaction tx, string source, string sourceId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id FROM songs WHERE source = $source AND source_id = $sid;";
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$sid", sourceId);
        var result = cmd.ExecuteScalar();
        return result is null or DBNull ? null : Convert.ToInt64(result, CultureInfo.InvariantCulture);
    }

    /// <param name="fromSync">
    /// True when the song comes from the portal: its modification time is kept and it is not marked as a change
    /// to send back. Otherwise the song is stamped now and sent on the next sync.
    /// </param>
    private static long Upsert(SqliteConnection connection, SqliteTransaction? tx, Song song, string? source, string? sourceId, bool fromSync = false)
    {
        if (!fromSync)
        {
            song.Modified = DateTimeOffset.UtcNow;
        }

        if (song.Id == 0 && (song.SyncId == Guid.Empty || SyncIdTaken(connection, tx, song.SyncId)))
        {
            // A new song, or a copy of one (a clone keeps its original's id): it gets an id of its own.
            song.SyncId = Guid.NewGuid();
        }

        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        if (song.Id == 0)
        {
            cmd.CommandText = """
                INSERT INTO songs(title, author, lyrics, ccli, copyright, year, publisher, song_key, capo, notes, sequence, theme_name, translations, modified, source, source_id, sync_id, sync_pending, song_book, song_number, links)
                VALUES ($title, $author, $lyrics, $ccli, $copyright, $year, $publisher, $key, $capo, $notes, $sequence, $theme, $translations, $modified, $source, $sid, $syncId, $pending, $book, $number, $links)
                RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$source", (object?)source ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$sid", (object?)sourceId ?? DBNull.Value);
        }
        else
        {
            cmd.CommandText = """
                UPDATE songs SET title=$title, author=$author, lyrics=$lyrics, ccli=$ccli, copyright=$copyright, year=$year,
                    publisher=$publisher, song_key=$key, capo=$capo, notes=$notes, sequence=$sequence, theme_name=$theme,
                    translations=$translations, modified=$modified, sync_id=COALESCE($syncId, sync_id), sync_pending=$pending,
                    song_book=$book, song_number=$number, links=$links
                WHERE id = $id
                RETURNING id;
                """;
            cmd.Parameters.AddWithValue("$id", song.Id);
        }

        cmd.Parameters.AddWithValue("$title", song.Title.Trim());
        cmd.Parameters.AddWithValue("$author", song.Author.Trim());
        cmd.Parameters.AddWithValue("$lyrics", song.Lyrics);
        cmd.Parameters.AddWithValue("$ccli", song.Ccli);
        cmd.Parameters.AddWithValue("$copyright", song.Copyright);
        cmd.Parameters.AddWithValue("$year", song.Year);
        cmd.Parameters.AddWithValue("$publisher", song.Publisher);
        cmd.Parameters.AddWithValue("$key", song.Key);
        cmd.Parameters.AddWithValue("$capo", song.Capo);
        cmd.Parameters.AddWithValue("$book", song.SongBook.Trim());
        cmd.Parameters.AddWithValue("$number", song.SongNumber.Trim());
        cmd.Parameters.AddWithValue("$links", SongLinks.Clean(song.Links));
        cmd.Parameters.AddWithValue("$notes", song.Notes);
        cmd.Parameters.AddWithValue("$sequence", song.Sequence);
        cmd.Parameters.AddWithValue("$theme", (object?)song.ThemeName ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$translations", JsonSerializer.Serialize(song.Translations, StorageJsonContext.Default.DictionaryStringString));
        cmd.Parameters.AddWithValue("$modified", song.Modified.ToString("O", CultureInfo.InvariantCulture));
        // An update of a song read without its id (an import matched by source) keeps the stored id.
        cmd.Parameters.AddWithValue("$syncId", song.SyncId == Guid.Empty ? DBNull.Value : song.SyncId.ToString("N"));
        cmd.Parameters.AddWithValue("$pending", fromSync ? 0 : 1);
        var result = cmd.ExecuteScalar();
        if (result is null)
        {
            throw new InvalidOperationException($"Song {song.Id} no longer exists.");
        }

        var id = Convert.ToInt64(result, CultureInfo.InvariantCulture);
        if (song.SyncId == Guid.Empty)
        {
            using var read = connection.CreateCommand();
            read.Transaction = tx;
            read.CommandText = "SELECT sync_id FROM songs WHERE id = $id;";
            read.Parameters.AddWithValue("$id", id);
            song.SyncId = read.ExecuteScalar() is string stored && Guid.TryParse(stored, out var syncId) ? syncId : Guid.Empty;
        }

        return id;
    }

    private static bool SyncIdTaken(SqliteConnection connection, SqliteTransaction? tx, Guid syncId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT 1 FROM songs WHERE sync_id = $syncId;";
        cmd.Parameters.AddWithValue("$syncId", syncId.ToString("N"));
        return cmd.ExecuteScalar() is not null;
    }

    private static List<SongSummary> ReadSummaries(SqliteCommand cmd, CancellationToken cancellationToken)
    {
        var list = new List<SongSummary>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            list.Add(new SongSummary(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), Song.FormatReference(reader.GetString(3), reader.GetString(4))));
        }

        return list;
    }

    private static Song ReadSong(SqliteDataReader r)
    {
        var translations = JsonSerializer.Deserialize(r.GetString(r.GetOrdinal("translations")), StorageJsonContext.Default.DictionaryStringString);
        return new Song
        {
            Id = r.GetInt64(r.GetOrdinal("id")),
            Title = r.GetString(r.GetOrdinal("title")),
            Author = r.GetString(r.GetOrdinal("author")),
            Lyrics = r.GetString(r.GetOrdinal("lyrics")),
            Ccli = r.GetString(r.GetOrdinal("ccli")),
            Copyright = r.GetString(r.GetOrdinal("copyright")),
            Year = r.GetString(r.GetOrdinal("year")),
            Publisher = r.GetString(r.GetOrdinal("publisher")),
            Key = r.GetString(r.GetOrdinal("song_key")),
            Capo = r.GetString(r.GetOrdinal("capo")),
            Notes = r.GetString(r.GetOrdinal("notes")),
            SongBook = r.GetString(r.GetOrdinal("song_book")),
            SongNumber = r.GetString(r.GetOrdinal("song_number")),
            Links = r.GetString(r.GetOrdinal("links")),
            Sequence = r.GetString(r.GetOrdinal("sequence")),
            ThemeName = r.IsDBNull(r.GetOrdinal("theme_name")) ? null : r.GetString(r.GetOrdinal("theme_name")),
            Translations = translations is null ? new(StringComparer.Ordinal) : new(translations, StringComparer.Ordinal),
            Modified = DateTimeOffset.Parse(r.GetString(r.GetOrdinal("modified")), CultureInfo.InvariantCulture),
            SyncId = r.IsDBNull(r.GetOrdinal("sync_id")) || !Guid.TryParse(r.GetString(r.GetOrdinal("sync_id")), out var syncId) ? Guid.Empty : syncId,
        };
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    // Table and column names are constants from this class, never user input.
    private static void AddColumnIfMissing(SqliteConnection connection, string table, string column, string definition)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT 1 FROM pragma_table_info($table) WHERE name = $column;";
        cmd.Parameters.AddWithValue("$table", table);
        cmd.Parameters.AddWithValue("$column", column);
        if (cmd.ExecuteScalar() is null)
        {
            Execute(connection, $"ALTER TABLE {table} ADD COLUMN {column} {definition};");
        }
    }

    private static object? Scalar(SqliteConnection connection, string sql)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    public void Dispose()
    {
        _writeGate.Dispose();
        SqliteConnection.ClearAllPools();
    }
}

public sealed record SongSummary(long Id, string Title, string Author, string Reference = "")
{
    public override string ToString() =>
        (Reference.Length == 0 || SongReference.TitleHasNumber(Title, Reference) ? string.Empty : Reference + " · ")
        + (string.IsNullOrEmpty(Author) ? Title : $"{Title} - {Author}");
}

[System.Text.Json.Serialization.JsonSerializable(typeof(Dictionary<string, string>))]
internal sealed partial class StorageJsonContext : System.Text.Json.Serialization.JsonSerializerContext;
