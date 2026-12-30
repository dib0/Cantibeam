using System.Globalization;
using Cantibeam.Core.Songs;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Core.Storage;

/// <summary>A song deleted on this device, kept until the deletion has reached the portal.</summary>
/// <param name="SyncId">The song's sync id.</param>
/// <param name="DeletedAt">When it was deleted (UTC).</param>
public sealed record SongTombstone(Guid SyncId, DateTimeOffset DeletedAt);

/// <summary>A song use with the ids the portal needs to store it once, whichever device sends it.</summary>
/// <param name="SyncId">The id of this use, the same on every device.</param>
/// <param name="SongSyncId">The sync id of the song, when it is (still) in the library.</param>
/// <param name="Use">The use itself.</param>
public sealed record SyncedSongUse(Guid SyncId, Guid? SongSyncId, SongUse Use);

/// <summary>The local side of the portal sync: what changed here, and applying what changed elsewhere.</summary>
public sealed partial class SongRepository
{
    /// <summary>Tombstones older than this are dropped even when never sent (the device was not linked).</summary>
    public static readonly TimeSpan TombstoneLifetime = TimeSpan.FromDays(90);

    /// <summary>Songs changed on this device since they were last sent to the portal, and songs deleted here.</summary>
    public Task<(IReadOnlyList<Song> Changed, IReadOnlyList<SongTombstone> Deleted)> GetPendingSongChangesAsync(CancellationToken cancellationToken = default) =>
        Task.Run<(IReadOnlyList<Song>, IReadOnlyList<SongTombstone>)>(() =>
        {
            using var connection = Open();
            var changed = new List<Song>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT * FROM songs WHERE sync_pending = 1 ORDER BY id;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    changed.Add(ReadSong(reader));
                }
            }

