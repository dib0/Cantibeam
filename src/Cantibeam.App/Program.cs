using Avalonia;

namespace Cantibeam.App;

// Not covered: starts the real desktop application.
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var paths = Core.Storage.AppPaths.Resolve();
        Services.StartupTrace.Begin(paths.LogsDirectory, Console.Error);
        Services.StartupTrace.Step("Data folder: " + paths.Root);

        // Already running on this data folder: hand over the arguments (a schedule to open) and stop.
        using var instance = Services.SingleInstance.Claim(paths.Root, args);
        if (instance is null)
        {
            Services.StartupTrace.Done("Cantibeam already runs on this data folder: handed over to it");
            return 0;
        }

        Services.SingleInstance.Current = instance;
        Services.StartupTrace.Step(Services.StartupTrace.WindowSystemStep);
        var builder = BuildAvaloniaApp();
        Avalonia.Logging.Logger.Sink = Services.StartupTrace.Sink(Avalonia.Logging.Logger.Sink);
        var exitCode = builder.StartWithClassicDesktopLifetime(args);
        if (Services.AppRestart.Requested)
        {
            // Let go of the data folder first, or the new start would hand over to this one and stop.
            instance.Dispose();
            Services.AppRestart.StartAgain();
        }

        return exitCode;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .AfterPlatformServicesSetup(_ => Services.StartupTrace.Step("Window system ready"))
            .AfterSetup(_ => Services.StartupTrace.Step("Application set up"))
            .LogToTrace();
}
