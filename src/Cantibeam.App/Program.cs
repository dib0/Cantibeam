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
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
