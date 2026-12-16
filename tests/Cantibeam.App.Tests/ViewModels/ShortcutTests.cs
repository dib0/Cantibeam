using Avalonia.Input;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class ShortcutTests
{
    [Fact]
    public Task Each_action_keeps_its_default_unless_the_settings_change_it() => UI.Run(() =>
    {
        var settings = new AppSettings { Shortcuts = { ["black"] = "F9; Ctrl+Alt+B; nonsense+; F9", ["go-live"] = "", ["next-item"] = "Ctrl+Down" } };
        var map = new ShortcutMap(settings);
        Assert.Equal(["F9", "Ctrl+Alt+B"], map.Gestures("black").Select(g => g.ToString()));
        Assert.Null(map["go-live"]);
        Assert.Equal("Ctrl+Y", map["redo"]?.ToString());
        Assert.Equal(2, map.Gestures("redo").Count);
        Assert.Empty(map.Gestures("unknown"));
        Assert.Equal("Ctrl+B; F5", ShortcutMap.Format(ShortcutMap.Parse("Ctrl+B;F5")));

        var changed = new List<string?>();
        map.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        map.Load(new AppSettings());
        Assert.Equal(["Item[]"], changed);
        Assert.Equal("Ctrl+B", map["black"]?.ToString());

        var bindings = map.Bindings(id => id == "black" ? new CommunityToolkit.Mvvm.Input.RelayCommand(() => { }) : null);
        Assert.Equal("Ctrl+B", Assert.Single(bindings).Gesture.ToString());
    });

    [Fact]
    public Task Every_action_runs_a_command_of_the_main_window() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        Assert.All(ShortcutMap.Actions, a => Assert.NotNull(h.Vm.ShortcutCommand(a.Id)));
        Assert.Null(h.Vm.ShortcutCommand("fly"));
        Assert.Equal(ShortcutMap.Actions.Count, ShortcutMap.Actions.Select(a => a.Id).Distinct().Count());

        h.Vm.InsertItem(new Core.Schedules.TextItem("One", "a"), 0);
        h.Vm.InsertItem(new Core.Schedules.TextItem("Two", "b"), 1);
        h.Vm.SelectedScheduleItem = h.Vm.ScheduleItems[0];
        h.Vm.ShortcutCommand("go-live")!.Execute(null);
        h.Vm.ShortcutCommand("next-item")!.Execute(null);
        Assert.Equal("Two", h.Vm.Live.Item?.Title);
        h.Vm.ShortcutCommand("previous-item")!.Execute(null);
        Assert.Equal("One", h.Vm.Live.Item?.Title);
    });

    [Fact]
    public Task Options_records_keys_and_saves_only_what_differs_from_the_default() => UI.Run(() =>
    {
        var settings = new AppSettings { Shortcuts = { ["logo"] = "F8" } };
        var vm = new OptionsViewModel(settings, [], [], []);
        var row = (string id) => vm.ShortcutRows.Single(r => r.Action.Id == id);
        Assert.Equal("F8", row("logo").Gestures);
        Assert.Equal("Ctrl+B", row("black").Gestures);
        Assert.Equal(string.Empty, vm.ShortcutConflict);

        Assert.False(row("black").Record(Key.LeftCtrl, KeyModifiers.Control));
        Assert.False(row("black").Record(Key.Tab, KeyModifiers.None));
        Assert.False(row("black").Record(Key.Escape, KeyModifiers.None));
        Assert.True(row("black").Record(Key.F8, KeyModifiers.None));
        Assert.Equal("F8 is the shortcut of both Black screen and Logo.", vm.ShortcutConflict);
        Assert.True(row("black").Record(Key.Delete, KeyModifiers.None));
        Assert.Equal(string.Empty, row("black").Gestures);
        Assert.True(row("next-item").Record(Key.Down, KeyModifiers.Control | KeyModifiers.Shift));
        Assert.Equal("Ctrl+Shift+Down", row("next-item").Gestures);
        row("logo").ResetCommand.Execute(null);
        row("redo").Gestures = "Ctrl+Shift+Z;Ctrl+Y"; // the same two, in another order
        vm.Apply();
        Assert.Equal(new Dictionary<string, string> { ["black"] = "", ["next-item"] = "Ctrl+Shift+Down", ["redo"] = "Ctrl+Shift+Z; Ctrl+Y" }, settings.Shortcuts);

        vm.ResetShortcutsCommand.Execute(null);
        vm.Apply();
        Assert.Empty(settings.Shortcuts);
    });
}
