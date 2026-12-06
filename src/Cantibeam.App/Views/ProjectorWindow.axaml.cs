using Avalonia.Controls;
using Avalonia.Input;

namespace Cantibeam.App.Views;

/// <summary>Borderless output window. Also used for the stage (confidence) view.</summary>
public partial class ProjectorWindow : Window
{
    public ProjectorWindow() : this(stage: false)
    {
    }

    public ProjectorWindow(bool stage)
    {
        InitializeComponent();
        if (stage)
        {
            Title = Services.Loc.T("Cantibeam Stage");
            View.StageMode = true;
            Notices.IsVisible = false;
            View.FadeMilliseconds = 0;
            View.Bind(Controls.SlideView.NextSlideProperty, new Avalonia.Data.Binding("Live.NextSlide"));
            View.Bind(Controls.SlideView.ShowChordsProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageShowChords)));
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        Cursor = WindowState == WindowState.FullScreen ? new Cursor(StandardCursorType.None) : Cursor.Default;
    }
}
