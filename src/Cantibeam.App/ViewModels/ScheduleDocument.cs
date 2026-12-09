using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Import.Quelea;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// The open schedule as a document: its items, its file, whether it has unsaved changes, the window title,
/// opening and saving, and the crash-recovery copy kept while it has unsaved changes. Asks nothing of the
/// user; the main window decides what to confirm and how to report problems.
/// </summary>
public sealed partial class ScheduleDocument : ObservableObject
{
    private static readonly TimeSpan RecoveryDelay = TimeSpan.FromSeconds(1);
    private readonly AppServices _services;
    private int _recoveryVersion;

    public ScheduleDocument(AppServices services)
    {
        _services = services;
        Schedule.Items.CollectionChanged += OnItemsChanged;
        UpdateTitle();
    }

    /// <summary>The items changed: added, removed or moved, or a whole other schedule was opened.</summary>
    public event EventHandler? Changed;

    /// <summary>Another schedule replaced this one (new, opened, restored or made by the AI service).</summary>
    public event EventHandler? Replaced;

    public Schedule Schedule { get; private set; } = new();

    public ObservableCollection<ScheduleItem> Items => Schedule.Items;

    public string? FilePath => Schedule.FilePath;

    public bool IsModified => Schedule.IsModified;

    /// <summary>"Cantibeam - name *", the star while there are unsaved changes.</summary>
    [ObservableProperty]
    public partial string Title { get; private set; } = "Cantibeam";

    /// <summary>Where Save writes without asking: a Cantibeam schedule it was opened from or saved to.</summary>
    public string? SavePath => FilePath is { } path && path.EndsWith(ScheduleFile.Extension, StringComparison.OrdinalIgnoreCase) ? path : null;

    public void Replace(Schedule schedule)
    {
        Schedule.Items.CollectionChanged -= OnItemsChanged;
        Schedule = schedule;
        Schedule.Items.CollectionChanged += OnItemsChanged;
        OnPropertyChanged(nameof(Items));
        Replaced?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        UpdateTitle();
    }

    /// <summary>Inserts an item at <paramref name="index"/> (clamped), as an unsaved change.</summary>
    public void Insert(int index, ScheduleItem item)
    {
        Items.Insert(Math.Clamp(index, 0, Items.Count), item);
        MarkModified();
    }

    public void Remove(ScheduleItem item)
    {
        if (Items.Remove(item))
        {
            MarkModified();
        }
    }

    /// <summary>Moves an item to <paramref name="newIndex"/>; false when that is no move.</summary>
    public bool Move(ScheduleItem item, int newIndex)
    {
        var index = Items.IndexOf(item);
        if (index < 0 || newIndex < 0 || newIndex >= Items.Count || index == newIndex)
        {
            return false;
        }

        Items.Move(index, newIndex);
        MarkModified();
        return true;
    }

    public void MarkModified()
    {
        Schedule.IsModified = true;
        UpdateTitle();
    }

    /// <summary>
    /// Opens a Cantibeam or Quelea schedule and returns what to tell the user. Throws <see cref="IOException"/>
    /// and the parsers' exceptions for a file that cannot be read.
    /// </summary>
    public async Task<string> OpenAsync(string path)
    {
        string status;
        if (path.EndsWith(".qsch", StringComparison.OrdinalIgnoreCase))
        {
            var (schedule, warnings) = await QueleaScheduleReader.ReadAsync(path, _services.Paths.EmbeddedMediaDirectory);
            Replace(schedule);
            status = (schedule.Items.Count == 1 ? Loc.T("Imported a Quelea schedule with 1 item.") : Loc.F("Imported Quelea schedule with {0} items.", schedule.Items.Count))
                + (warnings.Count switch { 0 => string.Empty, 1 => " " + Loc.T("1 item skipped."), _ => " " + Loc.F("{0} items skipped.", warnings.Count) });
        }
        else
        {
            Replace(await ScheduleFile.LoadAsync(path, _services.Paths.EmbeddedMediaDirectory));
            status = Loc.F("Opened {0}.", Path.GetFileName(path));
        }

        _services.Settings.LastScheduleDirectory = Path.GetDirectoryName(path);
        return status;
    }

    /// <summary>Saves to <paramref name="path"/> with its media; throws <see cref="IOException"/> when it cannot.</summary>
    public async Task SaveAsync(string path)
    {
        await ScheduleFile.SaveAsync(Schedule, path, embedMedia: true);
        UpdateTitle();
    }

    /// <summary>Restores the schedule of a session that did not close properly; false when there was none.</summary>
    public async Task<bool> RestoreAsync(Cantibeam.Core.Recovery.RecoveredSession session)
    {
        if (await _services.Recovery.LoadScheduleAsync(session, _services.Paths.EmbeddedMediaDirectory) is not { } schedule)
        {
            return false;
        }

        Replace(schedule);
        return true;
    }

    private void OnItemsChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    private void UpdateTitle()
    {
        Title = "Cantibeam - " + (FilePath is { } p ? Path.GetFileNameWithoutExtension(p) : Loc.T("Untitled schedule")) + (IsModified ? " *" : string.Empty);
        OnPropertyChanged(nameof(IsModified));
        QueueRecoveryCopy();
    }

    /// <summary>
    /// Keeps a copy of the schedule while it has unsaved changes, a moment after the last change, so a
    /// burst of changes (a drag, an import) is written once.
    /// </summary>
    private void QueueRecoveryCopy()
    {
        var version = ++_recoveryVersion;
        _ = WriteRecoveryCopyAsync(version);
    }

    private async Task WriteRecoveryCopyAsync(int version)
    {
        await Task.Delay(RecoveryDelay);
        if (version != _recoveryVersion)
        {
            return;
        }

        try
        {
            await _services.Recovery.SaveScheduleAsync(Schedule);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A copy that cannot be written must never get in the way of the service.
        }
    }
}
