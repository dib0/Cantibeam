using Cantibeam.App.Services;
using Cantibeam.App.Tests.ViewModels;
using Cantibeam.Core.Schedules;

namespace Cantibeam.App.Tests.Services;

public sealed class SongFollowerTests
{
    /// <summary>A recogniser that hears what the test says it hears: one answer for each piece of sound.</summary>
    private sealed class FakeRecognizer : IWordRecognizer
    {
        public List<IReadOnlyCollection<string>> Listened { get; } = [];

        public Queue<(string Text, bool Ended)> Answers { get; } = new();

        public int Heard { get; private set; }

        public bool Disposed { get; private set; }

        public void Listen(IReadOnlyCollection<string> words) => Listened.Add(words);

        public (string Text, bool Ended) Hear(short[] samples)
        {
            Heard++;
            return Answers.Count > 0 ? Answers.Dequeue() : (string.Empty, false);
        }

        public void Dispose() => Disposed = true;
    }

    private static Slide Lines(params string[] lines) => new() { Lines = lines };

    [Fact]
    public Task The_singing_is_followed_on_this_computer_and_moves_to_the_next_slide_once() => UI.Run(async () =>
    {
        var microphone = new LiveCaptionsTests.FakeMicrophone();
        var sent = 0;
        using var speech = new SharedMicrophone(microphone, (_, _) =>
        {
            sent++;
            return Task.FromResult(string.Empty);
        }) { ChunkSeconds = 1 };
        var recognizer = new FakeRecognizer();
        (string Library, string Model)? opened = null;
        using var follower = new SongFollower(speech, (library, model) =>
        {
            opened = (library, model);
            return recognizer;
        });
        var advanced = 0;
        follower.Advance += () => advanced++;

        follower.Follow(Lines("Amazing grace how sweet the sound", "that saved a wretch like me"), Lines("I once was lost but now am found"));
        follower.Start("C:/vosk", "C:/model");
        follower.Start("again", "again"); // already on
        Assert.True(follower.IsOn);
        await UI.WaitFor(() => follower.Status == "Following the singing.");
        Assert.Equal(("C:/vosk", "C:/model"), opened);
        Assert.True(speech.IsOn);
        Assert.Contains("wretch", Assert.Single(recognizer.Listened));

        // The recogniser gives all it heard since the last pause each time; only what is new counts.
        recognizer.Answers.Enqueue(("amazing grace", false));
        recognizer.Answers.Enqueue(("amazing grace how sweet the sound", false));
        recognizer.Answers.Enqueue(("amazing grace how sweet the sound that saved", true));
        recognizer.Answers.Enqueue(("a wretch", false));
        for (var i = 0; i < 4; i++)
        {
            microphone.Speak(1);
        }

        await UI.WaitFor(() => recognizer.Heard == 4 && advanced == 1);
        Assert.Equal(0, sent); // nothing went to the AI service

        // Until the next slide is on the screen nothing more is asked of the recogniser; then it knows the new words.
        microphone.Speak(1);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(4, recognizer.Heard);
        follower.Follow(Lines("I once was lost but now am found"), Lines("Was blind but now I see"));
        Assert.Contains("blind", recognizer.Listened[^1]);
        recognizer.Answers.Enqueue(("was blind but", false)); // the singing is ahead
        microphone.Speak(1);
        await UI.WaitFor(() => advanced == 2);

        // The last slide of a song, or anything that is not sung, is not followed.
        follower.Follow(Lines("Was blind but now I see"), null);
        follower.Follow(null, null);
        microphone.Speak(1);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(5, recognizer.Heard);

        follower.Stop();
        follower.Stop();
        await follower.Working;
        Assert.False(follower.IsOn);
        Assert.False(speech.IsOn);
        Assert.True(recognizer.Disposed);
        Assert.Equal(string.Empty, follower.Status);
    });

