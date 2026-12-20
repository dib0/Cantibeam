using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Songs;

namespace Cantibeam.Core.Recovery;

/// <summary>Unsaved work left behind by a Cantibeam that did not close properly.</summary>
public sealed record RecoveredSession(
    string Id,
    DateTimeOffset SavedAt,
    string? ScheduleName,
    int ItemCount,
    bool HasSchedule,
    string? SongTitle,
    bool SongIsForSchedule = false)
{
    public bool HasSongDraft => SongTitle is not null;
}

/// <summary>
/// Keeps copies of unsaved work (the schedule, and a song open in the editor) in the recovery folder
/// while Cantibeam runs, and removes them when it closes normally. Each running Cantibeam writes its
/// own files, named after its process, so a second copy running on the same data never takes them
/// for a crash.
/// </summary>
public sealed class RecoveryStore : IDisposable
{
    private const string ScheduleExtension = ".schedule";
    private const string MetaExtension = ".json";
    private const string SongExtension = ".song.json";

    private readonly string _directory;
    private readonly Func<string, bool> _isRunning;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _closed;

    /// <param name="directory">The recovery folder.</param>
    /// <param name="sessionId">This session's name; by default made from the process id and start time.</param>
    /// <param name="isRunning">Whether the session with this name is still running; by default checks the process.</param>
    public RecoveryStore(string directory, string? sessionId = null, Func<string, bool>? isRunning = null)
    {
        _directory = directory;
        SessionId = sessionId ?? CurrentSessionId();
        _isRunning = isRunning ?? IsProcessRunning;
    }

    public string SessionId { get; }

    private string SchedulePath(string id) => Path.Combine(_directory, id + ScheduleExtension);

    private string MetaPath(string id) => Path.Combine(_directory, id + MetaExtension);

    private string SongPath(string id) => Path.Combine(_directory, id + SongExtension);

    /// <summary>Keeps a copy of the schedule while it has unsaved changes, and removes it once it has none.</summary>
    public async Task SaveScheduleAsync(Schedule schedule, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);

