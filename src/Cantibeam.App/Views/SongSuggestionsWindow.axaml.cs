using Avalonia.Controls;
using Avalonia.Interactivity;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Views;

public partial class SongSuggestionsWindow : Window
{
    public SongSuggestionsWindow()
    {
        InitializeComponent();
        Opened += (_, _) => ThemeBox.Focus();
    }

    private void OnClose(object? sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        // No more questions to the AI service once nobody sees the answers.
        (DataContext as SongSuggestionsViewModel)?.SuggestCommand.Cancel();
        base.OnClosed(e);
    }
}
