using Cantibeam.Mobile.Ui.Services;
using Microsoft.Extensions.Logging;

namespace Cantibeam.Mobile;

/// <summary>Puts the app together: the web view for the pages, and what the pages need from the phone.</summary>
public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
        // One of each for the whole app: the link with the portal outlives every page.
        builder.Services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromSeconds(30) });
        builder.Services.AddSingleton<IMobilePlatform, PhonePlatform>();
        builder.Services.AddSingleton<MobileText>();
        builder.Services.AddSingleton<MobileSession>();
        builder.Services.AddSingleton<ChatSession>();
        builder.Services.AddSingleton<MobileNews>();
        builder.Services.AddSingleton<AppLock>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
