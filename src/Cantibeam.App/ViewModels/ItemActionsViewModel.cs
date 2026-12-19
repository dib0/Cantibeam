using System.Collections.ObjectModel;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>Something an item can do when it goes live; each signal and music list of this computer is a choice of its own.</summary>
public sealed record ItemActionChoice(string Action, string? Argument, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One action of an item, with the text a stage message needs.</summary>
public sealed partial class ItemActionRow : ObservableObject
{
    public ItemActionRow(IReadOnlyList<ItemActionChoice> choices, ItemActionChoice choice, string text = "")
    {
        Choices = choices;
        Choice = choice;
        Text = text;
    }

    public IReadOnlyList<ItemActionChoice> Choices { get; }

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public ItemActionChoice Choice
    {
        get;
        set
        {
            if (value is not null && SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(NeedsText));
            }
        }
    }

    [ObservableProperty]
    public partial string Text { get; set; }

    public bool NeedsText => Choice.Action == "message";

    public StreamDeckKey ToKey() => StreamDeckKey.Parse(
        Choice.Argument is { } argument ? $"{Choice.Action}:{argument}" : NeedsText ? $"message:{Text}" : Choice.Action);
}

/// <summary>What a schedule item does when it goes live, and whether the next item follows when it ends.</summary>
public sealed partial class ItemActionsViewModel : ViewModelBase
{
    private readonly List<ItemActionChoice> _choices;

    public ItemActionsViewModel(ScheduleItem item, IEnumerable<string> signals, IReadOnlyList<string>? musicLists = null)
    {
        ArgumentNullException.ThrowIfNull(item);
        Title = item.Title;
        CanEnd = item.CanEnd;
        ContinueWhenDone = item.ContinueWhenDone;
        _choices =
        [
            .. signals.Select(Signal.Parse).OfType<Signal>().Select(s => new ItemActionChoice("signal", s.Name, Loc.F("Signal: {0}", s.Name))),
            .. (musicLists ?? []).Select(l => new ItemActionChoice("music-play", l, Loc.F("Play music: {0}", l))),
            .. StreamDeckLayout.ItemActions.Where(a => a is not ("signal" or "music-play")).Select(a => new ItemActionChoice(a, null, StreamDeckActionChoice.All.First(c => c.Action == a).Label)),
        ];
        HasSignals = _choices.Any(c => c.Action == "signal");
        foreach (var missing in item.Actions.Where(a => a.Action is "signal" or "music-play" && Find(a) is null).Distinct().ToArray())
        {
            // Made on another computer: kept, so saving the schedule here does not lose it.
            _choices.Add(new ItemActionChoice(missing.Action, missing.Argument, missing.Action == "signal"
                ? Loc.F("Signal: {0} (not set up here)", missing.Argument!)
                : Loc.F("Play music: {0} (not set up here)", missing.Argument!)));
        }

        Rows = [.. item.Actions.Select(a => new ItemActionRow(_choices, Find(a) ?? _choices[0], a.Action == "message" ? a.Argument ?? string.Empty : string.Empty))];
    }

    private ItemActionChoice? Find(StreamDeckKey key) => _choices.FirstOrDefault(c => c.Action == key.Action
        && (c.Argument is null || string.Equals(c.Argument, key.Argument, StringComparison.OrdinalIgnoreCase)));

    public string Title { get; }

    public bool CanEnd { get; }

    public bool HasSignals { get; }

    [ObservableProperty]
    public partial bool ContinueWhenDone { get; set; }

    public ObservableCollection<ItemActionRow> Rows { get; }

    [RelayCommand]
    private void Add()
    {
        if (Rows.Count < ScheduleItemTypes.MaxActions)
        {
            Rows.Add(new ItemActionRow(_choices, _choices[0]));
        }
    }

    [RelayCommand]
    private void Remove(ItemActionRow? row)
    {
        if (row is not null)
        {
            Rows.Remove(row);
        }
    }

    /// <summary>The actions to store; a message without text is left out.</summary>
    public IReadOnlyList<StreamDeckKey> ToActions() => [.. Rows.Select(r => r.ToKey()).Where(k => k != StreamDeckKey.None)];
}
