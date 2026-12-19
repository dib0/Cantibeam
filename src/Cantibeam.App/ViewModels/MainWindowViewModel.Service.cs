using Cantibeam.App.Services;
using Cantibeam.Core.Schedules;
using CommunityToolkit.Mvvm.Input;

namespace Cantibeam.App.ViewModels;

// Around the service: sheet music on the projector, questions from the congregation and recording the sound.
public sealed partial class MainWindowViewModel
{
    // ---- Sheet music ----

    private static readonly FileFilter SheetFilter = new(Loc.T("Sheet music"), "*.pdf", "*.png", "*.jpg", "*.jpeg", "*.webp");

    private bool IsSongSelected() => SelectedScheduleItem is SongItem;

    /// <summary>Whether the selected song shows its sheet music, for the check mark in the menu.</summary>
    public bool IsSheetMusicShown => SelectedScheduleItem is SongItem { ShowSheetMusic: true };

    /// <summary>Shows the sheet music of the selected song instead of its words, or the words again; asks for a file when the song has none.</summary>
    [RelayCommand(CanExecute = nameof(IsSongSelected))]
    private async Task ToggleSheetMusicAsync()
    {
        if (SelectedScheduleItem is not SongItem song)
        {
            return;
        }

        if (song.ShowSheetMusic)
        {
            EditSheet(song, song.SheetMusic, show: false);
        }
        else if (song.SheetMusic is { } known && File.Exists(known))
        {
            EditSheet(song, known, show: true);
        }
        else if (await _services.Songs.SheetMusicAsync(song.Song.SyncId) is { } stored && Path.Combine(_services.Paths.SheetMusicDirectory, stored) is var file && File.Exists(file))
        {
            EditSheet(song, file, show: true);
        }
        else
        {
            await ChooseSheetAsync(song);
        }
    }

    /// <summary>Chooses the sheet music of the selected song; the library keeps a copy for the next time.</summary>
    [RelayCommand(CanExecute = nameof(IsSongSelected))]
    private Task ChooseSheetMusicAsync() => SelectedScheduleItem is SongItem song ? ChooseSheetAsync(song) : Task.CompletedTask;

    private async Task ChooseSheetAsync(SongItem song)
    {
        if (await _dialogs.OpenFileAsync(Loc.T("Choose the sheet music"), SheetFilter) is not { } source)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(_services.Paths.SheetMusicDirectory);
            var name = Guid.NewGuid().ToString("N") + Path.GetExtension(source).ToLowerInvariant();
            var copy = Path.Combine(_services.Paths.SheetMusicDirectory, name);
            await Task.Run(() => File.Copy(source, copy));
            var old = await _services.Songs.SheetMusicAsync(song.Song.SyncId);
            if (!await _services.Songs.SetSheetMusicAsync(song.Song.SyncId, name))
            {
                // Not a song of this library: the copy belongs to the schedule only.
                old = null;
            }

            // The earlier copy stays as long as an item in this schedule shows it.
            if (old is { Length: > 0 } && Path.Combine(_services.Paths.SheetMusicDirectory, old) is var before && ScheduleItems.OfType<SongItem>().All(s => s.SheetMusic != before))
            {
                File.Delete(before);
            }

            EditSheet(song, copy, show: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ReportProblem(Loc.F("The sheet music could not be copied: {0}", ex.Message), song);
        }
    }

    private void EditSheet(SongItem song, string? file, bool show)
    {
        var before = (song.SheetMusic, song.ShowSheetMusic, song.SheetPages);
        var after = (file, show, file == song.SheetMusic ? song.SheetPages : []);
        Document.Edit(song,
            () => (song.SheetMusic, song.ShowSheetMusic, song.SheetPages) = before,
            () => (song.SheetMusic, song.ShowSheetMusic, song.SheetPages) = after);
        OnPropertyChanged(nameof(IsSheetMusicShown));
        PreparePresentations();
    }

    // ---- Questions ----

    /// <summary>The questions sent from phones.</summary>
    public QuestionsViewModel Questions { get; }

    [RelayCommand]
    private Task ShowQuestionsAsync() => _dialogs.ShowQuestionsAsync(Questions);

    private void ShowQuestion(Question question)
    {
        var item = new TextItem(Loc.T("Question"), question.Text) { Heading = question.Name.Length > 0 ? question.Name : null };
        LiveControl.Show(item, item.BuildSlides(SlideOptions()), ThemeFor(item), 0);
    }

    private void AddQuestionInvitation(string address) =>
        AddItem(new TextItem(Loc.T("Questions"), Loc.T("Scan the code with your phone to send your question.")) { Heading = Loc.T("Do you have a question?"), Link = address });

    // ---- Recording ----

    /// <summary>Records the sound of the service.</summary>
    public RecordingViewModel Recording { get; }
}
