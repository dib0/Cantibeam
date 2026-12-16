using System.Runtime.InteropServices;
using Cantibeam.App.Services;
using Cantibeam.App.Views;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

public sealed class LiveCaptionsTests
{
    /// <summary>A microphone that records what the test hands it.</summary>
    internal sealed class FakeMicrophone : IAudioCapture
    {
        public Action<short[]>? Samples { get; private set; }

        public string? Device { get; private set; }

        public bool Fails { get; set; }

        public int Stops { get; private set; }

        public void Start(string? device, Action<short[]> samples)
        {
            if (Fails)
            {
                throw new InvalidOperationException("No microphone");
            }

            Device = device;
            Samples = samples;
        }

        public void StopRecording() => Stops++;

        public void Dispose()
        {
        }

        /// <summary>Hands over seconds of a loud tone, or of silence.</summary>
        public void Speak(int seconds, bool loud = true) =>
            Samples!([.. Enumerable.Range(0, 16000 * seconds).Select(i => loud ? (short)(i % 2 == 0 ? 9000 : -9000) : (short)0)]);
    }

    [Fact]
    public Task Spoken_pieces_become_captions_and_silence_is_not_sent() => UI.Run(async () =>
    {
        var microphone = new FakeMicrophone();
        var sent = new List<byte[]>();
        var replies = new Queue<string>(["Good morning", "and welcome"]);
        using var captions = new LiveCaptions(microphone, (wav, _) =>
        {
            sent.Add(wav);
            return Task.FromResult(replies.Dequeue());
        }) { ChunkSeconds = 2 };
        Assert.False(captions.IsShown);

        captions.Start("USB mic");
        captions.Start("again"); // already on
        Assert.Equal("USB mic", microphone.Device);
        microphone.Speak(1);
        Assert.Empty(sent);
        microphone.Speak(1);
        await captions.WhenIdle();
        UI.Pump();
        Assert.Single(sent);
        Assert.Equal("Good morning", captions.Text);
        Assert.True(captions.IsShown);

        microphone.Speak(2, loud: false);
        await captions.WhenIdle();
        Assert.Single(sent);
        microphone.Speak(2);
        await captions.WhenIdle();
        UI.Pump();
        Assert.Equal("Good morning and welcome", captions.Text);

        captions.Stop();
        captions.Stop();
        Assert.Equal(1, microphone.Stops);
        Assert.Equal(string.Empty, captions.Text);
        microphone.Speak(2); // after stopping, nothing is sent
        await captions.WhenIdle();
        Assert.Equal(2, sent.Count);
    });

    [Fact]
    public Task A_service_error_or_a_missing_microphone_stops_captions_with_a_message() => UI.Run(async () =>
    {
        var microphone = new FakeMicrophone { Fails = true };
        var problems = new List<string>();
        using var captions = new LiveCaptions(microphone, (_, _) => throw new Cantibeam.Ai.AiException("Key not accepted")) { ChunkSeconds = 1 };
        captions.Problem += problems.Add;
        captions.Start(null);
        Assert.False(captions.IsOn);
        Assert.Equal("The microphone could not be opened: No microphone", problems.Single());

        microphone.Fails = false;
        captions.Start(null);
        microphone.Speak(1);
        await captions.WhenIdle();
        UI.Pump();
        Assert.False(captions.IsOn);
        Assert.Equal("Live captions stopped: Key not accepted", problems[^1]);
    });

    [Fact]
    public void The_default_microphone_opens_the_way_each_system_does_it()
    {
        Assert.Equal("wasapi://", VlcAudioCapture.Open(OSPlatform.Windows).Location);
        Assert.Equal("pulse://", VlcAudioCapture.Open(OSPlatform.Linux).Location);
        Assert.Equal("avaudiocapture://", VlcAudioCapture.Open(OSPlatform.OSX).Location);
    }

    [Fact]
    public Task Captions_are_turned_on_from_the_window_and_shown_on_the_projector_only() => UI.Run(async () =>
    {
        using var h = await ViewModels.MainHarness.CreateAsync();
        var vm = h.Vm;
        var microphone = new FakeMicrophone();
        vm.Captions = new LiveCaptions(microphone, (_, _) => Task.FromResult("Amen")) { ChunkSeconds = 1 };

        // Without a service that can recognise speech, the user is told what to choose.
        vm.ToggleCaptionsCommand.Execute(null);
        Assert.False(vm.Captions.IsOn);
        Assert.StartsWith("Live captions need", vm.StatusText, StringComparison.Ordinal);
        h.Settings.AiProvider = AiProvider.Claude;
        h.Settings.AiApiKeys["Claude"] = Cantibeam.Core.Security.ApiKeyProtector.Protect("sk-ant");
        vm.ToggleCaptionsCommand.Execute(null);
        Assert.False(vm.Captions.IsOn);

        h.Settings.AiProvider = AiProvider.Custom;
        h.Settings.AiBaseUrl = "http://127.0.0.1:9/v1/";
        h.Settings.AiModel = "test";
        var projector = new ProjectorWindow(stage: false) { DataContext = vm, Width = 640, Height = 360 };
        var stage = new ProjectorWindow(stage: true) { DataContext = vm, Width = 640, Height = 360 };
        projector.Show();
        stage.Show();
        try
        {
            vm.RunCommand(new RemoteCommand("captions"));
            Assert.True(vm.Captions.IsOn);
            Assert.Null(microphone.Device);
            microphone.Speak(1);
            await vm.Captions.WhenIdle();
            UI.Pump();
            Assert.True(Find.Named<Avalonia.Controls.Border>(projector, "CaptionBand").IsVisible);
            Assert.Equal("Amen", Find.Named<Avalonia.Controls.TextBlock>(projector, "CaptionText").Text);
            Assert.False(Find.Named<Avalonia.Controls.Border>(stage, "CaptionBand").IsVisible);
            Assert.Contains("captions", StreamDeckLayout.Actions);
            Assert.Contains(Cantibeam.App.ViewModels.ShortcutMap.Actions, a => a.Id == "captions" && a.Default == "Ctrl+Shift+C");

            vm.ToggleCaptionsCommand.Execute(null);
            UI.Pump();
            Assert.False(vm.Captions.IsOn);
            Assert.False(Find.Named<Avalonia.Controls.Border>(projector, "CaptionBand").IsVisible);
        }
        finally
        {
            projector.Close();
            stage.Close();
        }
    });
}
