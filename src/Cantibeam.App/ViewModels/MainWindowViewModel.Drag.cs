using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A picture, video, music file or presentation in Cantibeam's media folder.</summary>
public sealed record MediaFile(string Path, string Name, string Folder, ScheduleItemKind Kind);

/// <summary>Adding items at a chosen place in the schedule (drag and drop) and the media folder list.</summary>
public sealed partial class MainWindowViewModel
{
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp"];
    private static readonly string[] VideoExtensions = [".mp4", ".mkv", ".mov", ".avi", ".webm", ".wmv", ".m4v", ".mpg", ".mpeg"];
    private static readonly string[] AudioExtensions = [".mp3", ".wav", ".ogg", ".flac", ".m4a", ".aac", ".wma", ".opus"];

    /// <summary>The files in the media folder, shown in the Media tab.</summary>
    public ObservableCollection<MediaFile> MediaFiles { get; } = [];

    public string MediaDirectory => _services.Paths.MediaDirectory;

    /// <summary>The schedule item for a picture, video, music file or presentation; null for other files.</summary>
    public static ScheduleItem? ItemForFile(string path) => KindForFile(path) switch
    {
        ScheduleItemKind.Image => new ImageItem(path),
        ScheduleItemKind.Video => new VideoItem(path),
        ScheduleItemKind.Audio => new AudioItem(path),
        ScheduleItemKind.Presentation => new PresentationItem(path),
        _ => null,
    };

    private static ScheduleItemKind? KindForFile(string path)
    {
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ImageExtensions.Contains(ext))
        {
            return ScheduleItemKind.Image;
        }

        if (VideoExtensions.Contains(ext))
        {
            return ScheduleItemKind.Video;
        }

        if (AudioExtensions.Contains(ext))
        {
            return ScheduleItemKind.Audio;
        }

        return PresentationRenderer.IsPresentation(path) ? ScheduleItemKind.Presentation : null;
    }

    /// <summary>Puts an item in the schedule at the given place (the end when out of range) and selects it.</summary>
    public void InsertItem(ScheduleItem item, int index)
    {
        ScheduleItems.Insert(Math.Clamp(index, 0, ScheduleItems.Count), item);
        SelectedScheduleItem = item;
        MarkModified();
    }

    /// <summary>Moves a schedule item to another place; <paramref name="index"/> counts before the move.</summary>
    public void MoveItemBefore(ScheduleItem item, int index)
    {
        var from = ScheduleItems.IndexOf(item);
        if (from < 0)
        {
            return;
        }

        var to = Math.Clamp(index > from ? index - 1 : index, 0, ScheduleItems.Count - 1);
        if (to != from)
        {
            ScheduleItems.Move(from, to);
            MarkModified();
        }

        SelectedScheduleItem = item;
    }

    /// <summary>The schedule item for a dragged song, loaded from the library.</summary>
    public async Task<ScheduleItem?> SongItemAsync(Core.Storage.SongSummary summary) =>
        await _services.Songs.GetAsync(summary.Id) is { } song ? new SongItem(song) : null;

    /// <summary>The schedule item for the passage shown in the Bible tab, if any.</summary>
    public ScheduleItem? PassageItem() =>
        Bible.Passage is { } passage ? new BiblePassageItem(passage.Reference, passage.BibleName, passage.Verses) : null;

    /// <summary>Reads the media folder again; Quelea's pictures and videos are imported there.</summary>
    [RelayCommand]
    public async Task RefreshMediaAsync()
    {
        var root = MediaDirectory;
        var files = await Task.Run(() =>
        {
            if (!Directory.Exists(root))
            {
                return [];
            }

            return Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true })
                .Where(path => !IsUnpackedCopy(root, path))
                .Select(path => (path, kind: KindForFile(path)))
                .Where(f => f.kind is not null)
                .Select(f => new MediaFile(f.path, System.IO.Path.GetFileName(f.path), System.IO.Path.GetRelativePath(root, System.IO.Path.GetDirectoryName(f.path)!), f.kind!.Value))
                .OrderBy(f => f.Folder, StringComparer.OrdinalIgnoreCase)
                .ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .Take(5000)
                .ToList();
        });

        MediaFiles.Clear();
        foreach (var file in files)
        {
            MediaFiles.Add(file);
        }
    }

    /// <summary>
    /// Media from schedule files, unpacked under their content hash (a 64-character name) straight into the
    /// media folder by earlier versions. They are not the user's own files, so the Media tab leaves them out.
    /// </summary>
    private static bool IsUnpackedCopy(string root, string path)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        return name.Length == 64 && name.All(char.IsAsciiHexDigitLower)
            && string.Equals(System.IO.Path.GetDirectoryName(path), root.TrimEnd(System.IO.Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Adds a media folder file after the selected schedule item.</summary>
    public void AddMediaFile(MediaFile file)
    {
        if (ItemForFile(file.Path) is { } item)
        {
            AddItem(item);
        }
    }
}
