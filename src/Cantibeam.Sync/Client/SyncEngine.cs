using System.Security.Cryptography;
using System.Text.Json;
using Cantibeam.Core.Storage;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>What the app remembers between syncs: where each stream stopped, and the files as last synced.</summary>
public sealed class SyncState
{
    public long SongCursor { get; set; }

    public long UsageCursor { get; set; }

    /// <summary>Per library file ("bible:kjv.xml", "media:images/a.png"): its content hash at the last sync.</summary>
    public Dictionary<string, string> Files { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Hashes of local files by path, size and write time, so unchanged files are not read again.</summary>
    public Dictionary<string, string> HashCache { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Reads the state; a missing or damaged file starts afresh (the next sync then compares everything).</summary>
    public static SyncState Load(string path)
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<SyncState>(File.ReadAllText(path)) ?? new SyncState() : new SyncState();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new SyncState();
        }
    }

    /// <summary>Writes the state through a temporary file, so a crash never leaves half a file.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>The outcome of one sync.</summary>
public sealed record SyncReport(int SongsSent, int SongsReceived, int UsesSent, int UsesReceived, int FilesUploaded, int FilesDownloaded, int FilesDeleted)
{
    /// <summary>True when anything changed on this computer (so the app reloads its lists).</summary>
    public bool ChangedLocally => SongsReceived > 0 || FilesDownloaded > 0 || FilesDeleted > 0;
}

/// <summary>
/// One sync with the portal, both ways: songs (last change wins), song usage (merged), and the Bible and media
/// libraries (files compared with how they were at the last sync, so a deletion on either side is carried over
/// and not undone). Schedules are not part of it: they are downloaded on request.
/// </summary>
public sealed class SyncEngine(PortalClient client, SongRepository songs, string biblesDirectory, string mediaDirectory, string statePath)
{
    /// <summary>Runs one sync. Progress is saved after each step, so an interrupted sync goes on where it stopped.</summary>
    public async Task<SyncReport> RunAsync(CancellationToken cancellationToken = default)
    {
        var state = SyncState.Load(statePath);
        var (songsSent, songsReceived) = await SyncSongsAsync(state, cancellationToken).ConfigureAwait(false);
        var (usesSent, usesReceived) = await SyncUsageAsync(state, cancellationToken).ConfigureAwait(false);
        var bibles = await SyncFilesAsync(state, LibraryFileKind.Bible, biblesDirectory, cancellationToken).ConfigureAwait(false);
        var media = await SyncFilesAsync(state, LibraryFileKind.Media, mediaDirectory, cancellationToken).ConfigureAwait(false);
        return new SyncReport(songsSent, songsReceived, usesSent, usesReceived,
            bibles.Uploaded + media.Uploaded, bibles.Downloaded + media.Downloaded, bibles.Deleted + media.Deleted);
    }

    /// <summary>Forgets what was synced (after unlinking), so a new link compares everything again.</summary>
    public void Reset()
    {
        if (File.Exists(statePath))
        {
            File.Delete(statePath);
        }
    }

    private async Task<(int Sent, int Received)> SyncSongsAsync(SyncState state, CancellationToken cancellationToken)
    {
        int sent = 0, received = 0;
        for (var round = 0; round < 10_000; round++)
        {
            var (changed, deleted) = await songs.GetPendingSongChangesAsync(cancellationToken).ConfigureAwait(false);
            var sendSongs = changed.Take(SyncApi.PageSize).ToList();
            var sendDeleted = deleted.Take(SyncApi.PageSize - sendSongs.Count).ToList();
            var response = await client.SyncSongsAsync(new SongSyncRequest(state.SongCursor,
                [.. sendSongs.Select(SongDto.From)], [.. sendDeleted.Select(SongDeletionDto.From)]), cancellationToken).ConfigureAwait(false);
            await songs.MarkSongsSyncedAsync(sendSongs, sendDeleted.Select(d => d.SyncId), cancellationToken).ConfigureAwait(false);
            // A portal from before song books sends neither field; the songs then keep the ones they have here.
            var withoutBook = response.Changed.Where(d => d.SongBook is null && d.SongNumber is null).Select(d => d.SyncId).ToHashSet();
            received += await songs.ApplyRemoteSongChangesAsync(response.Changed.Select(d => d.ToSong()), response.Deleted.Select(d => d.ToTombstone()), withoutBook,
                response.Changed.Where(d => d.Links is null).Select(d => d.SyncId).ToHashSet(), cancellationToken).ConfigureAwait(false);
            sent += sendSongs.Count + sendDeleted.Count;
            state.SongCursor = response.Cursor;
            state.Save(statePath);
            if (!response.More && changed.Count + deleted.Count <= sendSongs.Count + sendDeleted.Count)
            {
                break;
            }
        }

        return (sent, received);
    }

