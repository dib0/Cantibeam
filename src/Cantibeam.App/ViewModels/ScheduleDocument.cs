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
        _undo.Clear();
        _redo.Clear();
        OnHistoryChanged();
        Replaced?.Invoke(this, EventArgs.Empty);
        Changed?.Invoke(this, EventArgs.Empty);
        UpdateTitle();
    }

    /// <summary>Inserts an item at <paramref name="index"/> (clamped), as an unsaved change that can be undone.</summary>
    public void Insert(int index, ScheduleItem item) =>
        Record(Loc.F("Add “{0}”", item.Title), () => Items.Insert(Math.Clamp(index, 0, Items.Count), item));

    public void Remove(ScheduleItem item)
    {
        if (Items.Contains(item))
        {
            Record(Loc.F("Remove “{0}”", item.Title), () => Items.Remove(item));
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

        Record(Loc.F("Move “{0}”", item.Title), () => Items.Move(index, newIndex));
        return true;
    }

    /// <summary>
    /// Records a change to an item's own fields (its title, text or timer), made by <paramref name="redo"/>,
    /// with <paramref name="undo"/> to put the old values back. Runs <paramref name="redo"/> now.
    /// </summary>
    public void Edit(ScheduleItem item, Action undo, Action redo) => Edit(item, undo, redo, null);

    /// <summary>The same, with <paramref name="added"/> put after the item in the same step.</summary>
    public void Edit(ScheduleItem item, Action undo, Action redo, ScheduleItem? added)
    {
        var description = Loc.F("Edit “{0}”", item.Title);
        var before = Items.ToArray();
        redo();
        if (added is not null)
        {
            Items.Insert(Items.IndexOf(item) + 1, added);
        }

        Push(_undo, new Change(description, before, Items.ToArray(), undo, redo, item));
        _redo.Clear();
        MarkModified();
        Edited?.Invoke(this, item);
        Recorded?.Invoke(this, EventArgs.Empty);
        OnHistoryChanged();
    }

    /// <summary>An item's own fields changed (by an edit, or undoing or redoing one).</summary>
    public event EventHandler<ScheduleItem>? Edited;

    /// <summary>A change was made that Undo can take back.</summary>
    public event EventHandler? Recorded;

    public bool CanUndo => _undo.Count > 0;

    public bool CanRedo => _redo.Count > 0;

    /// <summary>What Undo would take back, such as “Remove “Amazing Grace””; empty when nothing.</summary>
    public string UndoDescription => _undo.Count > 0 ? _undo[^1].Description : string.Empty;

    public string RedoDescription => _redo.Count > 0 ? _redo[^1].Description : string.Empty;

    /// <summary>Takes back the last change; returns what it was, or null when there was none.</summary>
    public string? Undo()
    {
        if (_undo.Count == 0)
        {
            return null;
        }

        var change = Pop(_undo);
        Restore(change.Before);
        change.Undo?.Invoke();
        _redo.Add(change);
        AfterHistoryStep(change);
        return change.Description;
    }

    /// <summary>Makes the last undone change again; returns what it was, or null when there was none.</summary>
    public string? Redo()
    {
        if (_redo.Count == 0)
        {
            return null;
        }

        var change = Pop(_redo);
        Restore(change.After);
        change.Redo?.Invoke();
        _undo.Add(change);
        AfterHistoryStep(change);
        return change.Description;
    }

    /// <summary>How many changes Undo keeps.</summary>
    public const int HistoryLength = 100;

    private readonly List<Change> _undo = [];
    private readonly List<Change> _redo = [];

    private sealed record Change(string Description, ScheduleItem[] Before, ScheduleItem[] After, Action? Undo = null, Action? Redo = null, ScheduleItem? EditedItem = null);

    private void Record(string description, Action change)
    {
        var before = Items.ToArray();
        change();
        Push(_undo, new Change(description, before, Items.ToArray()));
        _redo.Clear();
        MarkModified();
        Recorded?.Invoke(this, EventArgs.Empty);
        OnHistoryChanged();
    }

    private static void Push(List<Change> stack, Change change)
    {
        stack.Add(change);
        if (stack.Count > HistoryLength)
        {
            stack.RemoveAt(0);
        }
    }

    private static Change Pop(List<Change> stack)
    {
        var change = stack[^1];
        stack.RemoveAt(stack.Count - 1);
        return change;
    }

    // Puts the list back as it was with as few changes as possible, so the list keeps its place.
    private void Restore(ScheduleItem[] items)
    {
        for (var i = Items.Count - 1; i >= 0; i--)
        {
            if (!items.Contains(Items[i]))
            {
                Items.RemoveAt(i);
            }
        }

        for (var i = 0; i < items.Length; i++)
        {
            var at = Items.IndexOf(items[i]);
            if (at < 0)
            {
                Items.Insert(i, items[i]);
            }
            else if (at != i)
            {
                Items.Move(at, i);
            }
        }
    }

    private void AfterHistoryStep(Change change)
    {
        MarkModified();
        if (change.EditedItem is { } item && Items.Contains(item))
        {
            Edited?.Invoke(this, item);
        }

        OnHistoryChanged();
    }

    private void OnHistoryChanged()
    {
        OnPropertyChanged(nameof(CanUndo));
        OnPropertyChanged(nameof(CanRedo));
        OnPropertyChanged(nameof(UndoDescription));
        OnPropertyChanged(nameof(RedoDescription));
    }

    private int _changes;

    public void MarkModified()
    {
        _changes++;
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
        var changes = _changes;
        await ScheduleFile.SaveAsync(Schedule, path, embedMedia: true);
        if (changes != _changes)
        {
            Schedule.IsModified = true; // Changed while the file was written, which takes a while with videos.
        }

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
