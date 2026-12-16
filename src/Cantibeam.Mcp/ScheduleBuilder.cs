using System.ComponentModel;
using System.Globalization;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Storage;
using Cantibeam.Core.Themes;

namespace Cantibeam.Mcp;

/// <summary>One item of a schedule to create; which fields count depends on <see cref="Type"/>.</summary>
public sealed record ScheduleItemSpec
{
    [Description("song, bible, text, countdown, overview (the order of service: the titles of the other items), image, images, video, audio or presentation.")]
    public string Type { get; init; } = string.Empty;

    [Description("For song: the id from search_songs or add_song.")]
    public long? SongId { get; init; }

    [Description("For song: optional name of a translation of the song to show under the lyrics (get_song lists them).")]
    public string? Translation { get; init; }

    [Description("For song: optional verses to sing, such as '1, 3, 5' or '1-3', when the order of service names them ('Psalm 42: 1 en 3'). Leave empty for the whole song.")]
    public string? Verses { get; init; }

    [Description("For bible: the reference, such as 'John 3:16-18', 'Psalm 23' or 'Romans 8:28-9:5'.")]
    public string? Reference { get; init; }

    [Description("For bible: the Bible name from list_bibles; leave empty for the default Bible.")]
    public string? Bible { get; init; }

    [Description("For text, countdown and overview: the name in the schedule. For images: optional group name.")]
    public string? Title { get; init; }

    [Description("For text: the slide text, a blank line starts a new slide. For countdown: the text shown, {time} is replaced by the time left.")]
    public string? Text { get; init; }

    [Description("For countdown: length in minutes.")]
    public double? Minutes { get; init; }

    [Description("For countdown: count down to this time of day instead, as HH:mm.")]
    public string? Until { get; init; }

    [Description("For image, video, audio and presentation (PowerPoint or PDF): full path of the file on this computer.")]
    public string? Path { get; init; }

    [Description("For images: full paths of the pictures, shown one after another.")]
    public IReadOnlyList<string>? Paths { get; init; }

    [Description("Optional theme name from list_themes; leave empty for the default theme.")]
    public string? Theme { get; init; }
}

public sealed record ScheduleItemResult(int Position, string Kind, string Title, int Slides);

public sealed record ScheduleResult(string Path, IReadOnlyList<ScheduleItemResult> Items);

/// <summary>Turns item descriptions into a schedule, checking every item first and reporting all problems at once.</summary>
public static class ScheduleBuilder
{
    public static Task<(Schedule Schedule, IReadOnlyList<string> Errors)> BuildAsync(
        IReadOnlyList<ScheduleItemSpec> specs,
        SongRepository songs,
        Func<Task<BibleLibrary>> bibles,
        IReadOnlyList<Theme> themes,
        AppSettings settings,
        CancellationToken cancellationToken = default) =>
        BuildAsync(specs, songs, bibles, themes, settings, allowFiles: true, cancellationToken);

