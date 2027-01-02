using Cantibeam.App.Services;
using Cantibeam.Core.Bible;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

public sealed class ScriptureListenerTests
{
    private static readonly Bible English = new("English", "en.xml",
    [
        new BibleBook(19, "Psalms", "Ps", [new BibleChapter(23, [new BibleVerse(1, "The Lord is my shepherd."), new BibleVerse(2, "He makes me lie down.")])]),
        new BibleBook(43, "John", "Jn",
        [
            new BibleChapter(3, [new BibleVerse(16, "For God so loved the world."), new BibleVerse(17, "For God did not send his Son."), new BibleVerse(18, "Whoever believes.")]),
        ]),
    ]);

    [Fact]
    public void References_written_in_running_text_are_found()
    {
        Assert.Equal(["John 3:16", "Psalms 23", "John 3:16-18"],
            BibleReferenceParser.FindInText(English, "As John 3:16 says, and Psalm 23. Read john 3.16 again, then John 3:16-18 and John 3: 16."));
        // Ordinary words before numbers, prefixes of book names, verses that do not exist: nothing.
        Assert.Empty(BibleReferenceParser.FindInText(English, "I am 3 times, at 10:30, Jo 3:16, John 4:1, John 3:99"));
        Assert.Empty(BibleReferenceParser.FindInText(English, string.Empty));
    }

    [Fact]
    public Task Spoken_references_are_listed_newest_first_and_checked_against_the_Bible() => UI.Run(async () =>
    {
        var asked = new List<string>();
        var replies = new Queue<Func<IReadOnlyList<string>>>(
        [
            () => ["John 3:17", "Hezekiah 1:1", "John 9:1", "nonsense", "Psalm 23:1"],
            () => throw new Ai.AiException("Busy"),
        ]);
        var microphone = new LiveCaptionsTests.FakeMicrophone();
        using var listener = new ScriptureListener(new SharedMicrophone(microphone, (_, _) => Task.FromResult(string.Empty)), () => English, (text, _) =>
        {
            asked.Add(text);
            return Task.FromResult(replies.Dequeue()());
        });

        listener.Start();
        Assert.True(listener.IsOn);
        Assert.Equal("Listening for Bible references...", listener.Status);

        listener.OnHeard("As it says in John 3:16, God loves");
        listener.OnHeard("   ");
        Assert.Equal(["John 3:16"], listener.References);
        Assert.Empty(asked); // every second piece
        listener.OnHeard("chapter three verse seventeen and the twenty-third psalm");
        await listener.Detecting;
        Assert.Equal("As it says in John 3:16, God loves chapter three verse seventeen and the twenty-third psalm", Assert.Single(asked));
        Assert.Equal(["Psalms 23:1", "John 3:17", "John 3:16"], listener.References);

        // Heard again: moves to the top. A failing service says so and listening goes on.
        listener.OnHeard("John 3:16 once more");
        listener.OnHeard("and again");
        await listener.Detecting;
        Assert.Equal("John 3:16", listener.References[0]);
        Assert.Equal(3, listener.References.Count);
        Assert.Equal("Bible references could not be found: Busy", listener.Status);
        Assert.True(listener.IsOn);

        for (var i = 0; i < 12; i++)
        {
            listener.OnHeard(i % 2 == 0 ? "Psalm 23:2" : "John 3:18");
        }

        Assert.True(listener.References.Count <= ScriptureListener.MaxReferences);
        listener.Stop();
        Assert.False(listener.IsOn);
        Assert.Equal(string.Empty, listener.Status);
    });

    [Fact]
    public Task The_window_turns_listening_on_and_a_heard_reference_opens_its_passage() => UI.Run(async () =>
    {
        using var h = await ViewModels.MainHarness.CreateAsync();
        var vm = h.Vm;
        var microphone = new LiveCaptionsTests.FakeMicrophone();
        vm.Scripture = new ScriptureListener(new SharedMicrophone(microphone, (_, _) => Task.FromResult("Turn to John 3:16")) { ChunkSeconds = 1 }, () => English, null);

        vm.ToggleScriptureCommand.Execute(null);
        Assert.False(vm.Scripture.IsOn);
        Assert.StartsWith("Listening for Bible references needs", vm.StatusText, StringComparison.Ordinal);

        h.Settings.AiProvider = AiProvider.Custom;
        h.Settings.AiBaseUrl = "http://127.0.0.1:9/v1/";
        h.Settings.AiModel = "test";
        vm.ToggleScriptureCommand.Execute(null);
        Assert.True(vm.Scripture.IsOn);
        microphone.Speak(1);
        await vm.Scripture.Speech.WhenIdle();
        UI.Pump();
        Assert.Equal(["John 3:16"], vm.Scripture.References);
        Assert.False(vm.Captions.IsOn); // nothing is shown on the projector

        vm.UseHeardReferenceCommand.Execute("John 3:16");
        Assert.Equal("John 3:16", vm.Bible.ReferenceText);
        vm.UseHeardReferenceCommand.Execute(null);
        Assert.Equal("John 3:16", vm.Bible.ReferenceText);

        vm.ToggleScriptureCommand.Execute(null);
        Assert.False(vm.Scripture.IsOn);
    });
}
