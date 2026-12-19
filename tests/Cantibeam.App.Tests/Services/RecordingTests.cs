using System.Runtime.InteropServices;
using Cantibeam.App.Services;
using Cantibeam.App.ViewModels;
using Cantibeam.Core.Settings;

namespace Cantibeam.App.Tests.Services;

public class RecordingTests
{
    [Fact]
    public Task Recording_names_the_file_and_warns_when_nothing_comes_in() => UI.Run(async () =>
    {
        var folder = Directory.CreateTempSubdirectory("cantibeam-rec-").FullName;
        try
        {
            var settings = new AppSettings { RecordingDevice = "Mixer" };
            var recorder = new FakeRecorder();
            var problems = new List<string>();
            using var vm = new RecordingViewModel(settings, () => Task.CompletedTask, recorder, _ => Task.FromResult<string?>(folder));
            vm.Problem += problems.Add;
            Assert.EndsWith("Cantibeam", vm.Folder, StringComparison.Ordinal);
            await vm.ChooseFolderCommand.ExecuteAsync(null);
            Assert.Equal(folder, settings.RecordingFolder);

            await vm.ToggleCommand.ExecuteAsync(null);
            Assert.True(vm.IsRecording);
            Assert.Equal("Mixer", recorder.Started!.Value.Device);
            Assert.Equal((folder, ".mp3"), (Path.GetDirectoryName(vm.CurrentFile), Path.GetExtension(vm.CurrentFile)));
            var now = DateTime.Now;
            vm.Check(now.AddSeconds(5));
            Assert.Empty(problems);
            vm.Check(now.AddSeconds(15));
            vm.Check(now.AddSeconds(30));
            Assert.Contains("no sound", Assert.Single(problems), StringComparison.Ordinal);

            var first = vm.CurrentFile!;
            await File.WriteAllTextAsync(first, "sound", TestContext.Current.CancellationToken);
            vm.Check(now.AddSeconds(65));
            Assert.StartsWith("Recording: 1:0", vm.Status, StringComparison.Ordinal);
            await vm.ToggleCommand.ExecuteAsync(null);
            Assert.Equal((false, 1, "Saved as " + Path.GetFileName(first)), (vm.IsRecording, recorder.Stops, vm.Status));

            // A second one in the same minute never writes over the first.
            await vm.ToggleCommand.ExecuteAsync(null);
            Assert.NotEqual(first, vm.CurrentFile);
            recorder.Fail();
            UI.Pump();
            Assert.False(vm.IsRecording);
            Assert.Equal("Nothing was recorded.", vm.Status);
            Assert.Equal(2, problems.Count);

            recorder.Refuses = "no input";
            await vm.ToggleCommand.ExecuteAsync(null);
            Assert.False(vm.IsRecording);
            Assert.Contains("no input", problems[^1], StringComparison.Ordinal);

            // The chosen device stays chosen when it is not connected.
            await vm.LoadDevicesAsync(() => ["Microphone"]);
            Assert.Equal(["", "Microphone", "Mixer"], vm.Devices.Select(d => d.Device));
            Assert.Equal("Mixer", vm.Device!.Device);
            vm.Device = vm.Devices[1];
            Assert.Equal("Microphone", settings.RecordingDevice);
            vm.Device = vm.Devices[0];
            Assert.Null(settings.RecordingDevice);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    });

    [Fact]
    public async Task Vlc_writes_an_mp3()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "VLC ships with Cantibeam only on Windows; elsewhere it comes from the system.");
        var folder = Directory.CreateTempSubdirectory("cantibeam-rec-").FullName;
        try
        {
            // A sound file stands in for the microphone; the name is hard on VLC's own quoting.
            var input = TestFiles.Wav(Path.Combine(folder, "in.wav"), TimeSpan.FromSeconds(2));
            var output = Path.Combine(folder, "Sunday's {service}, 10.00.mp3");
            using (var recorder = new VlcServiceRecorder(_ => (new Uri(input).AbsoluteUri, [])))
            {
                var ended = new TaskCompletionSource();
                recorder.Failed += () => ended.TrySetResult();
                recorder.Start(string.Empty, output);
                Assert.Throws<InvalidOperationException>(() => recorder.Start(string.Empty, output));
                await ended.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
                await recorder.StopAsync();
            }

            var bytes = await File.ReadAllBytesAsync(output, TestContext.Current.CancellationToken);
            Assert.True(bytes.Length > 10_000, $"{bytes.Length} bytes");
            Assert.True(bytes.AsSpan(0, 3).SequenceEqual("ID3"u8) || bytes[0] == 0xFF && (bytes[1] & 0xE0) == 0xE0, "Not an MP3.");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Inputs_are_opened_by_name_on_windows_only()
    {
        var (location, options) = VlcServiceRecorder.Open("USB Mixer", OSPlatform.Windows);
        Assert.Equal("dshow://", location);
        Assert.Contains(":dshow-adev=USB Mixer", options);
        Assert.Equal("wasapi://", VlcServiceRecorder.Open(string.Empty, OSPlatform.Windows).Location);
        Assert.Equal("pulse://", VlcServiceRecorder.Open("USB Mixer", OSPlatform.Linux).Location);
        Assert.DoesNotContain(null, CaptureDevices.Sound());
    }
}
