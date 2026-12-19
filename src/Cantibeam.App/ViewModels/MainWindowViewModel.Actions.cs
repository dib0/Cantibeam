using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>What schedule items do when they go live and when they end, and the signals to other programs.</summary>
public sealed partial class MainWindowViewModel
{
    private readonly ISignalSender _signals;

    /// <summary>The music that plays on while the slides change.</summary>
    public MusicPlayer Music { get; }

    private void ApplySoundSettings()
    {
        foreach (var playback in new[] { LiveControl.Playback, Music.Playback })
        {
            playback.FadeOutMilliseconds = _services.Settings.MediaFadeOutMilliseconds;
            playback.SoundDevice = _services.Settings.SoundDevice;
        }
    }

    [RelayCommand]
    private async Task AddMusicAsync()
    {
        if (await _dialogs.OpenFilesAsync(Loc.T("Add music"), AudioFilter) is { Count: > 0 } files)
        {
            await Music.AddFilesAsync(files);
        }
    }

    /// <summary>The last signal sent (tests wait for it).</summary>
    public Task SignalSent { get; private set; } = Task.CompletedTask;

    /// <summary>Sets what the selected item does when it goes live, and whether the next one follows by itself.</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task EditItemActionsAsync()
    {
        if (SelectedScheduleItem is not { } item || await _dialogs.EditItemActionsAsync(new ItemActionsViewModel(item, _services.Settings.Signals, [.. _services.Settings.MusicLists.Select(l => l.Name)])) is not { } edited)
        {
            return;
        }

        var before = (item.Actions, item.ContinueWhenDone);
        var after = (edited.ToActions(), edited.ContinueWhenDone);
        Document.Edit(item, () => (item.Actions, item.ContinueWhenDone) = before, () => (item.Actions, item.ContinueWhenDone) = after);
    }

    /// <summary>The last fetching again of old online Bible text (tests wait for it).</summary>
    public Task PassagesRefreshed { get; private set; } = Task.CompletedTask;

    private readonly HashSet<BiblePassageItem> _refreshing = [];

    // The text of an online Bible may be used for 30 days; after that it is fetched again when the schedule opens.
    private void RefreshOnlinePassages()
    {
        var today = DateOnly.FromDateTime(DateTime.Now);
        BiblePassageItem[] old = [.. ScheduleItems.OfType<BiblePassageItem>().Where(p => p.IsExpired(today) && _refreshing.Add(p))];
        if (old.Length > 0)
        {
            PassagesRefreshed = RefreshAsync();
        }

        async Task RefreshAsync()
        {
            foreach (var passage in old)
            {
                try
                {
                    if (await FetchAgainAsync(passage) is { } fresh)
                    {
                        passage.Refresh(fresh);
                        OnPassageRefreshed(passage);
                    }
                    else
                    {
                        passage.Problem = Loc.F("The online text of {0} is more than 30 days old and could not be fetched again. Look the passage up again.", passage.Reference);
                        ReportProblem(passage.Problem, passage);
                    }
                }
                finally
                {
                    _refreshing.Remove(passage);
                }
            }
        }
    }

    private void OnPassageRefreshed(BiblePassageItem passage)
    {
        passage.Problem = null;
        if (ReferenceEquals(SelectedScheduleItem, passage))
        {
            RefreshPreview(Preview.SelectedIndex);
        }

        if (ReferenceEquals(Live.Item, passage))
        {
            LiveControl.Reload(passage, passage.BuildSlides(SlideOptions()), ThemeFor(passage), Live.SelectedIndex);
        }
    }

    private async Task<BiblePassageItem?> FetchAgainAsync(BiblePassageItem passage)
    {
        Core.Bible.Bible?[] bibles = [.. passage.AllBibles.Select(name => _services.Bibles.All.FirstOrDefault(b => string.Equals(b.Name, name, StringComparison.OrdinalIgnoreCase)))];
        if (bibles.Any(b => b is null) || !Core.Bible.BibleReferenceParser.TryParse(passage.Reference, out var reference))
        {
            return null;
        }

        try
        {
            foreach (var bible in bibles.OfType<Core.Bible.Bible>())
            {
                if (bible.Online is { } online)
                {
                    // The books first: this Bible may name the book in its own language.
                    await online.LoadAsync(null);
                    var number = Core.Bible.BibleReferenceParser.FindBook(bibles[0]!, reference.BookText)?.Number;
                    await online.LoadAsync(number is { } n && bible.GetBook(n) is { } book ? reference with { BookText = book.Name } : null);
                }
            }
        }
        catch (Core.Bible.OnlineBibleException)
        {
            return null;
        }

        return BiblePassageItem.Create(bibles[0]!, reference, [.. bibles.Skip(1)]);
    }

    private void RunItemActions(ScheduleItem item)
    {
        foreach (var action in item.Actions)
        {
            ExecuteRemote(new RemoteCommand(action.Action, Text: action.Argument));
        }
    }

    // The live item ended by itself: on to the next one when that was asked for. Black and the logo stay.
    private void OnLiveFinished(object? sender, ScheduleItem item)
    {
        if (IsStandby && !IsStandbyTakenOver && _services.Settings.StandbyMirror)
        {
            return; // The main computer goes on, and this one follows it.
        }

        if (item.ContinueWhenDone && item.CanEnd && ScheduleItems.IndexOf(item) is var index and >= 0 && index + 1 < ScheduleItems.Count)
        {
            SelectedScheduleItem = ScheduleItems[index + 1];
            GoLive(keepScreen: true);
        }
    }

    private void SendSignal(string name)
    {
        if (Signal.Find(_services.Settings.Signals, name) is not { } signal)
        {
            ReportProblem(Loc.F("The signal “{0}” is not set up on this computer (Options > Signals).", name));
            return;
        }

        SignalSent = SendAsync(signal);
    }

    private async Task SendAsync(Signal signal)
    {
        if (await _signals.SendAsync(signal) is { } problem)
        {
            ReportProblem(problem);
        }
        else
        {
            StatusText = Loc.F("Signal “{0}” sent.", signal.Name);
        }
    }
}
