using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Cantibeam.Core.Schedules;

/// <summary>
/// Everything Cantibeam needs to know about one kind of schedule item: what it is called, how it looks in
/// lists, which files make one, and how it is stored in a schedule file. A new kind of item is its class
/// and one entry in <see cref="ScheduleItemTypes.All"/>.
/// </summary>
public sealed class ScheduleItemType
{
    public required ScheduleItemKind Kind { get; init; }

    /// <summary>The name stored in schedule files ("song", "video"); never change it.</summary>
    public required string Id { get; init; }

    public required Type ItemClass { get; init; }

    /// <summary>The name shown to the user, translated.</summary>
    public required Func<string> DisplayName { get; init; }

    /// <summary>The icon resource in the user interface (Icons.axaml).</summary>
    public required string Icon { get; init; }

    /// <summary>A one-character sign for places without icons.</summary>
    public string Glyph { get; init; } = "≡";

    /// <summary>File extensions (".mp4") that make this kind of item when a file is added or dropped.</summary>
    public IReadOnlyList<string> Extensions { get; init; } = [];

    /// <summary>Makes an item for a file with one of <see cref="Extensions"/>.</summary>
    public Func<string, ScheduleItem>? FromFile { get; init; }

    /// <summary>Writes the item's own fields (type and theme are written for it). The function maps a media path to where it is stored.</summary>
    internal Action<ScheduleItem, JsonObject, Func<string, string>> Write { get; init; } = static (_, _, _) => { };

    /// <summary>Reads an item from its fields, or returns null when they do not make one.</summary>
    internal Func<JsonObject, Func<string, string>, ScheduleItem?> Read { get; init; } = static (_, _) => null;
}

