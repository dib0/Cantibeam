using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;

namespace Cantibeam.App.Tests.ViewModels;

/// <summary>A main window view model on temporary data, with scripted dialogs and a fake projector.</summary>
internal sealed class MainHarness : IDisposable
{
    private MainHarness(TestData data)
    {
        Data = data;
        Composition = AppComposition.Create(data.Services, Dialogs, Portal, GitHub, StreamDecks, Midi, Signals, Recorder);
        Vm = Composition.ViewModel;
        Vm.AttachProjector(Projector);
    }

    public TestData Data { get; }

    public FakeDialogs Dialogs { get; } = new();

    public FakeProjector Projector { get; } = new();

    /// <summary>The portal the app talks to; not linked until a test links it.</summary>
    public FakePortal Portal { get; } = new();

    /// <summary>GitHub as the update check sees it; answers with no release until a test sets one.</summary>
    public FakeGitHub GitHub { get; } = new();

    /// <summary>The Stream Decks plugged in; none until a test plugs one in.</summary>
    public FakeStreamDeckFinder StreamDecks { get; } = new();

    public FakeMidiInputs Midi { get; } = new();

    /// <summary>The signals sent to lights and other programs.</summary>
    public FakeSignals Signals { get; } = new();

    public FakeRecorder Recorder { get; } = new();

    public AppComposition Composition { get; }

    public MainWindowViewModel Vm { get; }

    public Core.Settings.AppSettings Settings => Data.Services.Settings;

    public static async Task<MainHarness> CreateAsync() => new(await TestData.CreateAsync());

    /// <summary>Adds a song to the library and selects it in the library list.</summary>
    public async Task SelectLibrarySongAsync(string title)
    {
        await Vm.Library.RefreshAsync();
        Vm.Library.SelectedSong = Vm.Library.Results.Single(s => s.Title == title);
    }

    public async Task<Core.Songs.Song> AddSongToScheduleAsync(string title, string? lyrics = null)
    {
        var song = lyrics is null ? await Data.AddSongAsync(title) : await Data.AddSongAsync(title, lyrics);
        await SelectLibrarySongAsync(title);
        await Vm.AddSelectedSongCommand.ExecuteAsync(null);
        return song;
    }

    public void Dispose()
    {
        // As when the window closes: no more crash-recovery copies are written into the folder being deleted.
        Data.Services.Recovery.Close();
        Composition.Dispose();
        Data.Dispose();
        Portal.Dispose();
        GitHub.Dispose();
    }
}
