using System.IO.Compression;
using System.Xml.Linq;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Security;
using Cantibeam.Core.Songs;
using Cantibeam.Core.Themes;

namespace Cantibeam.Import.Quelea;

/// <summary>
/// Reads Quelea schedule files (*.qsch: a zip with schedule.xml and optional resources/).
/// Unlike Quelea, embedded resources are extracted only into Cantibeam's media folder under
/// generated names; paths inside the archive are used solely to match references.
/// </summary>
public static class QueleaScheduleReader
{
    public static async Task<(Schedule Schedule, IReadOnlyList<string> Warnings)> ReadAsync(string path, string mediaDirectory, CancellationToken cancellationToken = default)
    {
        var limits = ArchiveLimits.Default;
        var warnings = new List<string>();
        await using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);
        await using var zip = await ZipArchive.CreateAsync(file, ZipArchiveMode.Read, leaveOpen: false, entryNameEncoding: System.Text.Encoding.UTF8, cancellationToken).ConfigureAwait(false);
        if (zip.Entries.Count > limits.MaxEntries)
        {
            throw new InvalidDataException("Schedule has too many entries.");
        }

        var scheduleEntry = zip.GetEntry("schedule.xml") ?? throw new InvalidDataException("Not a Quelea schedule: schedule.xml is missing.");
        SafeArchive.ValidateEntry(scheduleEntry, limits with { MaxEntryBytes = 64 * 1024 * 1024 });

        // Resources are stored as resources/<original absolute path>; map that path to the extracted copy.
        var resources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var resourceEntries = zip.Entries.Where(e => e.FullName.StartsWith("resources/", StringComparison.Ordinal) && e.Length > 0).ToList();
        SafeArchive.EnsureRoomFor(resourceEntries, mediaDirectory, limits);
        foreach (var entry in resourceEntries)
        {
            try
            {
                var local = await ScheduleFile.ExtractMediaAsync(entry, mediaDirectory, limits, cancellationToken).ConfigureAwait(false);
                var original = entry.FullName["resources/".Length..];
                resources[Normalise(original)] = local;
                resources[Normalise(Path.GetFileName(original))] = local;
            }
            catch (InvalidDataException ex)
            {
                warnings.Add(ex.Message);
            }
        }

        XDocument doc;
        await using (var stream = await scheduleEntry.OpenAsync(cancellationToken).ConfigureAwait(false))
        {
            doc = await SafeXml.LoadAsync(stream, cancellationToken).ConfigureAwait(false);
        }

        var schedule = new Schedule();
        foreach (var element in doc.Root?.Elements() ?? [])
        {
            try
            {
                ScheduleItem? item = element.Name.LocalName.ToLowerInvariant() switch
                {
                    "song" => ReadSong(element, resources),
                    "passage" => ReadPassage(element),
                    "fileimage" => new ImageItem(Resolve(element.Value.Trim(), resources)),
                    "filevideo" => new VideoItem(Resolve(element.Value.Trim(), resources)),
                    "fileimagegroup" => ReadImageGroup(element, resources),
                    _ => null,
                };
                if (item is null)
                {
                    warnings.Add($"Skipped unsupported schedule item <{element.Name.LocalName}>.");
                }
                else
                {
                    schedule.Items.Add(item);
                }
            }
            catch (FormatException ex)
            {
                warnings.Add($"Skipped a damaged <{element.Name.LocalName}> item: {ex.Message}");
            }
        }

        schedule.IsModified = true;
        return (schedule, warnings);
    }

    private static SongItem ReadSong(XElement e, Dictionary<string, string> resources)
    {
        var song = QueleaSongXml.Parse(e);
        var themeString = e.Element("lyrics")?.Elements("section").Select(s => s.Element("theme")?.Value).FirstOrDefault(t => t is not null);
        var item = new SongItem(song) { Translation = e.Element("translation")?.Element("name")?.Value };
        if (!string.IsNullOrWhiteSpace(themeString))
        {
            var theme = QueleaThemeFormat.Parse(themeString, p => Resolve(p, resources));
            item.ThemeName = theme.Name;
        }

        return item;
    }

    private static BiblePassageItem? ReadPassage(XElement e)
    {
        var summary = (string?)e.Attribute("summary") ?? string.Empty;
        var bible = (string?)e.Attribute("bible") ?? string.Empty;
        var verses = e.Elements("vers")
            .Select(v => new PassageVerse(
                int.TryParse((string?)v.Attribute("cnumber"), out var c) ? c : 0,
                int.TryParse((string?)v.Attribute("vnumber"), out var n) ? n : 0,
                v.Value.Trim()))
            .Where(v => v.Text.Length > 0)
            .ToArray();
        return verses.Length == 0 ? null : new BiblePassageItem(summary.Trim(), bible.Trim(), verses);
    }

    /// <summary>Quelea image group: a title and the files separated by semicolons.</summary>
    private static ImageGroupItem? ReadImageGroup(XElement element, Dictionary<string, string> resources)
    {
        var files = (element.Element("files")?.Value ?? string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(f => Resolve(f, resources))
            .ToList();
        return files.Count == 0 ? null : new ImageGroupItem(element.Element("title")?.Value.Trim() is { Length: > 0 } title ? title : ImageGroupItem.TitleFor(files), files);
    }

    private static string Resolve(string path, Dictionary<string, string> resources)
    {
        if (resources.TryGetValue(Normalise(path), out var local))
        {
            return local;
        }

        var stripped = path.Replace('\\', '/').TrimStart('/');
        return resources.TryGetValue(Normalise(stripped), out local) ? local
            : resources.TryGetValue(Normalise(Path.GetFileName(stripped)), out local) ? local
            : path;
    }

    private static string Normalise(string path) => path.Replace('\\', '/').TrimStart('/');

    private static string Text(XElement e, string name) => e.Element(name)?.Value ?? string.Empty;
}
