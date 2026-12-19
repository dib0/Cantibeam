using Cantibeam.App.Services;
using Cantibeam.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

/// <summary>A way to send a signal, as Options lists it, with an example of what to fill in.</summary>
public sealed record SignalKindChoice(SignalKind Kind, string Label, string Example)
{
    public override string ToString() => Label;

    public static IReadOnlyList<SignalKindChoice> All { get; } =
    [
        new(SignalKind.Midi, "MIDI", "note 60 127 1"),
        new(SignalKind.Osc, "OSC", "192.168.1.20:8000 /cue/1 1"),
        new(SignalKind.Http, "HTTP", "POST http://192.168.1.20/cue {}"),
    ];
}

/// <summary>One signal in Options > Signals.</summary>
public sealed partial class SignalRow(Func<Signal, Task<string?>> send) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    public partial string Name { get; set; } = string.Empty;

    // A drop-down whose list goes away (its row or window being taken down) sets null: the choice stays.
    public SignalKindChoice Kind
    {
        get;
        set
        {
            if (value is not null && SetProperty(ref field, value))
            {
                OnPropertyChanged(nameof(IsValid));
                TestCommand.NotifyCanExecuteChanged();
            }
        }
    } = SignalKindChoice.All[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid))]
    [NotifyCanExecuteChangedFor(nameof(TestCommand))]
    public partial string Target { get; set; } = string.Empty;

    /// <summary>What came of the last test.</summary>
    [ObservableProperty]
    public partial string Result { get; private set; } = string.Empty;

    public bool IsValid => ToSignal() is not null;

    /// <summary>The signal to store, or null when the name or target is not filled in correctly.</summary>
    public Signal? ToSignal() => Signal.Create(Name, Kind.Kind, Target);

    [RelayCommand(CanExecute = nameof(IsValid))]
    private async Task TestAsync()
    {
        if (ToSignal() is { } signal)
        {
            Result = await send(signal) ?? Loc.T("Sent.");
        }
    }
}
