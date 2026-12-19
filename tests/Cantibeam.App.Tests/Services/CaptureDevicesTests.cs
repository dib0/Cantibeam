using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

public sealed class CaptureDevicesTests
{
    [Fact]
    public void Cameras_are_listed_without_failing_when_there_are_none()
    {
        Assert.NotNull(CaptureDevices.List());

        // On Windows a camera needs VLC's DirectShow plugin, which the build copies next to the program.
        // Elsewhere there is no such plugin to miss.
        Assert.Null(CaptureDevices.CameraProblem());
        var plugins = Directory.CreateTempSubdirectory("plugins");
        try
        {
            if (OperatingSystem.IsWindows())
            {
                Assert.StartsWith("This copy of Cantibeam cannot open cameras", CaptureDevices.CameraProblem(plugins.FullName), StringComparison.Ordinal);
            }

            File.WriteAllText(Path.Combine(plugins.FullName, "libdshow_plugin.dll"), string.Empty);
            Assert.Null(CaptureDevices.CameraProblem(plugins.FullName));
        }
        finally
        {
            plugins.Delete(recursive: true);
        }

        var dev = Directory.CreateTempSubdirectory("dev");
        try
        {
            File.WriteAllText(Path.Combine(dev.FullName, "video1"), string.Empty);
            File.WriteAllText(Path.Combine(dev.FullName, "video0"), string.Empty);
            File.WriteAllText(Path.Combine(dev.FullName, "audio0"), string.Empty);
            Assert.Equal([Path.Combine(dev.FullName, "video0"), Path.Combine(dev.FullName, "video1")], CaptureDevices.Linux(dev.FullName));
            Assert.Empty(CaptureDevices.Linux(Path.Combine(dev.FullName, "missing")));
        }
        finally
        {
            dev.Delete(recursive: true);
        }
    }

    [Fact]
    public Task A_camera_that_is_not_there_does_not_stop_the_show() => UI.Run(async () =>
    {
        using var playback = new MediaPlayback { NoAudio = true, AudioOutput = "adummy" };
        playback.Play(Cantibeam.Core.Themes.CaptureDevice.Source("No such camera"));
        Assert.Equal("capture:No such camera", playback.CurrentPath);
        await playback.WhenIdle();
        playback.Stop();
        Assert.Null(playback.CurrentPath);
    });
}
