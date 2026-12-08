using Avalonia;
using Avalonia.Headless;
using Cantibeam.App.Services;

[assembly: AvaloniaTestApplication(typeof(Cantibeam.App.Tests.TestApp))]

// One Avalonia application and UI thread for all tests: the real App with its styles is loaded once.
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

namespace Cantibeam.App.Tests;

/// <summary>Builds the real <see cref="App"/> (styles, icons, themes) on the headless platform, drawn with Skia.</summary>
public static class TestApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
            .WithInterFont()
            .AfterSetup(_ =>
            {
                Loc.Initialise("en");
                Core.CoreText.Translate = Loc.T;
            });
}