    /// <param name="allowFiles">False allows only items that need no file from this computer (see <see cref="IsTextType"/>).</param>
    public static async Task<(Schedule Schedule, IReadOnlyList<string> Errors)> BuildAsync(
        IReadOnlyList<ScheduleItemSpec> specs,
        SongRepository songs,
        Func<Task<BibleLibrary>> bibles,
        IReadOnlyList<Theme> themes,
        AppSettings settings,
        bool allowFiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(specs);
        var schedule = new Schedule();
        var errors = new List<string>();
        if (specs.Count == 0)
        {
            errors.Add("The schedule has no items.");
        }

        for (var i = 0; i < specs.Count; i++)
        {
            var spec = specs[i];
            var position = i + 1;
            try
            {
                if (!allowFiles && !IsTextType(spec.Type))
                {
                    throw new ArgumentException("type must be song, bible, text, countdown or overview.");
                }

                var item = await BuildItemAsync(spec, songs, bibles, settings, cancellationToken).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(spec.Theme))
                {
                    var theme = themes.FirstOrDefault(t => string.Equals(t.Name, spec.Theme.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (theme is null)
                    {
                        throw new ArgumentException($"there is no theme '{spec.Theme}'. Themes: {string.Join(", ", themes.Select(t => t.Name))}.");
                    }

                    item.ThemeName = theme.Name;
                }

                schedule.Items.Add(item);
            }
            catch (ArgumentException ex)
            {
                errors.Add($"Item {position} ({spec.Type}): {ex.Message}");
            }
        }

        return (schedule, errors);
    }

    /// <summary>Item types that need no file from this computer.</summary>
    public static bool IsTextType(string? type) =>
        (type ?? string.Empty).Trim().ToLowerInvariant() is "song" or "bible" or "passage" or "text" or "announcement" or "countdown" or "overview";

    private static async Task<ScheduleItem> BuildItemAsync(ScheduleItemSpec spec, SongRepository songs, Func<Task<BibleLibrary>> bibles, AppSettings settings, CancellationToken cancellationToken)
    {
        switch (spec.Type.Trim().ToLowerInvariant())
        {
            case "song":
            {
                var id = spec.SongId ?? throw new ArgumentException("songId is required.");
                var song = await songs.GetAsync(id, cancellationToken).ConfigureAwait(false) ?? throw new ArgumentException($"there is no song with id {id}.");
                var item = new SongItem(song);
                if (!string.IsNullOrWhiteSpace(spec.Translation))
                {
                    var name = song.Translations.Keys.FirstOrDefault(k => string.Equals(k, spec.Translation.Trim(), StringComparison.OrdinalIgnoreCase))
                               ?? throw new ArgumentException($"'{song.Title}' has no translation '{spec.Translation}'." +
                                                              (song.Translations.Count > 0 ? $" Translations: {string.Join(", ", song.Translations.Keys)}." : " It has no translations."));
                    item.Translation = name;
                }

                if (!string.IsNullOrWhiteSpace(spec.Verses))
                {
                    item.Verses = Cantibeam.Core.Lyrics.VerseSelection.Parse(spec.Verses) is not null ? spec.Verses
                        : throw new ArgumentException($"verses '{spec.Verses}' are not numbers such as '1, 3, 5' or '1-3'.");
                }

                return item;
            }

            case "bible":
            case "passage":
            {
                var bible = await FindBibleAsync(spec.Bible, bibles, settings).ConfigureAwait(false);
                if (!BibleReferenceParser.TryParse(spec.Reference, out var reference))
                {
                    throw new ArgumentException($"'{spec.Reference}' is not a Bible reference such as 'John 3:16-18'.");
                }

                return BiblePassageItem.Create(bible, reference)
                       ?? throw new ArgumentException($"'{spec.Reference}' was not found in {bible.Name}.");
            }

            case "text":
            case "announcement":
                if (string.IsNullOrWhiteSpace(spec.Text))
                {
                    throw new ArgumentException("text is required.");
                }

                return new TextItem(string.IsNullOrWhiteSpace(spec.Title) ? FirstLine(spec.Text) : spec.Title.Trim(), spec.Text.Trim());

            case "countdown":
            {
                TimeOnly? until = null;
                if (!string.IsNullOrWhiteSpace(spec.Until))
                {
                    until = TimeOnly.TryParseExact(spec.Until.Trim(), ["H:mm", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time)
                        ? time
                        : throw new ArgumentException($"until '{spec.Until}' is not a time such as 10:00.");
                }
                else if (spec.Minutes is not > 0)
                {
                    throw new ArgumentException("give minutes (more than 0) or until.");
                }

                var countdown = new CountdownSpec
                {
                    Until = until,
                    Duration = until is null ? TimeSpan.FromMinutes(Math.Min(spec.Minutes!.Value, 24 * 60)) : null,
                };
                if (!string.IsNullOrWhiteSpace(spec.Text))
                {
                    countdown = countdown with { Text = spec.Text.Trim() };
                }

                return new CountdownItem(string.IsNullOrWhiteSpace(spec.Title) ? "Countdown" : spec.Title.Trim(), countdown);
            }

            case "overview":
                return new OverviewItem(string.IsNullOrWhiteSpace(spec.Title) ? "Order of service" : spec.Title.Trim());

            case "image":
                return new ImageItem(ExistingFile(spec.Path));
            case "images":
            {
                var paths = (spec.Paths ?? []).Select(ExistingFile).ToArray();
                if (paths.Length == 0)
                {
                    throw new ArgumentException("paths is required.");
                }

                return new ImageGroupItem(string.IsNullOrWhiteSpace(spec.Title) ? ImageGroupItem.TitleFor(paths) : spec.Title.Trim(), paths);
            }

            case "video":
                return new VideoItem(ExistingFile(spec.Path));
            case "audio":
                return new AudioItem(ExistingFile(spec.Path));
            case "presentation":
                return new PresentationItem(ExistingFile(spec.Path));
            default:
                throw new ArgumentException("type must be song, bible, text, countdown, overview, image, images, video, audio or presentation.");
        }
    }

    /// <summary>The named Bible, else the default Bible from Options, else the only or first one.</summary>
    public static async Task<Bible> FindBibleAsync(string? name, Func<Task<BibleLibrary>> bibles, AppSettings settings)
    {
        var library = await bibles().ConfigureAwait(false);
        if (library.Bibles.Count == 0)
        {
            throw new ArgumentException("no Bibles are installed in Cantibeam.");
        }

        if (!string.IsNullOrWhiteSpace(name))
        {
            return library.Find(name.Trim())
                   ?? throw new ArgumentException($"there is no Bible '{name}'. Bibles: {string.Join(", ", library.Bibles.Select(b => b.Name))}.");
        }

        return (settings.DefaultBible is { Length: > 0 } preferred ? library.Find(preferred) : null) ?? library.Bibles[0];
    }

    private static string ExistingFile(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !System.IO.Path.IsPathFullyQualified(path))
        {
            throw new ArgumentException("path must be the full path of a file.");
        }

        // Checked before the file is touched: only looking at a file on a network share already sends the
        // Windows login to that server, and the file would then be copied into the schedule.
        if (IsNetworkPath(path))
        {
            throw new ArgumentException("files on a network share cannot be added; use a file on this computer.");
        }

        return File.Exists(path) ? System.IO.Path.GetFullPath(path) : throw new ArgumentException($"the file '{path}' does not exist.");
    }

    /// <summary>True for UNC and device paths (two leading slashes or backslashes) and mapped network drives.</summary>
    public static bool IsNetworkPath(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        static bool IsSeparator(char c) => c is '/' or (char)92;
        if (path.Length >= 2 && IsSeparator(path[0]) && IsSeparator(path[1]))
        {
            return true;
        }

        // Only a drive letter can be a mapped network drive.
        if (!OperatingSystem.IsWindows() || System.IO.Path.GetPathRoot(path) is not { Length: >= 2 } root || root[1] != ':')
        {
            return false;
        }

        try
        {
            return new DriveInfo(root).DriveType == DriveType.Network;
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private static string FirstLine(string text)
    {
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length <= 40 ? line : line[..40].TrimEnd() + "...";
    }

    /// <summary>A file name made safe: no folders, no characters Windows refuses, the schedule extension added.</summary>
    public static string FileNameFor(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars().Concat(['<', '>', ':', '"', '/', '\\', '|', '?', '*']).ToHashSet();
        var cleaned = new string([.. name.Where(c => !invalid.Contains(c) && !char.IsControl(c))]).Trim().TrimEnd('.');
        if (cleaned.EndsWith(ScheduleFile.Extension, StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^ScheduleFile.Extension.Length].TrimEnd();
        }

        if (cleaned.Length == 0)
        {
            throw new ArgumentException("name must contain letters or digits.");
        }

        return (cleaned.Length > 100 ? cleaned[..100].TrimEnd() : cleaned) + ScheduleFile.Extension;
    }
}
