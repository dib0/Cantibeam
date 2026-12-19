using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Cantibeam.App.Controls;
using Cantibeam.App.Tests.Controls;
using Cantibeam.App.ViewModels;
using Cantibeam.App.Views;
using Cantibeam.Core.Schedules;
using Cantibeam.Core.Themes;

namespace Cantibeam.App.Tests.ViewModels;

public class DesignTests
{
    private static readonly Theme Blue = Theme.Default with { BackgroundColor = new ThemeColor(0, 0, 255), Shadow = new TextShadow { Enabled = false } };

    [Fact]
    public Task Things_are_added_changed_and_undone() => UI.Run(async () =>
    {
        var vm = new DesignViewModel("", [], Blue) { PickPicture = () => Task.FromResult<string?>("c:/x/a.png") };
        Assert.Equal("Own slides", vm.ResolvedTitle);
        vm.AddTextCommand.Execute(null);
        Assert.True(vm.IsText);
        Assert.True(vm.HasFill);
        Assert.False(vm.HasLine);

        // Typing is undone in one go.
        vm.Text = "H";
        vm.Text = "Hi";
        vm.X = 10;
        vm.X = 10.04m; // What the box shows already.
        Assert.Equal(("Hi", 10.0), (vm.Selected!.Text, vm.Selected.X));
        vm.UndoCommand.Execute(null);
        Assert.Equal(25, vm.Selected!.X);
        vm.UndoCommand.Execute(null);
        Assert.Equal("Text", vm.Selected!.Text);
        vm.RedoCommand.Execute(null);
        Assert.Equal("Hi", vm.Selected!.Text);

        (vm.Bold, vm.Italic, vm.Align, vm.FontSize, vm.Color, vm.Fill, vm.FontFamily) = (true, true, TextAlign.Left, 30, Colors.Red, Colors.Lime, "Arial");
        vm.FontFamily = null;
        var e = vm.Selected!;
        Assert.Equal((true, true, TextAlign.Left, 30.0, new ThemeColor(255, 0, 0), new ThemeColor(0, 255, 0), "Arial"), (e.Bold, e.Italic, e.Align, e.FontSize, e.Color, e.Fill, e.FontFamily));
        vm.FontFamily = vm.Fonts[0];
        Assert.Equal(string.Empty, vm.Selected!.FontFamily);

        vm.AddRectangleCommand.Execute(null);
        vm.AddEllipseCommand.Execute(null);
        vm.AddLineCommand.Execute(null);
        vm.LineWidth = 9;
        await vm.AddPictureCommand.ExecuteAsync(null);
        Assert.Equal("a.png", vm.Selected!.FileName);
        Assert.Equal([DesignKind.Text, DesignKind.Rectangle, DesignKind.Ellipse, DesignKind.Line, DesignKind.Picture], vm.Page.Elements.Select(x => x.Kind));
        vm.ToBackCommand.Execute(null);
        Assert.Equal((0, DesignKind.Picture), (vm.ElementIndex, vm.Selected!.Kind));
        vm.ToFrontCommand.Execute(null);
        Assert.Equal(4, vm.ElementIndex);
        vm.DuplicateCommand.Execute(null);
        Assert.Equal(6, vm.Page.Elements.Count);
        vm.DeleteCommand.Execute(null);
        Assert.Equal(5, vm.Page.Elements.Count);
        Assert.False(vm.DeleteCommand.CanExecute(null));
    });

