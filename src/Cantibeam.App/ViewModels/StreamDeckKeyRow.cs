using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>An action a Stream Deck key can have, as Options lists it.</summary>
public sealed record StreamDeckActionChoice(string Action, string Label)
{
    public override string ToString() => Label;

    /// <summary>The actions, in the order <see cref="StreamDeckLayout.Actions"/> gives.</summary>
    public static IReadOnlyList<StreamDeckActionChoice> All { get; } = [.. StreamDeckLayout.Actions.Select(a => new StreamDeckActionChoice(a, LabelFor(a)))];

    private static string LabelFor(string action) => action switch
    {
        "previous" => Loc.T("Previous slide"),
        "next" => Loc.T("Next slide"),
        "previous-item" => Loc.T("Previous item"),
        "next-item" => Loc.T("Next item"),
        "black" => Loc.T("Black screen"),
        "hide" => Loc.T("Hide content"),
        "background" => Loc.T("Hide background"),
        "notices" => Loc.T("Hide notices"),
        "logo" => Loc.T("Logo"),
        "clear" => Loc.T("Clear"),
        "section" => Loc.T("Go to section"),
        "item" => Loc.T("Go to item"),
        "message" => Loc.T("Stage message"),
        "clear-message" => Loc.T("Clear stage message"),
        "captions" => Loc.T("Live captions"),
        "stopwatch" => Loc.T("Start or pause the stopwatch"),
        "stopwatch-reset" => Loc.T("Reset the stopwatch"),
        "stopwatch-restart" => Loc.T("Start the stopwatch from 0:00"),
        "signal" => Loc.T("Send a signal"),
        "music" => Loc.T("Background music on or off"),
        "music-play" => Loc.T("Play a music list"),
        "music-stop" => Loc.T("Stop the music"),
        "music-next" => Loc.T("Next music file"),
        "transpose-up" => Loc.T("Chords a semitone up"),
        "transpose-down" => Loc.T("Chords a semitone down"),
        "transpose-reset" => Loc.T("Chords as written"),
        _ => Loc.T("None"),
    };
}

/// <summary>One key in Options > Stream Deck: its action, and the section key, item number or message it needs.</summary>
public sealed partial class StreamDeckKeyRow : ObservableObject
{
    public StreamDeckKeyRow(int number, StreamDeckKey key)
    {
        Number = number;
        Choice = StreamDeckActionChoice.All.FirstOrDefault(c => c.Action == key.Action) ?? StreamDeckActionChoice.All[0];
        Argument = key.Argument ?? string.Empty;
    }

    public int Number { get; }

    public string Label => Loc.F("Key {0}", Number);

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public StreamDeckActionChoice Choice
    {
        get;
        set
        {
            if (value is not null && SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(NeedsArgument));
                OnPropertyChanged(nameof(ArgumentHint));
            }
        }
    } = StreamDeckActionChoice.All[0];

    [ObservableProperty]
    public partial string Argument { get; set; }

    public bool NeedsArgument => StreamDeckLayout.NeedsArgument(Choice.Action);

    public string ArgumentHint => Choice.Action switch
    {
        "section" => Loc.T("Section, such as C, V2 or B"),
        "item" => Loc.T("Item number in the schedule"),
        "message" => Loc.T("Message for the stage view"),
        "signal" => Loc.T("Name of the signal"),
        "music-play" => Loc.T("Name of the music list"),
        _ => string.Empty,
    };

    /// <summary>The key as stored; an action without what it needs is stored as no action.</summary>
    public StreamDeckKey ToKey() => StreamDeckKey.Parse(NeedsArgument ? $"{Choice.Action}:{Argument}" : Choice.Action);
}
