using Cantibeam.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.App.Services;

/// <summary>
/// Puts the main window's parts together. Each part gets what it needs through its constructor; disposing
/// the composition disposes the parts it made (the view model first), but not the services and dialogs
/// it was given.
/// </summary>
public sealed class AppComposition : IDisposable
{
    private readonly ServiceProvider _provider;

    private AppComposition(ServiceProvider provider) => _provider = provider;

    public MainWindowViewModel ViewModel => _provider.GetRequiredService<MainWindowViewModel>();

    public T Get<T>()
        where T : notnull => _provider.GetRequiredService<T>();

    public static AppComposition Create(AppServices services, IDialogService dialogs)
    {
        var collection = new ServiceCollection();
        collection.AddSingleton(services);
        collection.AddSingleton(dialogs);
        collection.AddSingleton<ProblemList>();
        collection.AddSingleton<ScheduleDocument>();
        collection.AddSingleton<LiveController>();
        collection.AddSingleton<NetworkServers>();
        collection.AddSingleton<AiWorkflows>();
        collection.AddSingleton<MainWindowViewModel>();
        return new AppComposition(collection.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true }));
    }

    public void Dispose() => _provider.Dispose();
}
