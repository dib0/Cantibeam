using System.ComponentModel;
using System.Windows.Input;
using Avalonia.Input;
using Cantibeam.App.Services;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.ViewModels;

/// <summary>An action that can have keyboard shortcuts, and the shortcuts it has unless Options changes them.</summary>
public sealed record ShortcutAction(string Id, string Label, string Default);

/// <summary>
/// The keyboard shortcuts of the main window. Each action keeps its default shortcuts unless Options gives it
/// others, or none; the menus show the first shortcut through the indexer, as in <c>{Binding Shortcuts[black]}</c>.
/// </summary>
public sealed class ShortcutMap : INotifyPropertyChanged
{
    /// <summary>Separates the shortcuts of one action when it has more than one.</summary>
    public const string Separator = "; ";

    private Dictionary<string, IReadOnlyList<KeyGesture>> _gestures = [];

    public ShortcutMap(AppSettings settings) => Load(settings);

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The actions, in the order Options shows them.</summary>
    public static IReadOnlyList<ShortcutAction> Actions =>
    [
        new("go-live", Loc.T("Go live"), "F5; Ctrl+Enter"),
        new("next", Loc.T("Next slide"), "PageDown; Ctrl+Right"),
        new("previous", Loc.T("Previous slide"), "PageUp; Ctrl+Left"),
        new("next-item", Loc.T("Next item"), string.Empty),
        new("previous-item", Loc.T("Previous item"), string.Empty),
        new("black", Loc.T("Black screen"), "Ctrl+B"),
        new("hide", Loc.T("Hide content"), "Ctrl+T"),
        new("logo", Loc.T("Logo"), "Ctrl+L"),
        new("background", Loc.T("Hide background"), "Ctrl+Shift+T"),
        new("notices", Loc.T("Hide notices"), "Ctrl+Shift+N"),
        new("captions", Loc.T("Live captions"), "Ctrl+Shift+C"),
        new("clear", Loc.T("Clear the live screen"), string.Empty),
        new("projector", Loc.T("Show/hide projector"), "Ctrl+Shift+P"),
        new("stopwatch", Loc.T("Start or pause the stopwatch"), string.Empty),
        new("transpose-up", Loc.T("Chords a semitone up"), string.Empty),
        new("transpose-down", Loc.T("Chords a semitone down"), string.Empty),
        new("check", Loc.T("Check before the service"), "F7"),
        new("print", Loc.T("Print song sheet"), "Ctrl+P"),
        new("undo", Loc.T("Undo"), "Ctrl+Z"),
        new("redo", Loc.T("Redo"), "Ctrl+Y; Ctrl+Shift+Z"),
        new("new-song", Loc.T("New song"), "Ctrl+N"),
        new("open", Loc.T("Open schedule"), "Ctrl+O"),
        new("save", Loc.T("Save schedule"), "Ctrl+S"),
        new("save-as", Loc.T("Save schedule as"), "Ctrl+Shift+S"),
    ];

    /// <summary>The first shortcut of an action, for its menu item; null when it has none.</summary>
    public KeyGesture? this[string id] => Gestures(id) is [var first, ..] ? first : null;

    /// <summary>All shortcuts of an action.</summary>
    public IReadOnlyList<KeyGesture> Gestures(string id) => _gestures.TryGetValue(id, out var gestures) ? gestures : [];

    /// <summary>The shortcuts as the settings give them, or the defaults.</summary>
    public void Load(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _gestures = Actions.ToDictionary(a => a.Id, a => Parse(settings.Shortcuts.TryGetValue(a.Id, out var stored) ? stored : a.Default));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    /// <summary>"Ctrl+B; F5" as gestures; parts that are not a shortcut are left out.</summary>
    public static IReadOnlyList<KeyGesture> Parse(string? text)
    {
        var gestures = new List<KeyGesture>();
        foreach (var part in (text ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            try
            {
                if (KeyGesture.Parse(part) is { Key: not Key.None } gesture && !gestures.Contains(gesture))
                {
                    gestures.Add(gesture);
                }
            }
            catch (ArgumentException)
            {
                // Not a shortcut.
            }
        }

        return gestures;
    }

    /// <summary>Gestures as stored and shown: "Ctrl+B; F5".</summary>
    public static string Format(IEnumerable<KeyGesture> gestures) => string.Join(Separator, gestures.Select(g => g.ToString()));

    /// <summary>The key bindings for the window: each shortcut with the command of its action.</summary>
    public IReadOnlyList<KeyBinding> Bindings(Func<string, ICommand?> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        var bindings = new List<KeyBinding>();
        foreach (var action in Actions)
        {
            if (command(action.Id) is { } run)
            {
                bindings.AddRange(Gestures(action.Id).Select(g => new KeyBinding { Gesture = g, Command = run }));
            }
        }

        return bindings;
    }
}

/// <summary>One action in Options > Shortcuts with the shortcuts it gets.</summary>
public sealed partial class ShortcutRow : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    public ShortcutRow(ShortcutAction action, string gestures)
    {
        Action = action;
        Gestures = gestures;
    }

    public ShortcutAction Action { get; }

    public string Label => Action.Label;

    /// <summary>"Ctrl+B; F5", or empty for none.</summary>
    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    public partial string Gestures { get; set; }

    /// <summary>Records a key press as the action's only shortcut; Backspace and Delete alone remove it.</summary>
    public bool Record(Key key, KeyModifiers modifiers)
    {
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.Tab or Key.None
            || key == Key.Escape && modifiers == KeyModifiers.None)
        {
            return false;
        }

        Gestures = modifiers == KeyModifiers.None && key is Key.Back or Key.Delete ? string.Empty : new KeyGesture(key, modifiers).ToString();
        return true;
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void Reset() => Gestures = Action.Default;
}
