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
                foreach (var media in schedule.Items.SelectMany(MediaPaths).Distinct(StringComparer.Ordinal))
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

            var manifest = new ScheduleDto(FormatVersion, [.. schedule.Items.Select(i => ToDto(i, mediaMap))]);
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
        var noMedia = new Dictionary<string, string>(StringComparer.Ordinal);
        return new ScheduleDto(FormatVersion, [.. schedule.Items.Select(i => ToDto(i, noMedia))]);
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
        foreach (var dto in manifest.Items ?? throw new InvalidDataException("Schedule file is empty."))
        {
            var item = FromDto(dto, extracted);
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

    internal static string SanitiseExtension(string? extension)
    {
        if (string.IsNullOrEmpty(extension) || extension.Length > 10)
        {
            return ".bin";
        }

        return extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension.ToLowerInvariant() : ".bin";
    }

    private static IEnumerable<string> MediaPaths(ScheduleItem item) => item switch
    {
        ImageItem image => [image.Path],
        ImageGroupItem group => group.Paths,
        VideoItem video => [video.Path],
        AudioItem audio => [audio.Path],
        PresentationItem presentation => [presentation.Path],
        _ => [],
    };

    private static ScheduleItemDto ToDto(ScheduleItem item, Dictionary<string, string> mediaMap)
    {
        string Media(string p) => mediaMap.TryGetValue(p, out var entry) ? entry : p;
        return item switch
        {
            SongItem song => new SongItemDto(song.ThemeName, SongDto.From(song.Song), song.Translation),
            BiblePassageItem passage => new PassageItemDto(passage.ThemeName, passage.Reference, passage.BibleName, [.. passage.Verses]),
            ImageItem image => new ImageItemDto(image.ThemeName, Media(image.Path), image.FileName),
            ImageGroupItem group => new ImageGroupItemDto(group.ThemeName, group.Title, [.. group.Paths.Select(Media)], [.. group.FileNames]),
            VideoItem video => new VideoItemDto(video.ThemeName, Media(video.Path), video.FileName),
            AudioItem audio => new AudioItemDto(audio.ThemeName, Media(audio.Path), audio.FileName),
            PresentationItem presentation => new PresentationItemDto(presentation.ThemeName, Media(presentation.Path), presentation.FileName),
            TextItem text => new TextItemDto(text.ThemeName, text.Title, text.Text),
            CountdownItem countdown => new CountdownItemDto(countdown.ThemeName, countdown.Title, countdown.Spec.Duration?.TotalSeconds,
                countdown.Spec.Until?.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), countdown.Spec.Text, countdown.Spec.FinishedText),
            _ => throw new NotSupportedException(item.GetType().Name),
        };
    }

    private static ScheduleItem? FromDto(ScheduleItemDto dto, Dictionary<string, string> extracted)
    {
        string Media(string p) => extracted.TryGetValue(p, out var local) ? local : p;

        // The stored name, kept to a bare file name; older files have none, so the media file's own name is used.
        static string Name(string? stored, string path) =>
            System.IO.Path.GetFileName(stored?.Trim()) is { Length: > 0 } name ? name : System.IO.Path.GetFileName(path);
        ScheduleItem? item = dto switch
        {
            SongItemDto s when s.Song is not null => new SongItem(s.Song.ToSong()) { Translation = s.Translation },
            PassageItemDto p => new BiblePassageItem(p.Reference, p.Bible, p.Verses ?? []),
            ImageItemDto i => new ImageItem(Media(i.Path)) { FileName = Name(i.Name, i.Path) },
            ImageGroupItemDto g when g.Paths is { Count: > 0 } => new ImageGroupItem(g.Title ?? string.Empty, [.. g.Paths.Select(Media)])
            {
                FileNames = g.Names is { } names && names.Count == g.Paths.Count ? [.. names.Select((n, k) => Name(n, g.Paths[k]))] : [.. g.Paths.Select(p => Name(null, p))],
            },
            VideoItemDto v => new VideoItem(Media(v.Path)) { FileName = Name(v.Name, v.Path) },
            AudioItemDto a => new AudioItem(Media(a.Path)) { FileName = Name(a.Name, a.Path) },
            PresentationItemDto p => new PresentationItem(Media(p.Path)) { FileName = Name(p.Name, p.Path) },
            TextItemDto t => new TextItem(t.Title, t.Text),
            CountdownItemDto c => new CountdownItem(c.Title, new CountdownSpec
            {
                Duration = c.Seconds is > 0 and < 86400 ? TimeSpan.FromSeconds(c.Seconds.Value) : null,
                Until = TimeOnly.TryParseExact(c.Until, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var until) ? until : null,
                Text = c.Text ?? string.Empty,
                FinishedText = c.FinishedText ?? string.Empty,
            }),
            _ => null,
        };
        if (item is not null)
        {
            item.ThemeName = dto.Theme;
        }

        return item;
    }
}

