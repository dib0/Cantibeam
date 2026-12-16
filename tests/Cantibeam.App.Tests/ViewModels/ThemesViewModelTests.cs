using Avalonia.Media;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.ViewModels;

public sealed class ThemesViewModelTests
{
    [Fact]
    public Task A_theme_is_edited_with_a_live_preview_and_saved() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var dialogs = new FakeDialogs();
        var vm = new ThemesViewModel(data.Services, dialogs);
        Assert.Same(data.Services.Themes[0], vm.SelectedTheme);
        Assert.NotEmpty(vm.Fonts);
        Assert.Equal(4, vm.BackgroundKinds.Count);
        Assert.NotEmpty(vm.Positions);
        Assert.NotEmpty(vm.Alignments);
        Assert.Equal(2, vm.SampleSlide.Lines.Count);
        var original = vm.SelectedTheme!.Name;

        vm.Bold = true;
        vm.Italic = true;
        vm.Uppercase = true;
        vm.MarginPercent = 50;
        vm.FontColor = Colors.Red;
        vm.TranslateColor = Colors.Green;
        vm.BackgroundColor = Colors.Blue;
        vm.ShadowEnabled = true;
        vm.ShadowColor = Colors.Gray;
        vm.Position = TextPosition.TopRight;
        vm.Alignment = TextAlign.Left;
        vm.StretchVideo = false;
        Assert.Null(vm.Transition.Milliseconds);
        Assert.Equal(5, vm.Transitions.Count);
        vm.Transition = vm.Transitions[3];
        Assert.Equal(800, vm.PreviewTheme!.FadeMilliseconds);
        Assert.Equal("Fade (0.8 s)", vm.Transition.ToString());
        vm.BackgroundKind = BackgroundKind.Video;
        Assert.True(vm.IsVideoBackground);
        vm.BackgroundKind = BackgroundKind.Color;
        vm.BackgroundPath = "ignored.png";
        var preview = vm.PreviewTheme!;
        Assert.True(preview.Bold && preview.Italic && preview.Uppercase);
        Assert.Equal(30, preview.MarginPercent);
        Assert.Equal(new ThemeColor(255, 0, 0, 255), preview.FontColor);
        Assert.Null(preview.BackgroundPath);
        Assert.True(preview.Shadow.Enabled);
        Assert.Equal(TextPosition.TopRight, preview.Position);

        // Same name: saved in place, without a question.
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Empty(dialogs.Confirms);
        Assert.True(vm.SelectedTheme!.Bold);
        Assert.Equal(original, vm.SelectedTheme.Name);

        dialogs.OpenFileResults.Enqueue(data.File("bg.png"));
        await vm.ChooseImageCommand.ExecuteAsync(null);
        Assert.Equal(BackgroundKind.Image, vm.BackgroundKind);
        Assert.Equal(data.File("bg.png"), vm.PreviewTheme!.BackgroundPath);
        dialogs.OpenFileResults.Enqueue(data.File("bg.mp4"));
        await vm.ChooseVideoCommand.ExecuteAsync(null);
        Assert.Equal(BackgroundKind.Video, vm.BackgroundKind);
        await vm.ChooseImageCommand.ExecuteAsync(null);
        await vm.ChooseVideoCommand.ExecuteAsync(null);
        Assert.Equal(data.File("bg.mp4"), vm.BackgroundPath);

