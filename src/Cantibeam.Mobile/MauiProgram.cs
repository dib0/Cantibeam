using Cantibeam.Mobile.Ui.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;

namespace Cantibeam.Mobile;

/// <summary>Puts the app together: the web view for the pages, and what the pages need from the phone.</summary>
public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>();
        builder.Services.AddMauiBlazorWebView();
#if IOS
        // A file another app opened in Cantibeam: while the app runs, and as what started it.
        builder.ConfigureLifecycleEvents(events => events.AddiOS(ios => ios
            .OpenUrl((_, url, _) => PhonePlatform.Opened(url))
            .SceneOpenUrl((_, contexts) =>
            {
                var taken = false;
                foreach (var context in contexts?.ToArray<UIKit.UIOpenUrlContext>() ?? [])
                {
                    taken |= PhonePlatform.Opened(context.Url);
                }

                return taken;
            })
            .SceneWillConnect((_, _, options) =>
            {
                // An app that was started in the ordinary way was handed nothing: iOS then gives no list at all.
                foreach (var context in options?.UrlContexts?.ToArray<UIKit.UIOpenUrlContext>() ?? [])
                {
                    PhonePlatform.Opened(context.Url);
                }
            })));
#endif
        // One of each for the whole app: the link with the portal outlives every page.
        // This limit is for calls that carry a file, which take long on a slow connection; an ordinary call is held
        // to MemberClient.MobileTimeout by the portal client.
        builder.Services.AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(30) });
        builder.Services.AddSingleton<IMobilePlatform, PhonePlatform>();
        builder.Services.AddSingleton<MobileText>();
        builder.Services.AddSingleton<MobileSession>();
        builder.Services.AddSingleton<ChatSession>();
        builder.Services.AddSingleton<MobileNews>();
        builder.Services.AddSingleton<RemoteControl>();
        builder.Services.AddSingleton<AppLock>();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