/// <summary>The kinds of schedule items Cantibeam knows, in one place.</summary>
public static class ScheduleItemTypes
{
    public static IReadOnlyList<ScheduleItemType> All { get; } =
    [
        new()
        {
            Kind = ScheduleItemKind.Song, Id = "song", ItemClass = typeof(SongItem), DisplayName = () => CoreText.T("Song"), Icon = "Icon.Music", Glyph = "♫",
            Write = static (item, o, media) =>
            {
                var song = (SongItem)item;
                if (song.Files is [var sheet])
                {
                    o["sheet"] = media(sheet);
                }

                o["song"] = JsonSerializer.SerializeToNode(SongDto.From(song.Song), ScheduleJsonContext.Default.SongDto);
                Put(o, "translation", song.Translation);
                Put(o, "verses", song.Verses);
            },
            Read = static (o, media) => o["song"]?.Deserialize(ScheduleJsonContext.Default.SongDto) is { } song
                ? new SongItem(song.ToSong())
                {
                    Translation = Text(o, "translation"),
                    Verses = Text(o, "verses"),
                    SheetMusic = Text(o, "sheet") is { Length: > 0 } sheet ? media(sheet) : null,
                    ShowSheetMusic = Text(o, "sheet") is { Length: > 0 },
                }
                : null,
        },
        new()
        {
            Kind = ScheduleItemKind.BiblePassage, Id = "passage", ItemClass = typeof(BiblePassageItem), DisplayName = () => CoreText.T("Bible"), Icon = "Icon.Book", Glyph = "✝",
            Write = static (item, o, _) =>
            {
                var passage = (BiblePassageItem)item;
                o["reference"] = passage.Reference;
                o["bible"] = passage.BibleName;
                o["verses"] = JsonSerializer.SerializeToNode([.. passage.Verses], ScheduleJsonContext.Default.ListPassageVerse);
                if (passage.HasSecond)
                {
                    o["bible2"] = passage.SecondBibleName;
                    o["verses2"] = JsonSerializer.SerializeToNode([.. passage.SecondVerses], ScheduleJsonContext.Default.ListPassageVerse);
                }

                if (passage.More.Count > 0)
                {
                    o["moreBibles"] = new JsonArray([.. passage.More.Select(m => (JsonNode?)new JsonObject
                    {
                        ["bible"] = m.BibleName,
                        ["verses"] = JsonSerializer.SerializeToNode([.. m.Verses], ScheduleJsonContext.Default.ListPassageVerse),
                    })]);
                }

                if (passage.FetchedOn is { } fetched)
                {
                    o["fetched"] = fetched.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    o["copyright"] = passage.Copyright;
                }
            },
            Read = static (o, _) => Text(o, "reference") is { } reference
                ? new BiblePassageItem(reference, Text(o, "bible") ?? string.Empty, o["verses"]?.Deserialize(ScheduleJsonContext.Default.ListPassageVerse) ?? [])
                {
                    SecondBibleName = Text(o, "bible2") ?? string.Empty,
                    SecondVerses = Text(o, "bible2") is { Length: > 0 } ? o["verses2"]?.Deserialize(ScheduleJsonContext.Default.ListPassageVerse) ?? [] : [],
                    More = [.. (o["moreBibles"] as JsonArray ?? []).OfType<JsonObject>().Take(BiblePassageItem.MaxBibles - 2)
                        .Select(m => new PassageTranslation(Text(m, "bible") ?? string.Empty, m["verses"]?.Deserialize(ScheduleJsonContext.Default.ListPassageVerse) ?? []))
                        .Where(m => m.BibleName.Length > 0 && m.Verses.Count > 0)],
                    Copyright = Text(o, "copyright") ?? string.Empty,
                    FetchedOn = DateOnly.TryParseExact(Text(o, "fetched"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fetched) ? fetched : null,
                }
                : null,
        },
        new()
        {
            Kind = ScheduleItemKind.Image, Id = "image", ItemClass = typeof(ImageItem), DisplayName = () => CoreText.T("Picture"), Icon = "Icon.Image", Glyph = "▣",
            Extensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"],
            FromFile = static path => new ImageItem(path),
            Write = static (item, o, media) => WriteFile(o, media, ((ImageItem)item).Path, ((ImageItem)item).FileName, ((ImageItem)item).OwnName),
            Read = static (o, media) => Text(o, "path") is { } path ? new ImageItem(media(path)) { FileName = StoredName(Text(o, "name"), path), Name = Text(o, "title") ?? string.Empty } : null,
        },
        new()
        {
            Kind = ScheduleItemKind.ImageGroup, Id = "imagegroup", ItemClass = typeof(ImageGroupItem), DisplayName = () => CoreText.T("Pictures"), Icon = "Icon.Image", Glyph = "▣",
            Write = static (item, o, media) =>
            {
                var group = (ImageGroupItem)item;
                o["title"] = group.Title;
                o["paths"] = new JsonArray([.. group.Paths.Select(p => (JsonNode?)JsonValue.Create(media(p)))]);
                o["names"] = new JsonArray([.. group.FileNames.Select(n => (JsonNode?)JsonValue.Create(n))]);
                WriteTiming(o, group);
            },
            Read = static (o, media) =>
            {
                if (Texts(o, "paths") is not { Count: > 0 } paths)
                {
                    return null;
                }

                var names = Texts(o, "names");
                return new ImageGroupItem(Text(o, "title") ?? string.Empty, [.. paths.Select(media)])
                {
                    FileNames = names is not null && names.Count == paths.Count ? [.. names.Select((n, k) => StoredName(n, paths[k]))] : [.. paths.Select(p => StoredName(null, p))],
                    AdvanceSeconds = Number(o, "advanceSeconds"),
                    Loop = Flag(o, "loop"),
                };
            },
        },
        new()
        {
            Kind = ScheduleItemKind.Video, Id = "video", ItemClass = typeof(VideoItem), DisplayName = () => CoreText.T("Video"), Icon = "Icon.Video", Glyph = "▶",
            Extensions = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".mpg", ".mpeg"],
            FromFile = static path => new VideoItem(path),
            Write = static (item, o, media) => WriteFile(o, media, ((VideoItem)item).Path, ((VideoItem)item).FileName, ((VideoItem)item).OwnName),
            Read = static (o, media) => Text(o, "path") is { } path ? new VideoItem(media(path)) { FileName = StoredName(Text(o, "name"), path), Name = Text(o, "title") ?? string.Empty } : null,
        },
        new()
        {
            Kind = ScheduleItemKind.Audio, Id = "audio", ItemClass = typeof(AudioItem), DisplayName = () => CoreText.T("Audio"), Icon = "Icon.Audio",
            Extensions = [".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac", ".wma", ".opus"],
            FromFile = static path => new AudioItem(path),
            Write = static (item, o, media) => WriteFile(o, media, ((AudioItem)item).Path, ((AudioItem)item).FileName, ((AudioItem)item).OwnName),
            Read = static (o, media) => Text(o, "path") is { } path ? new AudioItem(media(path)) { FileName = StoredName(Text(o, "name"), path), Name = Text(o, "title") ?? string.Empty } : null,
        },
        new()
        {
            Kind = ScheduleItemKind.Presentation, Id = "presentation", ItemClass = typeof(PresentationItem), DisplayName = () => CoreText.T("Presentation"), Icon = "Icon.Presentation",
            Extensions = [".pdf", ".pptx", ".ppt", ".pps", ".ppsx", ".odp"],
            FromFile = static path => new PresentationItem(path),
            Write = static (item, o, media) =>
            {
                var presentation = (PresentationItem)item;
                WriteFile(o, media, presentation.Path, presentation.FileName, presentation.OwnName);
                Put(o, "slides", presentation.SlideNumbers);
                if (presentation.SlideNames.Count > 0)
                {
                    o["slideNames"] = new JsonObject(presentation.SlideNames.OrderBy(n => n.Key)
                        .Select(n => KeyValuePair.Create(n.Key.ToString(CultureInfo.InvariantCulture), (JsonNode?)JsonValue.Create(n.Value))));
                }

                WriteTiming(o, presentation);
            },
            Read = static (o, media) => Text(o, "path") is { } path
                ? new PresentationItem(media(path)) { FileName = StoredName(Text(o, "name"), path), Name = Text(o, "title") ?? string.Empty, SlideNumbers = Text(o, "slides"), SlideNames = SlideNames(o), AdvanceSeconds = Number(o, "advanceSeconds"), Loop = Flag(o, "loop") }
                : null,
        },
        new()
        {
            Kind = ScheduleItemKind.Text, Id = "text", ItemClass = typeof(TextItem), DisplayName = () => CoreText.T("Announcement"), Icon = "Icon.Announcement",
            Write = static (item, o, media) =>
            {
                var text = (TextItem)item;
                o["title"] = text.Title;
                o["text"] = text.Text;
                if (text.BackgroundPath is { Length: > 0 } background)
                {
                    o["background"] = media(background);
                    o["backgroundName"] = text.BackgroundName ?? Path.GetFileName(background);
                }

                if (!string.IsNullOrWhiteSpace(text.Heading))
                {
                    o["heading"] = text.Heading;
                }

                if (!string.IsNullOrWhiteSpace(text.Link))
                {
                    o["link"] = text.Link;
                }

                WriteTiming(o, text);
            },
            Read = static (o, media) => new TextItem(Text(o, "title") ?? string.Empty, Text(o, "text") ?? string.Empty)
            {
                BackgroundPath = Text(o, "background") is { Length: > 0 } background ? media(background) : null,
                BackgroundName = Text(o, "background") is { Length: > 0 } stored ? StoredName(Text(o, "backgroundName"), stored) : null,
                Heading = Text(o, "heading"),
                Link = Text(o, "link"),
                AdvanceSeconds = Number(o, "advanceSeconds"),
                Loop = Flag(o, "loop"),
            },
        },
        new()
        {
            Kind = ScheduleItemKind.Countdown, Id = "countdown", ItemClass = typeof(CountdownItem), DisplayName = () => CoreText.T("Countdown"), Icon = "Icon.Timer",
            Write = static (item, o, _) =>
            {
                var countdown = (CountdownItem)item;
                o["title"] = countdown.Title;
                if (countdown.Spec.Duration is { } duration)
                {
                    o["seconds"] = duration.TotalSeconds;
                }

                Put(o, "until", countdown.Spec.Until?.ToString("HH:mm", CultureInfo.InvariantCulture));
                o["text"] = countdown.Spec.Text;
                o["finishedText"] = countdown.Spec.FinishedText;
            },
            Read = static (o, _) => new CountdownItem(Text(o, "title") ?? string.Empty, new CountdownSpec
            {
                Duration = o["seconds"] is JsonValue v && v.TryGetValue<double>(out var seconds) && seconds is > 0 and < 86400 ? TimeSpan.FromSeconds(seconds) : null,
                Until = TimeOnly.TryParseExact(Text(o, "until"), "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var until) ? until : null,
                Text = Text(o, "text") ?? string.Empty,
                FinishedText = Text(o, "finishedText") ?? string.Empty,
            }),
        },
        new()
        {
            Kind = ScheduleItemKind.Overview, Id = "overview", ItemClass = typeof(OverviewItem), DisplayName = () => CoreText.T("Order of service"), Icon = "Icon.Schedule", Glyph = "☰",
            Write = static (item, o, _) =>
            {
                o["title"] = item.Title;
                if (item is OverviewItem { IsHymnBoard: true })
                {
                    o["hymnBoard"] = true;
                }
            },
            Read = static (o, _) => new OverviewItem(Text(o, "title") ?? string.Empty) { IsHymnBoard = Flag(o, "hymnBoard") },
        },
        new()
        {
            Kind = ScheduleItemKind.Web, Id = "web", ItemClass = typeof(WebItem), DisplayName = () => CoreText.T("Web page or stream"), Icon = "Icon.Web", Glyph = "◎",
            Write = static (item, o, _) =>
            {
                o["title"] = item.Title;
                o["address"] = ((WebItem)item).Address;
            },
            Read = static (o, _) => WebItem.Clean(Text(o, "address")) is { } address ? new WebItem(Text(o, "title") ?? address, address) : null,
        },
        new()
        {
            Kind = ScheduleItemKind.Design, Id = "design", ItemClass = typeof(DesignItem), DisplayName = () => CoreText.T("Own slides"), Icon = "Icon.Palette", Glyph = "◩",
            Write = static (item, o, media) =>
            {
                var design = (DesignItem)item;
                o["title"] = design.Title;
                o["pages"] = DesignItem.Save(design.Pages, media);
                WriteTiming(o, design);
            },
            Read = static (o, media) => DesignItem.Load(o["pages"] as JsonArray, media) is { Count: > 0 } pages
                ? new DesignItem(Text(o, "title") ?? string.Empty, pages) { AdvanceSeconds = Number(o, "advanceSeconds"), Loop = Flag(o, "loop") }
                : null,
        },
    ];

    private static readonly Dictionary<ScheduleItemKind, ScheduleItemType> ByKind = All.ToDictionary(t => t.Kind);
    private static readonly Dictionary<string, ScheduleItemType> ById = All.ToDictionary(t => t.Id, StringComparer.Ordinal);

    public static ScheduleItemType Of(ScheduleItemKind kind) => ByKind[kind];

    /// <summary>The kind of item a file makes, from its extension; null for other files.</summary>
    public static ScheduleItemType? ForFile(string path)
    {
        var extension = Path.GetExtension(path);
        return All.FirstOrDefault(t => t.FromFile is not null && t.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>A new item for a picture, video, music file or presentation; null for other files.</summary>
    public static ScheduleItem? ItemForFile(string path) => ForFile(path)?.FromFile?.Invoke(path);

    /// <summary>Stores how the slides move on by themselves; nothing when they wait for Next.</summary>
    private static void WriteTiming(JsonObject o, TimedItem item)
    {
        if (item.AdvanceSeconds > 0)
        {
            o["advanceSeconds"] = item.AdvanceSeconds;
        }

        if (item.Loop)
        {
            o["loop"] = true;
        }
    }

    /// <summary>The most actions one item can have.</summary>
    public const int MaxActions = 20;

    /// <summary>A new item like <paramref name="item"/>, with the same files.</summary>
    public static ScheduleItem? Copy(ScheduleItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return Load(Save(item, path => path), path => path);
    }

    /// <summary>The item as stored in a schedule file.</summary>
    internal static JsonObject Save(ScheduleItem item, Func<string, string> media)
    {
        var type = Of(item.Kind);
        if (!type.ItemClass.IsInstanceOfType(item))
        {
            throw new NotSupportedException(item.GetType().Name);
        }

        var stored = new JsonObject { ["type"] = type.Id };
        Put(stored, "theme", item.ThemeName);
        if (item.Actions.Count > 0)
        {
            stored["actions"] = new JsonArray([.. item.Actions.Select(a => (JsonNode?)JsonValue.Create(a.ToString()))]);
        }

        if (item.ContinueWhenDone)
        {
            stored["continue"] = true;
        }

        type.Write(item, stored, media);
        return stored;
    }

    /// <summary>The item stored in a schedule file; null for a kind this Cantibeam does not know or fields that make no item.</summary>
    internal static ScheduleItem? Load(JsonObject stored, Func<string, string> media)
    {
        if (Text(stored, "type") is not { } id || !ById.TryGetValue(id, out var type))
        {
            return null;
        }

        var item = type.Read(stored, media);
        if (item is not null)
        {
            item.ThemeName = Text(stored, "theme");
            item.ContinueWhenDone = Flag(stored, "continue");
            item.Actions = [.. (Texts(stored, "actions") ?? []).Take(MaxActions).Select(Settings.StreamDeckKey.Parse)
                .Where(a => Settings.StreamDeckLayout.ItemActions.Contains(a.Action))];
        }

        return item;
    }

    // The file under the name it had, and the name the user gave the item, if any.
    private static void WriteFile(JsonObject o, Func<string, string> media, string path, string name, string? ownName)
    {
        o["path"] = media(path);
        o["name"] = name;
        Put(o, "title", ownName);
    }

    // The names of a presentation's slides, stored by slide number; anything else in there is left out.
    private static Dictionary<int, string> SlideNames(JsonObject o)
    {
        var names = new Dictionary<int, string>();
        if (o["slideNames"] is JsonObject stored)
        {
            foreach (var (key, value) in stored)
            {
                if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var slide) && value is JsonValue v && v.TryGetValue<string>(out var name))
                {
                    names[slide] = name;
                }
            }
        }

        return names;
    }

    // The stored name, kept to a bare file name; older files have none, so the media file's own name is used.
    private static string StoredName(string? stored, string path) =>
        Path.GetFileName(stored?.Trim()) is { Length: > 0 } name ? name : Path.GetFileName(path);

    private static void Put(JsonObject o, string name, string? value)
    {
        if (value is not null)
        {
            o[name] = value;
        }
    }

    // A whole number from a file that may have been edited by hand: anything else counts as 0.
    private static int Number(JsonObject o, string name) =>
        o[name] is not JsonValue v ? 0
        : v.TryGetValue<int>(out var whole) ? whole
        : v.TryGetValue<double>(out var number) && double.IsFinite(number) ? (int)Math.Clamp(number, int.MinValue, int.MaxValue)
        : 0;

    private static bool Flag(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<bool>(out var flag) && flag;

    private static string? Text(JsonObject o, string name) => o[name] is JsonValue v && v.TryGetValue<string>(out var text) ? text : null;

    private static List<string>? Texts(JsonObject o, string name) =>
        o[name] is JsonArray array ? [.. array.Select(n => n is JsonValue v && v.TryGetValue<string>(out var text) ? text : string.Empty)] : null;
}