    [Fact]
    public Task A_library_or_microphone_that_does_not_open_stops_it_with_the_reason() => UI.Run(async () =>
    {
        var microphone = new LiveCaptionsTests.FakeMicrophone();
        using var speech = new SharedMicrophone(microphone, (_, _) => Task.FromResult(string.Empty));
        using var broken = new SongFollower(speech, (_, _) => throw new DllNotFoundException("no libvosk here"));
        broken.Start("a", "b");
        await broken.Working;
        UI.Pump();
        Assert.False(broken.IsOn);
        Assert.Equal("Following the singing could not start: no libvosk here", broken.Status);

        microphone.Fails = true;
        var recognizer = new FakeRecognizer();
        using var deaf = new SongFollower(speech, (_, _) => recognizer);
        deaf.Start("a", "b");
        await deaf.Working;
        UI.Pump();
        Assert.False(deaf.IsOn);
        Assert.Equal("The microphone could not be opened: No microphone", deaf.Status);
        Assert.True(recognizer.Disposed);

        // The real recogniser says what is missing in the folders it is given.
        var empty = Directory.CreateTempSubdirectory("cantibeam-vosk").FullName;
        try
        {
            Assert.Null(VoskWordRecognizer.FindLibrary(empty));
            Assert.Null(VoskWordRecognizer.FindLibrary(null));
            Assert.Null(VoskWordRecognizer.FindModel(empty));
            Assert.Throws<DllNotFoundException>(() => new VoskWordRecognizer(empty, empty));
            Directory.CreateDirectory(Path.Combine(empty, "vosk-model-small", "am"));
            Assert.Equal(Path.Combine(empty, "vosk-model-small"), VoskWordRecognizer.FindModel(empty));
            Assert.Equal(Path.Combine(empty, "vosk-model-small"), VoskWordRecognizer.FindModel(Path.Combine(empty, "vosk-model-small")));
        }
        finally
        {
            Directory.Delete(empty, recursive: true);
        }

        Assert.Equal("amazing grace", VoskWordRecognizer.Text("""{"partial" : "amazing [unk] grace"}""", "partial"));
        Assert.Equal(string.Empty, VoskWordRecognizer.Text("""{"text" : ""}""", "partial"));
        Assert.Equal(string.Empty, VoskWordRecognizer.Text("not json", "text"));
        Assert.Equal(string.Empty, VoskWordRecognizer.Text(null, "text"));
    });

    [Fact]
    public Task The_window_follows_only_a_song_that_is_live_and_never_past_its_last_slide() => UI.Run(async () =>
    {
        using var h = await MainHarness.CreateAsync();
        var vm = h.Vm;
        var microphone = new LiveCaptionsTests.FakeMicrophone();
        using var speech = new SharedMicrophone(microphone, (_, _) => Task.FromResult(string.Empty));
        var recognizer = new FakeRecognizer();
        vm.Singing = new SongFollower(speech, (_, _) => recognizer);

        // Without Vosk set up, the user is told what to choose.
        vm.ToggleSingingCommand.Execute(null);
        Assert.False(vm.Singing.IsOn);
        Assert.StartsWith("Following the singing needs the Vosk library", vm.StatusText, StringComparison.Ordinal);

        h.Settings.VoskLibraryFolder = "C:/vosk";
        h.Settings.VoskModelFolder = "C:/model";
        vm.InsertItem(new SongItem(new Core.Songs.Song { Title = "Grace", Lyrics = "Verse 1\nAmazing grace how sweet the sound\n\nVerse 2\nI once was lost but now am found" }), 0);
        vm.InsertItem(new TextItem("Notices", "Coffee after the service"), 1);
        vm.SelectedScheduleItem = vm.ScheduleItems[0];
        vm.GoLiveCommand.Execute(null);
        Assert.Equal(0, vm.Live.SelectedIndex);

        vm.ToggleSingingCommand.Execute(null);
        await UI.WaitFor(() => vm.Singing.Status == "Following the singing.");
        Assert.Contains("lost", recognizer.Listened[^1]);
        recognizer.Answers.Enqueue(("amazing grace how sweet the sound", false));
        microphone.Speak(1);
        await UI.WaitFor(() => vm.Live.SelectedIndex == 1);

        // On the last slide of the song nothing is followed: the next item is the operator's to show.
        recognizer.Answers.Enqueue(("i once was lost but now am found coffee after the service", false));
        var heard = recognizer.Heard;
        microphone.Speak(1);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        UI.Pump();
        Assert.Equal(heard, recognizer.Heard);
        Assert.Equal("Grace", vm.Live.Item?.Title);
        Assert.Equal(1, vm.Live.SelectedIndex);

        vm.ToggleSingingCommand.Execute(null);
        Assert.False(vm.Singing.IsOn);
    });
}
