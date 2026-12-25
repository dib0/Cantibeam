using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Controls;

/// <summary>
/// The live web page over the projector picture, in the browser of the system (WebView2, WKWebView or WebKit). The
/// browser is made when a page goes live and thrown away when something else does, so its sound stops with it. It
/// is a window of its own over the slide, so black and the logo hide it; its sound plays on, as with a video.
/// </summary>
public sealed class WebPageView : Decorator
{
    public static readonly StyledProperty<string?> AddressProperty = AvaloniaProperty.Register<WebPageView, string?>(nameof(Address));
    public static readonly StyledProperty<bool> IsCoveredProperty = AvaloniaProperty.Register<WebPageView, bool>(nameof(IsCovered));

    private bool _isAttached;

    /// <summary>Makes the browser for an address; tests, which have no browser, put their own here.</summary>
    internal static Func<string, Control> CreateBrowser { get; set; } = Browser;

    /// <summary>The page to show; null for none.</summary>
    public string? Address { get => GetValue(AddressProperty); set => SetValue(AddressProperty, value); }

    /// <summary>Whether a black screen, the logo or Hide content takes the page's place.</summary>
    public bool IsCovered { get => GetValue(IsCoveredProperty); set => SetValue(IsCoveredProperty, value); }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AddressProperty)
        {
            Show();
        }
        else if (change.Property == IsCoveredProperty)
        {
            Child?.IsVisible = !IsCovered;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        Show();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        Child = null;
    }

    private void Show()
    {
        Child = null;
        if (_isAttached && Address is { Length: > 0 } address)
        {
            var browser = CreateBrowser(address);
            browser.IsVisible = !IsCovered;
            Child = browser;
        }
    }

    // Not covered: needs the browser of the system, which tests and CI do not have.
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    private static NativeWebView Browser(string address)
    {
        var view = new NativeWebView();

        // Nothing is kept: no cookies or sign-ins of an earlier service, and none left for the next.
        view.EnvironmentRequested += (_, e) =>
        {
            switch (e)
            {
                case WindowsWebView2EnvironmentRequestedEventArgs windows:
                    windows.IsInPrivateModeEnabled = true;
                    windows.UserDataFolder = Path.Combine(Path.GetTempPath(), "cantibeam-web");
                    windows.AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required";
                    break;
                case AppleWKWebViewEnvironmentRequestedEventArgs apple:
                    apple.NonPersistentDataStore = true;
                    break;
                case GtkWebViewEnvironmentRequestedEventArgs gtk:
                    gtk.EphemeralDataManager = true;
                    break;
            }
        };

        // Nobody can close a pop-up on the projector, and a page must not open files or other programs.
        view.NewWindowRequested += (_, e) => e.Handled = true;
        view.NavigationStarted += (_, e) => e.Cancel = e.Request is { } to && to.Scheme is not ("http" or "https" or "about" or "data");
        if (WebItem.YouTubeId(address) is { } video)
        {
            var page = new LocalPage(YouTubePage(video));
            view.DetachedFromVisualTree += (_, _) => page.Dispose();
            view.Navigate(page.Address);
        }
        else
        {
            view.Navigate(new Uri(address));
        }

        return view;
    }

    /// <summary>A page with only the player of a YouTube video, over the whole screen and playing at once.</summary>
    public static string YouTubePage(string video) =>
        $$"""
        <!DOCTYPE html><html><head><meta name="referrer" content="strict-origin-when-cross-origin">
        <style>html,body{margin:0;height:100%;background:#000;overflow:hidden}iframe{width:100%;height:100%;border:0}</style></head>
        <body><iframe src="https://www.youtube-nocookie.com/embed/{{video}}?autoplay=1&rel=0&iv_load_policy=3" allow="autoplay; encrypted-media; fullscreen" referrerpolicy="strict-origin-when-cross-origin"></iframe></body></html>
        """;
}
