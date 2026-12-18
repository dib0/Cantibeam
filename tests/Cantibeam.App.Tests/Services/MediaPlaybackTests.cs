using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

/// <summary>Plays real files with the VLC libraries the program ships on Windows.</summary>
public sealed class MediaPlaybackTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-media-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // VLC may hold a file for a moment after stopping; the temp folder is cleaned up eventually.
        }
    }

    [Fact]
    public Task A_missing_file_says_so_and_nothing_plays() => UI.Run(() =>
    {
        using var playback = new MediaPlayback();
        playback.TogglePause();
        playback.Play(Path.Combine(_dir, "gone.mp4"));
        Assert.Equal("The file gone.mp4 was not found.", playback.UnavailableReason);
        Assert.False(playback.IsPlaying);
        Assert.Null(playback.Frame);
        playback.Position = 0.5;
        playback.Volume = 50;
        playback.Stop();
        Assert.Null(playback.CurrentPath);
        Assert.Equal("0:00 / 0:00", playback.TimeText);
    });

    [Fact]
    public Task A_picture_plays_as_video_frames_and_can_be_paused_and_stopped() => UI.Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "VLC ships with Cantibeam only on Windows; elsewhere it comes from the system.");
        var picture = TestFiles.Png(Path.Combine(_dir, "picture.png"), 2400, 200);
        using var playback = new MediaPlayback { NoAudio = true };
        var frames = 0;
        playback.FrameReady += (_, _) => frames++;
        playback.Volume = 30;
        playback.Play(picture);
        Assert.Null(playback.UnavailableReason);
        Assert.Equal(picture, playback.CurrentPath);
        playback.Play(picture); // Already playing: nothing happens.

        await UI.WaitFor(() => playback.Frame is not null && frames > 0, 20000, "the first video frame");
        Assert.Equal(1920, playback.Frame!.PixelSize.Width);
        await UI.WaitFor(() => playback.IsPlaying, 20000, "playing");

        playback.TogglePause();
        await UI.WaitFor(() => !playback.IsPlaying, 10000, "paused");
        playback.TogglePause();
        await UI.WaitFor(() => playback.IsPlaying, 10000, "playing again");
        playback.Position = 0.5;
        playback.Position = 0.5;

        // Stopping does not wait for VLC on the UI thread; VLC stops in the background.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        playback.Stop();
        Assert.True(watch.ElapsedMilliseconds < 250, $"Stop took {watch.ElapsedMilliseconds} ms on the UI thread.");
        Assert.Null(playback.Frame);
        Assert.False(playback.IsPlaying);
        await playback.WhenIdle();
        UI.Pump();
        Assert.False(playback.IsPlaying);
        Assert.Null(playback.Frame);
        Assert.Equal("0:00 / 0:00", playback.TimeText);
        playback.Dispose();
        playback.Dispose();
    });

    [Fact]
    public Task A_hung_player_is_replaced_and_plays_on() => UI.Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "VLC ships with Cantibeam only on Windows; elsewhere it comes from the system.");
        var picture = TestFiles.Png(Path.Combine(_dir, "hang.png"), 320, 180);
        using var playback = new MediaPlayback { NoAudio = true, HangLimit = TimeSpan.FromSeconds(1) };
        var restarted = 0;
        playback.Restarted += (_, _) => restarted++;
        playback.Play(picture);
        await UI.WaitFor(() => playback.Frame is not null, 20000, "the first video frame");

        // A call that never comes back, as libvlc's Stop does on some files; what is queued after it waits.
        using var release = new ManualResetEventSlim();
        playback.Enqueue(_ => release.Wait(TestContext.Current.CancellationToken));
        var droppedRan = false;
        playback.Enqueue(_ => droppedRan = true);

        await UI.WaitFor(() => restarted == 1, 20000, "the hung player to be replaced");
        Assert.Equal(picture, playback.CurrentPath);
        await UI.WaitFor(() => playback.Frame is not null, 20000, "video from the new player");

        // The hung call ending later changes nothing; what was queued for the old player is dropped.
        release.Set();
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(droppedRan);
        Assert.Equal(1, restarted);
        playback.Stop();
        await playback.WhenIdle();
    });

    [Fact]
    public Task Sound_reports_its_time_reaches_the_end_and_can_loop() => UI.Run(async () =>
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "VLC ships with Cantibeam only on Windows; elsewhere it comes from the system.");
        var sound = TestFiles.Wav(Path.Combine(_dir, "tone.wav"));
        // VLC's dummy sound output plays in real time without a sound device, which CI machines lack.
        using var playback = new MediaPlayback { Volume = 0, AudioOutput = "adummy" };
        playback.Play(sound);
        await UI.WaitFor(() => playback.IsPlaying, 20000, "playing");
        await UI.WaitFor(() => !playback.IsPlaying, 20000, "the end of the sound");
        Assert.Matches(@"^\d:\d\d / \d:\d\d$", playback.TimeText);

        // At the end, play starts again from the beginning.
        playback.TogglePause();
        await UI.WaitFor(() => playback.IsPlaying, 20000, "playing again");

        playback.Loop = true;
        await Task.Delay(2500, TestContext.Current.CancellationToken);
        UI.Pump();
        Assert.Equal(sound, playback.CurrentPath);
        playback.Stop();
    });

    [Fact]
    public void A_fade_out_lowers_the_volume_in_steps_to_silence()
    {
        Assert.Equal([75, 50, 25, 0], MediaPlayback.FadeSteps(100, 160));
        Assert.Equal([0], MediaPlayback.FadeSteps(80, 10));
        Assert.Equal(25, MediaPlayback.FadeSteps(100, 1000).Count);
        using var playback = new MediaPlayback { FadeOutMilliseconds = 500 };
        playback.Stop();
        Assert.Null(playback.CurrentPath);
    }
}