    [Fact]
    public Task Slides_are_added_moved_and_removed() => UI.Run(() =>
    {
        var vm = new DesignViewModel("Own", [], Blue);
        vm.HasBackground = true;
        vm.Background = Colors.Red;
        Assert.Equal(new ThemeColor(255, 0, 0), vm.Page.Background);
        Assert.False(vm.RemovePageCommand.CanExecute(null));
        vm.AddPageCommand.Execute(null);
        Assert.Equal((1, 2), (vm.PageIndex, vm.Thumbnails.Count));
        vm.AddTextCommand.Execute(null);
        vm.DuplicatePageCommand.Execute(null);
        Assert.Equal(2, vm.PageIndex);
        Assert.Single(vm.Page.Elements);
        vm.PageUpCommand.Execute(null);
        vm.PageUpCommand.Execute(null);
        Assert.False(vm.PageUpCommand.CanExecute(null));
        vm.PageDownCommand.Execute(null);
        Assert.Equal(1, vm.PageIndex);
        vm.PageIndex = 0;
        vm.RemovePageCommand.Execute(null);
        Assert.Equal(2, vm.Pages.Count);
        vm.HasBackground = false;
        Assert.Null(vm.Page.Background);
        while (vm.UndoCommand.CanExecute(null))
        {
            vm.UndoCommand.Execute(null);
        }

        Assert.Empty(Assert.Single(vm.Pages).Elements);
    });

    [Theory]
    [InlineData(0, 0, 10, 10, 35, 45, 50, 30)]
    [InlineData(0, 0, 0.5, 0.7, 25, 35, 50, 30)]
    [InlineData(0, 0, -90, 0, 0, 35, 50, 30)]
    [InlineData(1, 1, 10, 10, 25, 35, 60, 40)]
    [InlineData(-1, 0, 10, 10, 35, 35, 40, 30)]
    [InlineData(-1, 0, 90, 0, 74, 35, 1, 30)]
    [InlineData(1, 0, 24.5, 0, 25, 35, 75, 30)]
    public void Dragging_moves_and_sizes_within_the_screen(int gripX, int gripY, double dx, double dy, double x, double y, double width, double height)
    {
        var e = DesignCanvas.Drag(new DesignElement(DesignKind.Rectangle), (gripX, gripY), dx, dy);
        Assert.Equal((x, y, width, height), (Math.Round(e.X, 1), Math.Round(e.Y, 1), Math.Round(e.Width, 1), Math.Round(e.Height, 1)));
    }