        // Read everything from the schedule before the first await: it belongs to the UI thread.
        var modified = schedule.IsModified && schedule.Items.Count > 0;
        var meta = new RecoveryMeta(DateTimeOffset.Now, schedule.FilePath, schedule.Items.Count);
        var manifest = modified ? ScheduleFile.ToManifest(schedule) : null;

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_closed)
            {
                return;
            }

            if (manifest is null)
            {
                TryDelete(SchedulePath(SessionId));
                TryDelete(MetaPath(SessionId));
                return;
            }

            Directory.CreateDirectory(_directory);
            await AwayFromCaller(async () =>
            {
                await ScheduleFile.WriteManifestAsync(manifest, SchedulePath(SessionId), cancellationToken).ConfigureAwait(false);
                await WriteJsonAsync(MetaPath(SessionId), meta, RecoveryJsonContext.Default.RecoveryMeta, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    // Close waits on the UI thread for a copy being written, so no part of the writing (closing the file included)
    // may need that thread: both would wait for ever.
    private static Task AwayFromCaller(Func<Task> write) => Task.Run(write, CancellationToken.None);

    /// <summary>
    /// Keeps a copy of a song being edited; <paramref name="forSchedule"/> when it is the schedule's copy of the song,
    /// so restoring it does not change the library.
    /// </summary>
    public async Task SaveSongDraftAsync(Song song, bool forSchedule = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(song);
        var draft = SongDto.From(song) with { ForSchedule = forSchedule ? true : null };
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_closed)
            {
                await AwayFromCaller(() => WriteJsonAsync(SongPath(SessionId), draft, RecoveryJsonContext.Default.SongDto, cancellationToken)).ConfigureAwait(false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the song copy, after the editor closed.</summary>
    public async Task ClearSongDraftAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            TryDelete(SongPath(SessionId));
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Cantibeam closes normally: remove this session's copies and write no more.</summary>
    public void Close()
    {
        _gate.Wait();
        try
        {
            _closed = true;
            Discard(SessionId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Work left by sessions that ended without closing properly, newest first.</summary>
    public IReadOnlyList<RecoveredSession> FindLeftovers()
    {
        if (!Directory.Exists(_directory))
        {
            return [];
        }

        var ids = Directory.EnumerateFiles(_directory)
            .Select(Path.GetFileName)
            .OfType<string>()
            .Select(name => name.EndsWith(SongExtension, StringComparison.Ordinal) ? name[..^SongExtension.Length]
                : name.EndsWith(MetaExtension, StringComparison.Ordinal) ? name[..^MetaExtension.Length]
                : name.EndsWith(ScheduleExtension, StringComparison.Ordinal) ? name[..^ScheduleExtension.Length]
                : null)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Where(id => id != SessionId && !_isRunning(id));

        var sessions = new List<RecoveredSession>();
        foreach (var id in ids)
        {
            var meta = ReadJson(MetaPath(id), RecoveryJsonContext.Default.RecoveryMeta);
            var hasSchedule = meta is not null && File.Exists(SchedulePath(id));
            var song = ReadJson(SongPath(id), RecoveryJsonContext.Default.SongDto);
            if (!hasSchedule && song is null)
            {
                Discard(id); // Damaged or half-written leftovers are of no use.
                continue;
            }

            var savedAt = meta?.SavedAt ?? new DateTimeOffset(File.GetLastWriteTime(SongPath(id)));
            sessions.Add(new RecoveredSession(
                id,
                savedAt,
                meta?.FilePath is { Length: > 0 } path ? Path.GetFileNameWithoutExtension(path) : null,
                hasSchedule ? meta!.ItemCount : 0,
                hasSchedule,
                song is null ? null : song.Title ?? string.Empty,
                song?.ForSchedule == true));
        }

        return [.. sessions.OrderByDescending(s => s.SavedAt)];
    }

    /// <summary>The schedule as it was, marked as changed and still pointing at the file it came from.</summary>
    public async Task<Schedule?> LoadScheduleAsync(RecoveredSession session, string mediaDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!session.HasSchedule)
        {
            return null;
        }

        var meta = ReadJson(MetaPath(session.Id), RecoveryJsonContext.Default.RecoveryMeta);
        var schedule = await ScheduleFile.LoadAsync(SchedulePath(session.Id), mediaDirectory, cancellationToken).ConfigureAwait(false);
        schedule.FilePath = meta?.FilePath;
        schedule.IsModified = true;
        return schedule;
    }

    public Song? LoadSongDraft(RecoveredSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        return ReadJson(SongPath(session.Id), RecoveryJsonContext.Default.SongDto)?.ToSong();
    }

    /// <summary>Removes a session's copies.</summary>
    public void Discard(string sessionId)
    {
        foreach (var path in (string[])[SchedulePath(sessionId), SchedulePath(sessionId) + ".tmp", MetaPath(sessionId), MetaPath(sessionId) + ".tmp", SongPath(sessionId), SongPath(sessionId) + ".tmp"])
        {
            TryDelete(path);
        }
    }

    // A copy that cannot be removed (folder gone, file locked) is not worth an error.
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => _gate.Dispose();

    private static async Task WriteJsonAsync<T>(string path, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        await using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        {
            await JsonSerializer.SerializeAsync(stream, value, type, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, path, overwrite: true);
    }

    private static T? ReadJson<T>(string path, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type)
        where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), type) : null;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    // "<process id>-<start time>": a later process that happens to get the same id is not mistaken for it.
    private static string CurrentSessionId()
    {
        using var process = Process.GetCurrentProcess();
        return string.Create(CultureInfo.InvariantCulture, $"{process.Id}-{process.StartTime.ToUniversalTime():yyyyMMddHHmmss}");
    }

    private static bool IsProcessRunning(string sessionId)
    {
        var dash = sessionId.IndexOf('-', StringComparison.Ordinal);
        if (dash <= 0 || !int.TryParse(sessionId[..dash], NumberStyles.None, CultureInfo.InvariantCulture, out var pid))
        {
            return false;
        }

        try
        {
            using var process = Process.GetProcessById(pid);
            var started = process.StartTime.ToUniversalTime().ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture);
            return sessionId[(dash + 1)..] == started && !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // No such process.
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
            return true; // Cannot tell: leave it alone rather than take another user's work.
        }
    }
}

internal sealed record RecoveryMeta(DateTimeOffset SavedAt, string? FilePath, int ItemCount);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(RecoveryMeta))]
[JsonSerializable(typeof(SongDto))]
internal sealed partial class RecoveryJsonContext : JsonSerializerContext;
