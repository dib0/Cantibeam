using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Cantibeam.App.Controls;

namespace Cantibeam.App.Tests.Views;

/// <summary>The notes for the operator over the preview and live pictures.</summary>
public sealed class NotesBoxTests
{
    [Fact]
    public Task Notes_stay_below_half_of_the_picture_and_fold_into_a_button() => UI.Run(() =>
    {
        var box = new NotesBox();
        var window = new Window { Width = 640, Height = 360, Content = box };
        window.Show();
        UI.Pump();
        Assert.False(box.IsVisible); // Nothing to show, nothing in the way.

        box.Text = string.Join('\n', Enumerable.Range(1, 60).Select(i => $"Line {i}"));
        UI.Pump();
        Assert.True(box.IsVisible);
        Assert.InRange(box.Bounds.Height, 100, 360 * 0.46);
        Assert.Equal(window.ClientSize.Height, box.Bounds.Bottom, 1);

        var buttons = box.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.GetType() == typeof(Button)).ToList();
        Assert.Single(buttons).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        UI.Pump();
        Assert.False(box.IsOpen);
        Assert.True(box.Bounds.Height < 50);
        box.Text = string.Empty;
        Assert.False(box.IsVisible);
        window.Close();
        return Task.CompletedTask;
    });
}