    private async Task<(int Sent, int Received)> SyncUsageAsync(SyncState state, CancellationToken cancellationToken)
    {
        int sent = 0, received = 0;
        for (var round = 0; round < 10_000; round++)
        {
            var pending = await songs.GetPendingUsesAsync(cancellationToken).ConfigureAwait(false);
            var send = pending.Take(SyncApi.PageSize).ToList();
            var response = await client.SyncUsageAsync(new UsageSyncRequest(state.UsageCursor, [.. send.Select(SongUseDto.From)]), cancellationToken).ConfigureAwait(false);
            await songs.MarkUsesSyncedAsync(send.Select(u => u.SyncId), cancellationToken).ConfigureAwait(false);
            received += await songs.ImportRemoteUsesAsync(response.Uses.Select(u => u.ToUse()), cancellationToken).ConfigureAwait(false);
            sent += send.Count;
            state.UsageCursor = response.Cursor;
            state.Save(statePath);
            if (!response.More && pending.Count <= send.Count)
            {
                break;
            }
        }

        return (sent, received);
    }

    private async Task<(int Uploaded, int Downloaded, int Deleted)> SyncFilesAsync(SyncState state, LibraryFileKind kind, string root, CancellationToken cancellationToken)
    {
        int uploaded = 0, downloaded = 0, deleted = 0;
        var prefix = kind == LibraryFileKind.Bible ? "bible:" : "media:";
        var remote = (await client.ListFilesAsync(kind, cancellationToken).ConfigureAwait(false))
            .Where(f => LibraryPath.IsValid(kind, f.Name))
            .ToDictionary(f => f.Name, StringComparer.Ordinal);
        var local = LocalFiles(kind, root).ToDictionary(n => n, n => LibraryPath.ToLocalPath(root, kind, n), StringComparer.Ordinal);
        var names = remote.Keys.Concat(local.Keys)
            .Concat(state.Files.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Select(k => k[prefix.Length..]))
            .Distinct(StringComparer.Ordinal)
            .Where(n => LibraryPath.IsValid(kind, n))
            .Order(StringComparer.Ordinal)
            .ToList();

        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = prefix + name;
            state.Files.TryGetValue(key, out var known);
            remote.TryGetValue(name, out var there);
            var here = local.TryGetValue(name, out var path) ? Hash(state, path) : null;
            var thereHash = there is { Deleted: false } ? there.Sha256 : null;

            if (here is null && thereHash is null)
            {
                state.Files.Remove(key);
            }
            else if (here == thereHash)
            {
                state.Files[key] = here!;
            }
            else if (here is not null && thereHash is null)
            {
                if (there is { Deleted: true } && known == here)
                {
                    // Deleted on the portal and not changed here since: delete here too.
                    DeleteLocal(path!);
                    state.Files.Remove(key);
                    deleted++;
                }
                else if (await UploadAsync(kind, name, path!, cancellationToken).ConfigureAwait(false))
                {
                    state.Files[key] = here;
                    uploaded++;
                }
            }
            else if (here is null)
            {
                if (known == thereHash)
                {
                    // Deleted here and not changed on the portal since: delete there too.
                    await client.DeleteFileAsync(kind, name, cancellationToken).ConfigureAwait(false);
                    state.Files.Remove(key);
                    deleted++;
                }
                else
                {
                    state.Files[key] = await DownloadAsync(kind, name, LibraryPath.ToLocalPath(root, kind, name), thereHash!, cancellationToken).ConfigureAwait(false);
                    downloaded++;
                }
            }
            else
            {
                // Both have it, different: the side that did not change since the last sync takes the other's.
                var localChanged = known != here;
                var remoteChanged = known != thereHash;
                var takeRemote = remoteChanged && (!localChanged || there!.Modified > File.GetLastWriteTimeUtc(path!));
                if (takeRemote)
                {
                    state.Files[key] = await DownloadAsync(kind, name, path!, thereHash!, cancellationToken).ConfigureAwait(false);
                    downloaded++;
                }
                else if (await UploadAsync(kind, name, path!, cancellationToken).ConfigureAwait(false))
                {
                    state.Files[key] = here;
                    uploaded++;
                }
            }

            state.Save(statePath);
        }