            var deleted = new List<SongTombstone>();
            using (var cmd = connection.CreateCommand())
            {
                cmd.CommandText = "SELECT sync_id, deleted_at FROM song_tombstones ORDER BY deleted_at;";
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    if (Guid.TryParse(reader.GetString(0), out var id))
                    {
                        deleted.Add(new SongTombstone(id, ParseTime(reader.GetString(1))));
                    }
                }
            }

            return (changed, deleted);
        }, cancellationToken);

    /// <summary>
    /// Notes that the portal has these songs and deletions. A song changed again after it was read for sending
    /// (its modification time differs) stays pending, so that change is sent next time.
    /// </summary>
    public async Task MarkSongsSyncedAsync(IEnumerable<Song> sent, IEnumerable<Guid> sentDeletions, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sent);
        ArgumentNullException.ThrowIfNull(sentDeletions);
        var songs = sent.ToList();
        var deletions = sentDeletions.ToList();
        await WriteAsync(connection =>
        {
            using var tx = connection.BeginTransaction();
            foreach (var song in songs)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE songs SET sync_pending = 0 WHERE sync_id = $id AND modified = $modified;";
                cmd.Parameters.AddWithValue("$id", song.SyncId.ToString("N"));
                cmd.Parameters.AddWithValue("$modified", song.Modified.ToString("O", CultureInfo.InvariantCulture));
                cmd.ExecuteNonQuery();
            }

            foreach (var id in deletions)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM song_tombstones WHERE sync_id = $id;";
                cmd.Parameters.AddWithValue("$id", id.ToString("N"));
                cmd.ExecuteNonQuery();
            }

            using (var prune = connection.CreateCommand())
            {
                prune.Transaction = tx;
                prune.CommandText = "DELETE FROM song_tombstones WHERE deleted_at < $before;";
                prune.Parameters.AddWithValue("$before", (DateTimeOffset.UtcNow - TombstoneLifetime).ToString("O", CultureInfo.InvariantCulture));
                prune.ExecuteNonQuery();
            }

            tx.Commit();
            return 0;
        }, raiseChanged: false, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies songs changed and deleted on the portal. The later change wins: a song changed here after the
    /// portal's version (and not yet sent) is kept, and will be sent on this sync. Returns how many songs changed.
    /// </summary>
    /// <param name="changed">The songs changed on the portal.</param>
    /// <param name="deleted">The songs deleted on the portal.</param>
    /// <param name="withoutBook">Sync ids of changed songs that came without song book and number (an older portal does not know them): these keep the ones they have here.</param>
    /// <param name="cancellationToken">Stops the work.</param>
    public async Task<int> ApplyRemoteSongChangesAsync(IEnumerable<Song> changed, IEnumerable<SongTombstone> deleted, IReadOnlySet<Guid>? withoutBook = null, IReadOnlySet<Guid>? withoutLinks = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changed);
        ArgumentNullException.ThrowIfNull(deleted);
        var songs = changed.Where(s => s.SyncId != Guid.Empty).ToList();
        var deletions = deleted.ToList();
        if (songs.Count == 0 && deletions.Count == 0)
        {
            return 0;
        }

        return await WriteAsync(connection =>
        {
            using var tx = connection.BeginTransaction();
            var count = 0;
            foreach (var remote in songs)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var local = FindBySyncId(connection, tx, remote.SyncId);
                if (local is { Pending: true } && local.Value.Modified > remote.Modified)
                {
                    continue;
                }

                var song = remote.Clone();
                song.Id = local?.Id ?? 0;
                if (local is not null && withoutBook?.Contains(remote.SyncId) == true)
                {
                    (song.SongBook, song.SongNumber) = ReadBook(connection, tx, local.Value.Id);
                }

                if (local is not null && withoutLinks?.Contains(remote.SyncId) == true)
                {
                    song.Links = ReadLinks(connection, tx, local.Value.Id);
                }

                Upsert(connection, tx, song, null, null, fromSync: true);
                count++;
            }

            foreach (var tombstone in deletions)
            {
                var local = FindBySyncId(connection, tx, tombstone.SyncId);
                if (local is null || (local.Value.Pending && local.Value.Modified > tombstone.DeletedAt))
                {
                    continue;
                }

                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "DELETE FROM songs WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", local.Value.Id);
                cmd.ExecuteNonQuery();
                count++;
            }

            tx.Commit();
            return count;
        }, raiseChanged: true, cancellationToken).ConfigureAwait(false);
    }

    private static (string Book, string Number) ReadBook(SqliteConnection connection, SqliteTransaction tx, long id)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT song_book, song_number FROM songs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetString(0), reader.GetString(1)) : (string.Empty, string.Empty);
    }

    private static string ReadLinks(SqliteConnection connection, SqliteTransaction tx, long id)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT links FROM songs WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        return cmd.ExecuteScalar() as string ?? string.Empty;
    }

    /// <summary>The song uses not yet sent to the portal, oldest first.</summary>
    public Task<IReadOnlyList<SyncedSongUse>> GetPendingUsesAsync(CancellationToken cancellationToken = default) => Task.Run<IReadOnlyList<SyncedSongUse>>(() =>
    {
        using var connection = Open();
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            SELECT u.sync_id, s.sync_id, u.song_id, u.title, u.author, u.ccli, u.copyright, u.used_at
            FROM song_usage u LEFT JOIN songs s ON s.id = u.song_id
            WHERE u.sync_pending = 1 AND u.sync_id IS NOT NULL
            ORDER BY u.used_at;
            """;
        using var reader = cmd.ExecuteReader();
        var uses = new List<SyncedSongUse>();
        while (reader.Read())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(reader.GetString(0), out var id))
            {
                continue;
            }

            Guid? songId = !reader.IsDBNull(1) && Guid.TryParse(reader.GetString(1), out var s) ? s : null;
            uses.Add(new SyncedSongUse(id, songId, new SongUse(
                reader.IsDBNull(2) ? null : reader.GetInt64(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                ParseTime(reader.GetString(7)))));
        }

        return uses;
    }, cancellationToken);

    /// <summary>Notes that the portal has these uses.</summary>
    public Task MarkUsesSyncedAsync(IEnumerable<Guid> ids, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var list = ids.ToList();
        return WriteAsync(connection =>
        {
            using var tx = connection.BeginTransaction();
            foreach (var id in list)
            {
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE song_usage SET sync_pending = 0 WHERE sync_id = $id;";
                cmd.Parameters.AddWithValue("$id", id.ToString("N"));
                cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return 0;
        }, raiseChanged: false, cancellationToken);
    }

    /// <summary>
    /// Adds uses made on other devices of the organisation; a use already here (same id) is skipped.
    /// Returns how many were added.
    /// </summary>
    public Task<int> ImportRemoteUsesAsync(IEnumerable<SyncedSongUse> uses, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(uses);
        var list = uses.ToList();
        return WriteAsync(connection =>
        {
            using var tx = connection.BeginTransaction();
            var added = 0;
            foreach (var use in list)
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var cmd = connection.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = """
                    INSERT OR IGNORE INTO song_usage (song_id, title, author, ccli, copyright, used_at, sync_id, sync_pending)
                    VALUES ((SELECT id FROM songs WHERE sync_id = $songSyncId), $title, $author, $ccli, $copyright, $at, $syncId, 0);
                    """;
                cmd.Parameters.AddWithValue("$songSyncId", use.SongSyncId is { } s ? s.ToString("N") : DBNull.Value);
                cmd.Parameters.AddWithValue("$title", use.Use.Title ?? string.Empty);
                cmd.Parameters.AddWithValue("$author", use.Use.Author ?? string.Empty);
                cmd.Parameters.AddWithValue("$ccli", use.Use.Ccli ?? string.Empty);
                cmd.Parameters.AddWithValue("$copyright", use.Use.Copyright ?? string.Empty);
                cmd.Parameters.AddWithValue("$at", UsageTime(use.Use.UsedAt));
                cmd.Parameters.AddWithValue("$syncId", use.SyncId.ToString("N"));
                added += cmd.ExecuteNonQuery();
            }

            tx.Commit();
            return added;
        }, raiseChanged: false, cancellationToken);
    }

    // Runs one write under the write gate, off the calling thread.
    private async Task<T> WriteAsync<T>(Func<SqliteConnection, T> work, bool raiseChanged, CancellationToken cancellationToken)
    {
        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        T result;
        try
        {
            result = await Task.Run(() =>
            {
                using var connection = Open();
                return work(connection);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeGate.Release();
        }

        if (raiseChanged)
        {
            SongsChanged?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    private static (long Id, DateTimeOffset Modified, bool Pending)? FindBySyncId(SqliteConnection connection, SqliteTransaction tx, Guid syncId)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT id, modified, sync_pending FROM songs WHERE sync_id = $id;";
        cmd.Parameters.AddWithValue("$id", syncId.ToString("N"));
        using var reader = cmd.ExecuteReader();
        return reader.Read() ? (reader.GetInt64(0), ParseTime(reader.GetString(1)), reader.GetInt64(2) != 0) : null;
    }

    private static DateTimeOffset ParseTime(string text) =>
        DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
}