    [Fact]
    public Task The_editor_window_selects_drags_and_types() => UI.Run(() =>
    {
        var vm = new DesignViewModel("Own", [new DesignPage([new DesignElement(DesignKind.Rectangle) { X = 10, Y = 10, Width = 20, Height = 20, Fill = ThemeColor.White }]), new DesignPage([])], Blue);
        var window = new DesignWindow { DataContext = vm };
        window.Show();
        UI.Pump();
        var canvas = Find.Named<DesignCanvas>(window, "Canvas");
        Point At(double x, double y) => canvas.TranslatePoint(new Point(x * 9.6, y * 5.4), window)!.Value;
        window.MouseDown(At(20, 20), MouseButton.Left);
        Assert.Equal(0, vm.ElementIndex);
        window.MouseMove(At(40, 50));
        window.MouseUp(At(40, 50), MouseButton.Left);
        Assert.Equal((30, 40), (Math.Round(vm.Selected!.X), Math.Round(vm.Selected.Y)));

        // The corner sizes it, the list at the side keeps its slide.
        window.MouseDown(At(50, 60), MouseButton.Left);
        window.MouseMove(At(70, 80));
        window.MouseUp(At(70, 80), MouseButton.Left);
        Assert.Equal((40, 40), (Math.Round(vm.Selected!.Width), Math.Round(vm.Selected.Height)));
        Assert.Equal(0, Find.Named<ListBox>(window, "PageList").SelectedIndex);

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        window.KeyPress(Key.Down, RawInputModifiers.Shift, PhysicalKey.ArrowDown, null);
        Assert.Equal((31, 41), (Math.Round(vm.Selected!.X), Math.Round(vm.Selected.Height)));
        window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
        Assert.Empty(vm.Page.Elements);
        window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.Z, "z");
        Assert.Single(vm.Page.Elements);

        Find.Named<Button>(window, "AddTextButton").Command!.Execute(null);
        UI.Pump();
        Find.Named<TextBox>(window, "ElementTextBox").Text = "Hello";
        Assert.Equal("Hello", vm.Selected!.Text);
        window.MouseDown(At(2, 2), MouseButton.Left);
        window.MouseUp(At(2, 2), MouseButton.Left);
        Assert.False(vm.HasSelection);
        Find.Named<ListBox>(window, "PageList").SelectedIndex = 1;
        Assert.Equal(1, vm.PageIndex);
        window.Close();
    });

    [Fact]
    public Task Own_slides_are_drawn_where_they_were_put() => UI.Run(() =>
    {
        var blue = Color.FromRgb(0, 0, 255);
        var page = new DesignPage(
        [
            new DesignElement(DesignKind.Rectangle) { X = 0, Y = 0, Width = 50, Height = 50, Fill = new ThemeColor(255, 0, 0) },
            new DesignElement(DesignKind.Ellipse) { X = 50, Y = 50, Width = 50, Height = 50, Fill = new ThemeColor(0, 255, 0), LineWidth = 4 },
            new DesignElement(DesignKind.Line) { X = 50, Y = 25, Width = 50, Height = 1, LineWidth = 30 },
        ]);
        var view = new SlideView { Slide = new Slide { Design = page }, SlideTheme = Blue };
        using var render = new Render(view);
        var frame = render.Capture();
        Assert.Equal(Color.FromRgb(255, 0, 0), Render.Pixel(frame, 40, 40));
        Assert.Equal(Color.FromRgb(0, 255, 0), Render.Pixel(frame, 240, 135));
        Assert.Equal(Colors.White, Render.Pixel(frame, 240, 46));
        Assert.Equal(blue, Render.Pixel(frame, 40, 140));

        view.Slide = new Slide { Design = page with { Background = new ThemeColor(255, 255, 0) } };
        Assert.Equal(Color.FromRgb(255, 255, 0), Render.Pixel(render.Capture(), 40, 140));
        view.HideText = true;
        Assert.Equal(0, Render.CountNot(render.Capture(), blue));
        view.HideText = false;

        // Long text gets smaller until it fits its box.
        var text = new DesignElement(DesignKind.Text) { X = 0, Y = 0, Width = 50, Height = 50, Text = string.Join(' ', Enumerable.Repeat("words {clock}", 25)), FontSize = 100 };
        view.SlideTheme = Blue with { Shadow = new TextShadow() };
        view.Slide = new Slide { Design = new DesignPage([text]), Lines = [text.Text] };
        frame = render.Capture();
        Assert.True(Render.CountNot(frame, blue) > 50);
        for (var x = 0; x < 320; x += 3)
        {
            Assert.Equal(blue, Render.Pixel(frame, x, 100));
        }

        Assert.False(view.Overflows(view.Slide, Blue, new Size(1920, 1080)));
    });

    [Fact]
    public Task Own_slides_are_added_to_the_schedule_and_changed() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        await h.Vm.AddDesignCommand.ExecuteAsync(null);
        Assert.Empty(h.Vm.ScheduleItems);
        h.Dialogs.DesignEdit = e => e.AddTextCommand.Execute(null);
        await h.Vm.AddDesignCommand.ExecuteAsync(null);
        var item = Assert.IsType<DesignItem>(Assert.Single(h.Vm.ScheduleItems));
        h.Vm.SelectedScheduleItem = item;
        h.Dialogs.DesignEdit = e =>
        {
            e.Title = "Notices";
            e.AddPageCommand.Execute(null);
            e.Timing.IsTimed = true;
        };
        await h.Vm.EditScheduleItemCommand.ExecuteAsync(null);
        Assert.Equal(("Notices", 2, 8), (item.Title, item.Pages.Count, item.AdvanceSeconds));
        Assert.Equal(2, h.Vm.Preview.Slides.Count);
    });
}
