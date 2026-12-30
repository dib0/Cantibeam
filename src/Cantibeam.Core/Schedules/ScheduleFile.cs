using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cantibeam.Core.Security;
using Cantibeam.Core.Songs;

namespace Cantibeam.Core.Schedules;

/// <summary>
/// Cantibeam schedule files (*.cbschedule): a zip with schedule.json and, optionally, the media
/// the schedule uses under media/. Embedded media is extracted to a private folder with
/// content-hash names, never to a path chosen by the archive.
/// </summary>
public static class ScheduleFile
{
    public const string Extension = ".cbschedule";
    private const string ManifestName = "schedule.json";
    private const int FormatVersion = 1;

    public static async Task SaveAsync(Schedule schedule, string path, bool embedMedia, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var temp = path + ".tmp";
        var mediaMap = new Dictionary<string, string>(StringComparer.Ordinal);
        await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        await using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false))
        {
            if (embedMedia)
            {
                foreach (var media in schedule.Items.SelectMany(i => i.Files).Distinct(StringComparer.Ordinal))
                {
                    if (!File.Exists(media))
                    {
                        continue;
                    }

                    var entryName = $"media/{Guid.NewGuid():N}{Path.GetExtension(media)}";
                    var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
                    await using var input = new FileStream(media, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
                    await using var output = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                    await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                    mediaMap[media] = entryName;
                }
            }

            var manifest = new ScheduleDto(FormatVersion, [.. schedule.Items.Select(i => ScheduleItemTypes.Save(i, p => mediaMap.TryGetValue(p, out var entry) ? entry : p))]);
            var manifestEntry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
            await using (var stream = await manifestEntry.OpenAsync(cancellationToken).ConfigureAwait(false))
            {
                await JsonSerializer.SerializeAsync(stream, manifest, ScheduleJsonContext.Default.ScheduleDto, cancellationToken).ConfigureAwait(false);
            }
        }

        File.Move(temp, path, overwrite: true);
        schedule.FilePath = path;
        schedule.IsModified = false;
    }

    /// <summary>
    /// Writes a schedule file to a stream, embedding each media file the schedule names through
    /// <paramref name="openMedia"/> (which returns null for a file that is not there; the item then keeps its
    /// path). Used by the portal, whose media are not plain files.
    /// </summary>
    public static async Task WritePackageAsync(Schedule schedule, Stream output, Func<string, CancellationToken, Task<Stream?>> openMedia, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(openMedia);
        var mediaMap = new Dictionary<string, string>(StringComparer.Ordinal);
        await using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var media in schedule.Items.SelectMany(i => i.Files).Distinct(StringComparer.Ordinal))
        {
            await using var input = await openMedia(media, cancellationToken).ConfigureAwait(false);
            if (input is null)
            {
                continue;
            }

            var entryName = $"media/{Guid.NewGuid():N}{SanitiseExtension(Path.GetExtension(media))}";
            var entry = zip.CreateEntry(entryName, CompressionLevel.NoCompression);
            await using var target = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            await input.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
            mediaMap[media] = entryName;
        }

        var manifest = new ScheduleDto(FormatVersion, [.. schedule.Items.Select(i => ScheduleItemTypes.Save(i, p => mediaMap.TryGetValue(p, out var entry) ? entry : p))]);
        var manifestEntry = zip.CreateEntry(ManifestName, CompressionLevel.Optimal);
        await using var stream = await manifestEntry.OpenAsync(cancellationToken).ConfigureAwait(false);
        await JsonSerializer.SerializeAsync(stream, manifest, ScheduleJsonContext.Default.ScheduleDto, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The items of a schedule as JSON, in the form schedule files store them, with each media path mapped by
    /// <paramref name="media"/>. The portal keeps its schedules this way.
    /// </summary>
    public static string ItemsToJson(IEnumerable<ScheduleItem> items, Func<string, string> media)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(media);
        var manifest = new ScheduleDto(FormatVersion, [.. items.Select(i => ScheduleItemTypes.Save(i, media))]);
        return JsonSerializer.Serialize(manifest, ScheduleJsonContext.Default.ScheduleDto);
    }

    /// <summary>
    /// Reads items written by <see cref="ItemsToJson"/>; items of an unknown kind are skipped. Throws
    /// <see cref="InvalidDataException"/> for text that is not such JSON.
    /// </summary>
    public static IReadOnlyList<ScheduleItem> ItemsFromJson(string json, Func<string, string> media)
    {
        ArgumentNullException.ThrowIfNull(json);
        ArgumentNullException.ThrowIfNull(media);
        ScheduleDto? manifest;
        try
        {
            manifest = JsonSerializer.Deserialize(json, ScheduleJsonContext.Default.ScheduleDto);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Not a Cantibeam schedule.", ex);
        }

        if (manifest?.Items is null)
        {
            throw new InvalidDataException("Not a Cantibeam schedule.");
        }

        if (manifest.Version > FormatVersion)
        {
            throw new InvalidDataException($"Schedule was saved by a newer Cantibeam (format {manifest.Version}).");
        }

        return [.. manifest.Items.Select(o => o is null ? null : ScheduleItemTypes.Load(o, media)).OfType<ScheduleItem>()];
    }

    /// <summary>
    /// Writes a copy for crash recovery: media stay where they are and the schedule's file path and
    /// modified state are left alone. The items are read before this returns, on the caller's thread,
    /// so the schedule may change while the copy is written.
    /// </summary>
    public static Task WriteRecoveryCopyAsync(Schedule schedule, string path, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        return WriteManifestAsync(ToManifest(schedule), path, cancellationToken);
    }

    /// <summary>The schedule as stored, with media left where they are.</summary>
    internal static ScheduleDto ToManifest(Schedule schedule)
    {
        return new ScheduleDto(FormatVersion, [.. schedule.Items.Select(i => ScheduleItemTypes.Save(i, p => p))]);
    }

    internal static async Task WriteManifestAsync(ScheduleDto manifest, string path, CancellationToken cancellationToken)
    {
        var temp = path + ".tmp";
        await using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
        await using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: false))
        {
            var entry = zip.CreateEntry(ManifestName, CompressionLevel.Fastest);
            await using var stream = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
            await JsonSerializer.SerializeAsync(stream, manifest, ScheduleJsonContext.Default.ScheduleDto, cancellationToken).ConfigureAwait(false);
        }

        File.Move(temp, path, overwrite: true);
    }

    /// <param name="mediaDirectory">Where embedded media is extracted. Files are named by content hash.</param>
    public static Task<Schedule> LoadAsync(string path, string mediaDirectory, CancellationToken cancellationToken = default) =>
        LoadAsync(path, mediaDirectory, ArchiveLimits.Default, cancellationToken);

    public static async Task<Schedule> LoadAsync(string path, string mediaDirectory, ArchiveLimits limits, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(limits);
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var zip = await ZipArchive.CreateAsync(file, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: null, cancellationToken).ConfigureAwait(false);
        if (zip.Entries.Count > limits.MaxEntries)
        {
            throw new InvalidDataException("Schedule file has too many entries.");
        }

        var manifestEntry = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("Not a Cantibeam schedule: schedule.json is missing.");
        SafeArchive.ValidateEntry(manifestEntry, limits with { MaxEntryBytes = 64 * 1024 * 1024 });
        ScheduleDto manifest;
        await using (var stream = await manifestEntry.OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            manifest = await JsonSerializer.DeserializeAsync(stream, ScheduleJsonContext.Default.ScheduleDto, cancellationToken).ConfigureAwait(false)
                       ?? throw new InvalidDataException("Schedule file is empty.");
        }

        if (manifest.Version > FormatVersion)
        {
            throw new InvalidDataException($"Schedule was saved by a newer Cantibeam (format {manifest.Version}).");
        }

        var media = zip.Entries.Where(e => e.FullName.StartsWith("media/", StringComparison.Ordinal) && e.Length > 0).ToList();
        SafeArchive.EnsureRoomFor(media, mediaDirectory, limits);
        var extracted = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var entry in media)
        {
            extracted[entry.FullName] = await ExtractMediaAsync(entry, mediaDirectory, limits, cancellationToken).ConfigureAwait(false);
        }

        var schedule = new Schedule { FilePath = path };
        // A manifest without an items list is as unusable as an empty file.
        foreach (var stored in manifest.Items ?? throw new InvalidDataException("Schedule file is empty."))
        {
            var item = stored is null ? null : ScheduleItemTypes.Load(stored, p => extracted.TryGetValue(p, out var local) ? local : p);
            if (item is not null)
            {
                schedule.Items.Add(item);
            }
        }

        return schedule;
    }

    /// <summary>Extracts media under a content-hash name, so identical files are stored once.</summary>
    public static async Task<string> ExtractMediaAsync(ZipArchiveEntry entry, string mediaDirectory, ArchiveLimits limits, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(mediaDirectory);
        var extension = SanitiseExtension(Path.GetExtension(entry.Name));
        var staging = Path.Combine(mediaDirectory, $"{Guid.NewGuid():N}.staging");
        await SafeArchive.ExtractEntryAsync(entry, staging, limits, cancellationToken).ConfigureAwait(false);
        string hash;
        await using (var stream = new FileStream(staging, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
        {
            hash = Convert.ToHexStringLower(await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false));
        }

        var final = Path.Combine(mediaDirectory, hash + extension);
        if (File.Exists(final))
        {
            File.Delete(staging);
        }
        else
        {
            File.Move(staging, final);
        }

        return final;
    }

    /// <summary>A safe lower-case file extension (".mp4") for stored media, or ".bin" for anything unusual.</summary>
    public static string SanitiseExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension) || extension.Length > 10)
        {
            return ".bin";
        }

        return extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension.ToLowerInvariant() : ".bin";
    }
}

