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
            CaptionBand.Bind(IsVisibleProperty, new Avalonia.Data.Binding { Source = false });
            View.FadeMilliseconds = 0;
            View.Bind(Controls.SlideView.NextSlideProperty, new Avalonia.Data.Binding("Live.NextSlide"));
            View.Bind(Controls.SlideView.ShowChordsProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageShowChords)));
            View.Bind(Controls.SlideView.ChordTransposeProperty, new Avalonia.Data.Binding("Stage.Transpose"));
            View.Bind(Controls.SlideView.WholeNextSlideProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageShowWholeNext)));
            View.Bind(Controls.SlideView.StageTextScaleProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageTextScale)));
            View.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageShowLyrics)));
            StageBar.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageShowLyrics)));
            StageClockPanel.Bind(IsVisibleProperty, new Avalonia.Data.Binding("!" + nameof(ViewModels.MainWindowViewModel.StageShowLyrics)));
            StageProjector.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(ViewModels.MainWindowViewModel.StageShowProjector)));
            StageMessage.Bind(IsVisibleProperty, new Avalonia.Data.Binding("Stage.HasMessage"));
            SizeChanged += (_, e) => ScaleStageText(e.NewSize);
        }
        else
        {
            WebPage.Bind(Controls.WebPageView.AddressProperty, new Avalonia.Data.Binding("Live.CurrentSlide.WebAddress") { FallbackValue = null });
            WebPage.Bind(Controls.WebPageView.IsCoveredProperty, new Avalonia.Data.Binding("LiveControl.IsPictureCovered"));
            Notices.Bind(IsVisibleProperty, new Avalonia.Data.Binding("!LiveControl.AreNoticesHidden"));
            SizeChanged += (_, e) => CaptionText.FontSize = Math.Max(14, e.NewSize.Height / 18);
            CaptionBand.Bind(MaxWidthProperty, new Avalonia.Data.Binding("Bounds.Width") { Source = this, Converter = new Avalonia.Data.Converters.FuncValueConverter<double, double>(w => w * 0.9) });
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
        ((Panel)window.WebPage.Parent!).Children.Remove(window.WebPage); // Once is enough, or its sound plays twice.
        window.View.Bind(Controls.SlideView.SlideThemeProperty, new Avalonia.Data.Binding("Output2.Theme"));
        window.View.Bind(Controls.SlideView.IsBlackProperty, new Avalonia.Data.Binding("Output2.IsBlack"));
        window.View.Bind(Controls.SlideView.HideTextProperty, new Avalonia.Data.Binding("Output2.HideText"));
        window.View.Bind(Controls.SlideView.ShowLogoProperty, new Avalonia.Data.Binding("Output2.ShowLogo"));
        return window;
    }

    /// <summary>
    /// The picture such a window would show on a screen of this size, for an NDI source: the same controls, taken out
    /// of a window that is never opened. A web page is a native window of its own and cannot be in it.
    /// </summary>
    public static Panel PictureFor(Core.Settings.NdiSource source, ViewModels.MainWindowViewModel viewModel, Avalonia.Size size)
    {
        var window = source.Picture switch
        {
            Core.Settings.NdiPicture.Stage => new ProjectorWindow(stage: true),
            Core.Settings.NdiPicture.Output2 => ForOutput2(),
            _ => new ProjectorWindow(stage: false),
        };
        (window.WebPage.Parent as Panel)?.Children.Remove(window.WebPage);
        var content = (Control)window.Content!;
        window.Content = null;
        window.View.IsTransparent = source.Transparent;
        if (window.IsStage)
        {
            window.ScaleStageText(size);
        }
        else if (source.ReplacesScreen)
        {
            window.CaptionText.FontSize = Math.Max(14, size.Height / 18);
            window.CaptionBand.MaxWidth = size.Width * 0.9;
        }
        else
        {
            window.CaptionBand.Bind(IsVisibleProperty, new Avalonia.Data.Binding { Source = false });
        }

        window.Close();
        return new Panel
        {
            Width = size.Width,
            Height = size.Height,
            Background = source.Transparent ? Avalonia.Media.Brushes.Transparent : Avalonia.Media.Brushes.Black,
            IsHitTestVisible = false,
            DataContext = viewModel,
            Children = { content },
        };
    }

    // The clock and the message grow with the screen, like the lyrics: readable from the back of the stage.
    private void ScaleStageText(Avalonia.Size size)
    {
        var height = size.Height;
        var barSize = Math.Max(14, height / 22);
        StageClock.FontSize = barSize;
        StageItemTime.FontSize = barSize;
        StageServiceTime.FontSize = barSize;
        StageStopwatch.FontSize = barSize;
        StageMessageText.FontSize = Math.Max(16, height / 16);
        StageBigClock.FontSize = Math.Max(32, height / 4);
        StageBigItemTime.FontSize = Math.Max(20, height / 10);
        StageBigServiceTime.FontSize = Math.Max(20, height / 10);
        StageBigStopwatch.FontSize = Math.Max(20, height / 10);
        StageProjector.Width = size.Width / 4;
        StageProjector.Height = size.Width / 4 * 9 / 16;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        Cursor = WindowState == WindowState.FullScreen ? new Cursor(StandardCursorType.None) : Cursor.Default;
    }
}
