using Avalonia;

namespace Cantibeam.App;

// Not covered: starts the real desktop application.
[System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Already running on this data folder: hand over the arguments (a schedule to open) and stop.
        using var instance = Services.SingleInstance.Claim(Core.Storage.AppPaths.Resolve().Root, args);
        if (instance is null)
        {
            return 0;
        }

        Services.SingleInstance.Current = instance;
        var exitCode = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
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
            .LogToTrace();
}