        // A theme file with another fade time keeps it as its own choice.
        vm.SelectedTheme = vm.SelectedTheme! with { FadeMilliseconds = 1200 };
        Assert.Equal(6, vm.Transitions.Count);
        Assert.Equal("Fade of 1200 ms", vm.Transition.ToString());
        Assert.Equal(1200, vm.PreviewTheme!.FadeMilliseconds);
        vm.SelectedTheme = vm.Themes[0];
        Assert.Equal(5, vm.Transitions.Count);
    });

    [Fact]
    public Task Renaming_asks_whether_to_keep_the_old_theme() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var dialogs = new FakeDialogs();
        var vm = new ThemesViewModel(data.Services, dialogs);
        var count = vm.Themes.Count;
        var first = vm.SelectedTheme!.Name;

        vm.Name = " Renamed kept ";
        dialogs.ConfirmResults.Enqueue(true);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("Renamed kept", vm.SelectedTheme!.Name);
        Assert.Equal(count + 1, vm.Themes.Count);
        Assert.Equal("Theme renamed", dialogs.Confirms[^1].Title);

        vm.Name = "Renamed moved";
        dialogs.ConfirmResults.Enqueue(false);
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal(count + 1, vm.Themes.Count);
        Assert.DoesNotContain(vm.Themes, t => t.Name == "Renamed kept");
        Assert.Contains(vm.Themes, t => t.Name == first);

        vm.Name = " ";
        Assert.Equal("Untitled", vm.PreviewTheme!.Name);
    });

    [Fact]
    public Task New_themes_start_from_the_default_and_themes_can_be_deleted_but_not_the_last() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var dialogs = new FakeDialogs();
        var vm = new ThemesViewModel(data.Services, dialogs);

        vm.NewCommand.Execute(null);
        Assert.Null(vm.SelectedTheme);
        Assert.Equal("New theme", vm.Name);
        Assert.False(vm.DeleteCommand.CanExecute(null));
        await vm.SaveCommand.ExecuteAsync(null);
        Assert.Equal("New theme", vm.SelectedTheme!.Name);
        Assert.Empty(dialogs.Confirms);

        dialogs.ConfirmResults.Enqueue(false);
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Contains(vm.Themes, t => t.Name == "New theme");

        while (vm.Themes.Count > 1)
        {
            vm.SelectedTheme = vm.Themes[0];
            dialogs.ConfirmResults.Enqueue(true);
            await vm.DeleteCommand.ExecuteAsync(null);
            Assert.Same(vm.Themes[0], vm.SelectedTheme);
        }

        Assert.False(vm.DeleteCommand.CanExecute(null));
        await vm.DeleteCommand.ExecuteAsync(null);
        Assert.Single(vm.Themes);
    });

    [Fact]
    public Task A_camera_background_is_chosen_from_the_cameras_found() => UI.Run(async () =>
    {
        using var data = await TestData.CreateAsync();
        var found = new List<string> { "Cam Link 4K", "USB Video" };
        var vm = new ThemesViewModel(data.Services, new FakeDialogs(), () => found);
        Assert.Single(vm.Cameras);
        Assert.Equal(4, vm.BackgroundKinds.Count);

        vm.BackgroundKind = BackgroundKind.Camera;
        Assert.True(vm.IsCameraBackground && vm.IsMovingBackground && !vm.IsVideoBackground);
        Assert.Equal(vm.CameraProblem is not null, vm.HasCameraProblem);
        Assert.Equal(3, vm.Cameras.Count);
        Assert.Equal("Default camera", vm.Camera.ToString());
        Assert.Equal(string.Empty, vm.PreviewTheme!.BackgroundPath);
        vm.Camera = vm.Cameras[1];
        Assert.Equal("capture:Cam Link 4K", vm.PreviewTheme!.BackgroundSource);
        await vm.SaveCommand.ExecuteAsync(null);

        // A theme with a camera that is not plugged in keeps it in the list.
        found.Clear();
        var saved = vm.SelectedTheme!;
        vm.SelectedTheme = null;
        vm.SelectedTheme = saved;
        Assert.Equal("Cam Link 4K", vm.Camera.Device);
        Assert.Equal(2, vm.Cameras.Count);
        found.Add("Elgato");
        vm.FindCamerasCommand.Execute(null);
        Assert.Equal(3, vm.Cameras.Count);
        Assert.Equal("Cam Link 4K", vm.Camera.Device);
        vm.BackgroundKind = BackgroundKind.Color;
        Assert.False(vm.IsMovingBackground);
        Assert.Null(vm.PreviewTheme!.BackgroundPath);
    });
}
