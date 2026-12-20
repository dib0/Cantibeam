using Avalonia.Controls;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class SongDetailsWindow : Window
{
    public SongDetailsWindow() => InitializeComponent();

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        // No more questions to the AI service once nobody sees the answers.
        (DataContext as SongDetailsViewModel)?.AskCommand.Cancel();
        base.OnClosed(e);
    }
}
