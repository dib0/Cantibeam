using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Cantibeam.App.Services;
using Cantibeam.App.Views;

namespace Cantibeam.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            Loc.Initialise(Loc.ReadLanguageSetting());
            ErrorHandling.Install(new Core.Diagnostics.ErrorLog(Core.Storage.AppPaths.Resolve().LogsDirectory), Avalonia.Threading.Dispatcher.UIThread);
            Core.CoreText.Translate = Loc.T;
            desktop.MainWindow = new MainWindow(desktop.Args ?? []);
        }

        base.OnFrameworkInitializationCompleted();
    }
}
