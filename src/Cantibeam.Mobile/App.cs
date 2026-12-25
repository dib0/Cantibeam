using Cantibeam.Mobile.Ui;
using Microsoft.AspNetCore.Components.WebView.Maui;

namespace Cantibeam.Mobile;

/// <summary>The app: one window with one page.</summary>
public sealed class App : Application
{
    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(new MainPage()) { Title = "Cantibeam" };
        // Out of sight and back again: the app lock counts the time between the two.
        window.Stopped += (_, _) => PhonePlatform.Background();
        window.Resumed += (_, _) => PhonePlatform.Foreground();
        return window;
    }
}

/// <summary>The app's only page: a web view that shows the pages of Cantibeam.Mobile.Ui.</summary>
public sealed class MainPage : ContentPage
{
    public MainPage()
    {
        // The colour of the pages, so nothing flashes white while the web view starts.
        BackgroundColor = Color.FromArgb("#090b13");
        var view = new BlazorWebView { HostPage = "wwwroot/index.html" };
        view.RootComponents.Add(new RootComponent { Selector = "#app", ComponentType = typeof(Routes) });
        Content = view;
    }
}