internal sealed record ScheduleDto(int Version, List<ScheduleItemDto> Items);

[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(SongItemDto), "song")]
[JsonDerivedType(typeof(PassageItemDto), "passage")]
[JsonDerivedType(typeof(ImageItemDto), "image")]
[JsonDerivedType(typeof(ImageGroupItemDto), "imagegroup")]
[JsonDerivedType(typeof(VideoItemDto), "video")]
[JsonDerivedType(typeof(AudioItemDto), "audio")]
[JsonDerivedType(typeof(PresentationItemDto), "presentation")]
[JsonDerivedType(typeof(TextItemDto), "text")]
[JsonDerivedType(typeof(CountdownItemDto), "countdown")]
internal abstract record ScheduleItemDto(string? Theme);

internal sealed record SongItemDto(string? Theme, SongDto? Song, string? Translation) : ScheduleItemDto(Theme);

internal sealed record PassageItemDto(string? Theme, string Reference, string Bible, List<PassageVerse>? Verses) : ScheduleItemDto(Theme);

internal sealed record ImageItemDto(string? Theme, string Path, string? Name = null) : ScheduleItemDto(Theme);

internal sealed record ImageGroupItemDto(string? Theme, string? Title, List<string>? Paths, List<string>? Names = null) : ScheduleItemDto(Theme);

internal sealed record VideoItemDto(string? Theme, string Path, string? Name = null) : ScheduleItemDto(Theme);

internal sealed record AudioItemDto(string? Theme, string Path, string? Name = null) : ScheduleItemDto(Theme);

internal sealed record PresentationItemDto(string? Theme, string Path, string? Name = null) : ScheduleItemDto(Theme);

internal sealed record TextItemDto(string? Theme, string Title, string Text) : ScheduleItemDto(Theme);

internal sealed record CountdownItemDto(string? Theme, string Title, double? Seconds, string? Until, string? Text, string? FinishedText) : ScheduleItemDto(Theme);

internal sealed record SongDto(
    long Id, string Title, string Author, string Lyrics, string Ccli, string Copyright, string Year,
    string Publisher, string Key, string Capo, string Notes, string Sequence, string? ThemeName,
    Dictionary<string, string>? Translations)
{
    public static SongDto From(Song s) => new(s.Id, s.Title, s.Author, s.Lyrics, s.Ccli, s.Copyright, s.Year,
        s.Publisher, s.Key, s.Capo, s.Notes, s.Sequence, s.ThemeName, s.Translations);

    public Song ToSong() => new()
    {
        Id = Id, Title = Title ?? string.Empty, Author = Author ?? string.Empty, Lyrics = Lyrics ?? string.Empty,
        Ccli = Ccli ?? string.Empty, Copyright = Copyright ?? string.Empty, Year = Year ?? string.Empty,
        Publisher = Publisher ?? string.Empty, Key = Key ?? string.Empty, Capo = Capo ?? string.Empty,
        Notes = Notes ?? string.Empty, Sequence = Sequence ?? string.Empty, ThemeName = ThemeName,
        Translations = Translations is null ? new(StringComparer.Ordinal) : new(Translations, StringComparer.Ordinal),
    };
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(ScheduleDto))]
internal sealed partial class ScheduleJsonContext : JsonSerializerContext;
