using Avalonia.Controls;
using Avalonia.Input;

namespace Cantibeam.App.Views;

/// <summary>Borderless output window. Also used for the stage (confidence) view and for output 2.</summary>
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
            StageBar.IsVisible = true;
            StageMessage.Bind(IsVisibleProperty, new Avalonia.Data.Binding("Stage.HasMessage"));
            SizeChanged += (_, e) => ScaleStageText(e.NewSize.Height);
        }
    }

    /// <summary>Whether this window is the stage view.</summary>
    public bool IsStage => View.StageMode;

    /// <summary>Whether this window is output 2.</summary>
    public bool IsOutput2 { get; private set; }

    /// <summary>Output 2: the live slide with its own look; see <see cref="ViewModels.Output2ViewModel"/>.</summary>
    public static ProjectorWindow ForOutput2()
    {
        var window = new ProjectorWindow(stage: false) { Title = Services.Loc.T("Cantibeam Output 2"), IsOutput2 = true };
        window.View.Bind(Controls.SlideView.SlideThemeProperty, new Avalonia.Data.Binding("Output2.Theme"));
        window.View.Bind(Controls.SlideView.IsBlackProperty, new Avalonia.Data.Binding("Output2.IsBlack"));
        window.View.Bind(Controls.SlideView.HideTextProperty, new Avalonia.Data.Binding("Output2.HideText"));
        window.View.Bind(Controls.SlideView.ShowLogoProperty, new Avalonia.Data.Binding("Output2.ShowLogo"));
        return window;
    }

    // The clock and the message grow with the screen, like the lyrics: readable from the back of the stage.
    private void ScaleStageText(double height)
    {
        var size = Math.Max(14, height / 22);
        StageClock.FontSize = size;
        StageItemTime.FontSize = size;
        StageServiceTime.FontSize = size;
        StageMessageText.FontSize = Math.Max(16, height / 16);
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        Cursor = WindowState == WindowState.FullScreen ? new Cursor(StandardCursorType.None) : Cursor.Default;
    }
}
