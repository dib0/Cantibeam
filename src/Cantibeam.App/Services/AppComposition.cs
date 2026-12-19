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

    /// <param name="portalHandler">Sends the portal's requests; tests pass a fake. Null for the network.</param>
    /// <param name="updateHandler">Sends the update check to GitHub; tests pass a fake. Null for the network.</param>
    /// <param name="streamDecks">Finds a Stream Deck; tests pass a fake. Null looks on USB.</param>
    /// <param name="midi">The MIDI inputs; tests pass a fake. Null uses the system's.</param>
    /// <param name="signals">Sends signals; tests pass a fake. Null sends them for real.</param>
    /// <param name="recorder">Records the sound; tests pass a fake. Null records for real.</param>
    public static AppComposition Create(AppServices services, IDialogService dialogs, HttpMessageHandler? portalHandler = null, HttpMessageHandler? updateHandler = null,
        StreamDeck.IStreamDeckFinder? streamDecks = null, Midi.IMidiInputs? midi = null, ISignalSender? signals = null, IServiceRecorder? recorder = null)
    {
        var collection = new ServiceCollection();
        collection.AddSingleton(services);
        collection.AddSingleton(dialogs);
        collection.AddSingleton<ProblemList>();
        collection.AddSingleton<ScheduleDocument>();
        collection.AddSingleton<LiveController>();
        collection.AddSingleton<NetworkServers>();
        collection.AddSingleton<AiWorkflows>();
        collection.AddSingleton(_ => new PortalConnection(services, portalHandler));
        collection.AddSingleton(_ => new UpdateChecker(updateHandler));
        collection.AddSingleton<ISignalSender>(_ => signals ?? new SignalSender(() => services.Settings.MidiOutputDevice));
        collection.AddSingleton(_ => recorder ?? new VlcServiceRecorder());
        collection.AddSingleton<MainWindowViewModel>();
        collection.AddSingleton(streamDecks ?? new StreamDeck.HidStreamDeckFinder());
        collection.AddSingleton<StreamDeck.StreamDeckController>();
        collection.AddSingleton(midi ?? new Midi.WinMmMidiInputs());
        collection.AddSingleton<Midi.MidiController>();
        return new AppComposition(collection.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true }));
    }

    public void Dispose() => _provider.Dispose();
}