        return (uploaded, downloaded, deleted);
    }

    // The library files under root that can be synced (others, such as hidden files, are left alone).
    private static IEnumerable<string> LocalFiles(LibraryFileKind kind, string root)
    {
        if (!Directory.Exists(root))
        {
            yield break;
        }

        if (kind == LibraryFileKind.Bible)
        {
            foreach (var file in Directory.EnumerateFiles(root))
            {
                var name = Path.GetFileName(file);
                if (LibraryPath.IsValid(kind, name))
                {
                    yield return name;
                }
            }

            yield break;
        }

        foreach (var folder in LibraryPath.MediaFolders)
        {
            var dir = Path.Combine(root, folder);
            if (!Directory.Exists(dir))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(dir))
            {
                var name = folder + "/" + Path.GetFileName(file);
                if (LibraryPath.IsPresentation(name)
                    && (Path.GetFileName(file).StartsWith("~$", StringComparison.Ordinal) || Core.Schedules.ScheduleItemTypes.ForFile(file)?.Kind != Core.Schedules.ScheduleItemKind.Presentation))
                {
                    // PowerPoint's own lock file ("~$Welcome.pptx") or a picture that was put in the wrong folder.
                    continue;
                }

                if (LibraryPath.IsValid(kind, name))
                {
                    yield return name;
                }
            }
        }
    }

    // Returns false for a standard presentation that the portal refuses as a bad request: a portal from before
    // standard presentations does not know their folder. The file then stays on this computer, and is offered again
    // at each sync until the portal is brought up to date. Any other refusal (too large, not allowed) fails the sync
    // with the portal's message, as it does for a picture.
    private async Task<bool> UploadAsync(LibraryFileKind kind, string name, string path, CancellationToken cancellationToken)
    {
        try
        {
            await client.UploadFileAsync(kind, name, () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, FileOptions.Asynchronous),
                new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Refused && ex.Status == 400 && LibraryPath.IsPresentation(name))
        {
            return false;
        }
    }

    // Downloads to a temporary file, checks the hash, then puts it in place. Returns the hash.
    private async Task<string> DownloadAsync(LibraryFileKind kind, string name, string path, string expectedHash, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".cbdownload";
        try
        {
            await using (var output = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await client.DownloadFileAsync(kind, name, output, cancellationToken).ConfigureAwait(false);
            }

            string hash;
            await using (var check = File.OpenRead(temp))
            {
                hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(check, cancellationToken).ConfigureAwait(false));
            }

            if (!string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase))
            {
                throw new PortalClientException(PortalFailure.Unreachable, $"{name} arrived damaged; it is downloaded again at the next sync.");
            }

            File.Move(temp, path, overwrite: true);
            return hash;
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    private static void DeleteLocal(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
            // In use (a video playing): it is deleted at a later sync.
        }
    }

    // The SHA-256 of a local file, cached by path, size and write time.
    private static string Hash(SyncState state, string path)
    {
        var info = new FileInfo(path);
        var cacheKey = $"{path}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        if (state.HashCache.TryGetValue(cacheKey, out var cached))
        {
            return cached;
        }

        state.HashCache.Keys.Where(k => k.StartsWith(path + "|", StringComparison.Ordinal)).ToList().ForEach(k => state.HashCache.Remove(k));
        using var stream = File.OpenRead(path);
        var hash = Convert.ToHexStringLower(SHA256.HashData(stream));
        state.HashCache[cacheKey] = hash;
        return hash;
    }
}
