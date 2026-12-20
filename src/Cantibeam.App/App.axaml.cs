using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Cantibeam.App.Services;
using Cantibeam.App.Views;

namespace Cantibeam.App;

public partial class App : Application
{
    public override void Initialize()
    {
        StartupTrace.Step("Loading the application styles");
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            StartupTrace.Step("Loading the translations");
            Loc.Initialise(Loc.ReadLanguageSetting());
            ErrorHandling.Install(new Core.Diagnostics.ErrorLog(Core.Storage.AppPaths.Resolve().LogsDirectory), Avalonia.Threading.Dispatcher.UIThread);
            Core.CoreText.Translate = Loc.T;
            StartupTrace.Step("Creating the main window");
            var window = new MainWindow(desktop.Args ?? []);
            window.RestorePlacement();
            desktop.MainWindow = window;
            StartupTrace.Step("Opening the main window");
        }

        base.OnFrameworkInitializationCompleted();
    }
}
