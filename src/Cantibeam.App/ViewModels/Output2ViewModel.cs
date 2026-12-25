using System.ComponentModel;
using Cantibeam.Core.Settings;
using Cantibeam.Core.Themes;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.App.ViewModels;

/// <summary>
/// What output 2 shows: the live slide, with a theme of its own (such as Lower Third for a livestream) or the
/// projector's, and with Black screen and the logo either applied or only hiding the content.
/// </summary>
public sealed class Output2ViewModel : ObservableObject
{
    private readonly AppSettings _settings;
    private readonly Func<IEnumerable<Theme>> _themes;
    private readonly LiveController _live;

    public Output2ViewModel(AppSettings settings, Func<IEnumerable<Theme>> themes, LiveController live)
    {
        _settings = settings;
        _themes = themes;
        _live = live;
        live.PropertyChanged += OnLiveChanged;
        live.Deck.PropertyChanged += OnLiveChanged;
    }

    /// <summary>The theme of output 2: its own when one is chosen (and still exists), else the projector's.</summary>
    public Theme? Theme =>
        _settings.Output2ThemeName is { Length: > 0 } name && _themes().FirstOrDefault(t => t.Name == name) is { } own ? own : _live.Deck.Theme;

    public bool IsBlack => _settings.Output2FollowsBlack && _live.IsBlack;

    public bool ShowLogo => _settings.Output2FollowsBlack && _live.IsLogoShown;

    /// <summary>Hide content; when Black and the logo do not apply here, they hide only the content and leave the background.</summary>
    public bool HideText => _live.IsTextHidden || (!_settings.Output2FollowsBlack && (_live.IsBlack || _live.IsLogoShown));

    /// <summary>The settings or the themes changed.</summary>
    public void Refresh() => OnPropertyChanged(string.Empty);

    private void OnLiveChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SlideDeckViewModel.Theme) when ReferenceEquals(sender, _live.Deck):
                OnPropertyChanged(nameof(Theme));
                break;
            case nameof(LiveController.IsBlack) or nameof(LiveController.IsLogoShown) or nameof(LiveController.IsTextHidden) when ReferenceEquals(sender, _live):
                OnPropertyChanged(nameof(IsBlack));
                OnPropertyChanged(nameof(ShowLogo));
                OnPropertyChanged(nameof(HideText));
                break;
        }
    }
}