internal sealed record ScheduleDto(int Version, List<System.Text.Json.Nodes.JsonObject?>? Items);

// SyncId links the copy to the library song it came from (absent in older files, and for songs never synced).
internal sealed record SongDto(
    long Id, string Title, string Author, string Lyrics, string Ccli, string Copyright, string Year,
    string Publisher, string Key, string Capo, string Notes, string Sequence, string? ThemeName,
    Dictionary<string, string>? Translations, Guid? SyncId = null)
{
    // Song book and number; absent in older files and for songs without them.
    public string? SongBook { get; init; }

    public string? SongNumber { get; init; }

    // Links to listen or practise; absent in older files and for songs without them.
    public string? Links { get; init; }

    /// <summary>Only in a recovery draft: true when the song was being edited for the schedule, not in the library.</summary>
    public bool? ForSchedule { get; init; }

    public static SongDto From(Song s) => new(s.Id, s.Title, s.Author, s.Lyrics, s.Ccli, s.Copyright, s.Year,
        s.Publisher, s.Key, s.Capo, s.Notes, s.Sequence, s.ThemeName, s.Translations, s.SyncId == Guid.Empty ? null : s.SyncId)
    {
        SongBook = s.SongBook.Length == 0 ? null : s.SongBook,
        SongNumber = s.SongNumber.Length == 0 ? null : s.SongNumber,
        Links = s.Links.Length == 0 ? null : s.Links,
    };

    public Song ToSong() => new()
    {
        Id = Id, Title = Title ?? string.Empty, Author = Author ?? string.Empty, Lyrics = Lyrics ?? string.Empty,
        Ccli = Ccli ?? string.Empty, Copyright = Copyright ?? string.Empty, Year = Year ?? string.Empty,
        Publisher = Publisher ?? string.Empty, Key = Key ?? string.Empty, Capo = Capo ?? string.Empty,
        Notes = Notes ?? string.Empty, Sequence = Sequence ?? string.Empty, ThemeName = ThemeName,
        Translations = Translations is null ? new(StringComparer.Ordinal) : new(Translations, StringComparer.Ordinal),
        SyncId = SyncId ?? Guid.Empty,
        SongBook = SongBook ?? string.Empty, SongNumber = SongNumber ?? string.Empty, Links = SongLinks.Clean(Links),
    };
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScheduleDto))]
[JsonSerializable(typeof(SongDto))]
[JsonSerializable(typeof(List<PassageVerse>))]
internal sealed partial class ScheduleJsonContext : JsonSerializerContext;
