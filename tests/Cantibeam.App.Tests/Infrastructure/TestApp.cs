using Avalonia;
using Avalonia.Headless;
using Cantibeam.App.Services;

[assembly: AvaloniaTestApplication(typeof(Cantibeam.App.Tests.TestApp))]

// One Avalonia application and UI thread for all tests: the real App with its styles is loaded once.
[assembly: AvaloniaTestIsolation(AvaloniaTestIsolationLevel.PerAssembly)]

// Started before the first test: code that draws pictures without a window needs it too.
[assembly: AssemblyFixture(typeof(Cantibeam.App.Tests.StartedApp))]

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

/// <summary>Starts the Avalonia application for the whole test run.</summary>
public sealed class StartedApp : IAsyncLifetime
{
    public async ValueTask InitializeAsync() => await UI.Run(() => { });

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
