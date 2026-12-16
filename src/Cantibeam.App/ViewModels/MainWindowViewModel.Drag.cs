using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Storage;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A picture, video, music file or presentation in Cantibeam's media folder.</summary>
public sealed record MediaFile(string Path, string Name, string Folder, ScheduleItemKind Kind)
{
    public bool IsPicture => Kind == ScheduleItemKind.Image;
}

/// <summary>A folder of the media folder to show; a null folder shows them all.</summary>
public sealed record MediaFolderChoice(string? Folder, string Label)
{
    public override string ToString() => Label;
}

/// <summary>Adding items at a chosen place in the schedule (drag and drop) and the media folder list.</summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The files in the media folder shown in the Media tab: those in the chosen folder that match the search.</summary>
    public ObservableCollection<MediaFile> MediaFiles { get; } = [];

    // Every file found in the media folder.
    private List<MediaFile> _allMedia = [];

    /// <summary>All folders, then each folder of the media folder that holds media.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial IReadOnlyList<MediaFolderChoice> MediaFolders { get; private set; } = [new(null, Loc.T("All folders"))];

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial MediaFolderChoice? SelectedMediaFolder { get; set; }

    /// <summary>Part of a file name to look for in the media folder.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial string MediaSearch { get; set; } = string.Empty;

    partial void OnSelectedMediaFolderChanged(MediaFolderChoice? value) => ApplyMediaFilter();

    partial void OnMediaSearchChanged(string value) => ApplyMediaFilter();

    private void ApplyMediaFilter()
    {
        var folder = SelectedMediaFolder?.Folder;
        var search = MediaSearch.Trim();
        MediaFiles.Clear();
        foreach (var file in _allMedia.Where(f => (folder is null || string.Equals(f.Folder, folder, StringComparison.OrdinalIgnoreCase))
            && (search.Length == 0 || f.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase))))
        {
            MediaFiles.Add(file);
        }
    }

    /// <summary>Puts a media folder file in the schedule after the selected item and shows it on the projector at once.</summary>
    [RelayCommand]
    public void ShowMediaLive(MediaFile? file)
    {
        if (file is not null && ItemForFile(file.Path) is { } item)
        {
            AddItem(item);
            GoLive();
        }
    }

    [RelayCommand]
    private void AddMediaToSchedule(MediaFile? file)
    {
        if (file is not null)
        {
            AddMediaFile(file);
        }
    }

    public string MediaDirectory => _services.Paths.MediaDirectory;

    /// <summary>The schedule item for a picture, video, music file or presentation; null for other files.</summary>
    public static ScheduleItem? ItemForFile(string path) => ScheduleItemTypes.ItemForFile(path);

    private static ScheduleItemKind? KindForFile(string path) => ScheduleItemTypes.ForFile(path)?.Kind;

    /// <summary>Puts an item in the schedule at the given place (the end when out of range) and selects it.</summary>
    public void InsertItem(ScheduleItem item, int index)
    {
        Document.Insert(index, item);
        SelectedScheduleItem = item;
    }

    /// <summary>Moves a schedule item to another place; <paramref name="index"/> counts before the move.</summary>
    public void MoveItemBefore(ScheduleItem item, int index)
    {
        var from = ScheduleItems.IndexOf(item);
        if (from < 0)
        {
            return;
        }

        Document.Move(item, Math.Clamp(index > from ? index - 1 : index, 0, ScheduleItems.Count - 1));

        SelectedScheduleItem = item;
    }

    /// <summary>The schedule item for a dragged song, loaded from the library.</summary>
    public async Task<ScheduleItem?> SongItemAsync(Core.Storage.SongSummary summary) =>
        await _services.Songs.GetAsync(summary.Id) is { } song ? new SongItem(song) : null;

    /// <summary>The schedule item for the passage shown in the Bible tab, if any.</summary>
    public ScheduleItem? PassageItem() =>
        Bible.Passage?.Copy();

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

        _allMedia = files;
        var chosen = SelectedMediaFolder?.Folder;
        MediaFolders = [new(null, Loc.T("All folders")), .. files.Select(f => f.Folder).Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(f => new MediaFolderChoice(f, f == "." ? Loc.T("Main folder") : f))];
        SelectedMediaFolder = MediaFolders.FirstOrDefault(f => f.Folder is not null && string.Equals(f.Folder, chosen, StringComparison.OrdinalIgnoreCase)) ?? MediaFolders[0];
        ApplyMediaFilter();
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
