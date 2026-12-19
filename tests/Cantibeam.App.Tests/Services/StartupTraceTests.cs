using Avalonia.Logging;
using Cantibeam.App.Services;

namespace Cantibeam.App.Tests.Services;

// The trace is process-wide, and the main window writes to it while it starts.
[Collection(nameof(SerialTests))]
public sealed class StartupTraceTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-trace-").FullName;

    public void Dispose()
    {
        StartupTrace.Done("test over");
        StartupTrace.IsLinux = OperatingSystem.IsLinux;
        Directory.Delete(_dir, recursive: true);
    }

    // The trace may be writing a line at this moment.
    private static string ReadLog()
    {
        using var stream = new FileStream(StartupTrace.File!, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    [Fact]
    public async Task Each_step_is_written_with_its_time_until_the_window_is_shown()
    {
        var echo = new StringWriter();
        var logs = Path.Combine(_dir, "logs");
        StartupTrace.Begin(logs, echo, TimeSpan.FromMilliseconds(50));
        Assert.Equal(Path.Combine(logs, "startup.log"), StartupTrace.File);
        StartupTrace.Step("Setting up the window system");

        // While nothing happens, it says where it waits.
        await UI.WaitFor(() => ReadLog().Contains("... still waiting after: Setting up the window system", StringComparison.Ordinal));

        StartupTrace.Done("Started");
        StartupTrace.Step("after the start");
        var lines = await File.ReadAllLinesAsync(StartupTrace.File!, TestContext.Current.CancellationToken);
        Assert.Contains("  Cantibeam 2027", lines[0], StringComparison.Ordinal);
        Assert.Contains(lines, l => l.Contains("Desktop: ", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.EndsWith("  Started", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.Contains("after the start", StringComparison.Ordinal));
        Assert.Contains("Started", echo.ToString(), StringComparison.Ordinal);

        // Done stops the reports.
        var count = lines.Length;
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(count, (await File.ReadAllLinesAsync(StartupTrace.File!, TestContext.Current.CancellationToken)).Length);
    }

    [Fact]
    public async Task On_Linux_a_wait_for_the_window_system_points_once_at_the_font_cache()
    {
        var echo = new StringWriter();
        StartupTrace.IsLinux = () => true;
        StartupTrace.Begin(Path.Combine(_dir, "logs"), echo, TimeSpan.FromMilliseconds(50));
        StartupTrace.Step(StartupTrace.WindowSystemStep);
        await UI.WaitFor(() => ReadLog().Split("still waiting").Length > 3);
        StartupTrace.Done("Started");
        var text = ReadLog();
        Assert.Single(text.Split('\n'), l => l.Contains("fc-cache -f", StringComparison.Ordinal));
        Assert.Contains("damaged font cache", echo.ToString(), StringComparison.Ordinal);

        // Elsewhere, or at another step, no hint.
        StartupTrace.IsLinux = () => false;
        StartupTrace.Begin(Path.Combine(_dir, "logs"), null, TimeSpan.FromMilliseconds(50));
        StartupTrace.Step(StartupTrace.WindowSystemStep);
        await UI.WaitFor(() => ReadLog().Contains("still waiting", StringComparison.Ordinal));
        StartupTrace.Step("Loading the translations");
        StartupTrace.IsLinux = () => true;
        await UI.WaitFor(() => ReadLog().Contains("still waiting after: Loading", StringComparison.Ordinal));
        StartupTrace.Done("Started");
        Assert.DoesNotContain("fc-cache", ReadLog(), StringComparison.Ordinal);
    }

    [Fact]
    public void A_new_start_empties_the_file_and_a_folder_that_cannot_be_made_only_leaves_the_terminal()
    {
        var logs = Path.Combine(_dir, "logs");
        StartupTrace.Begin(logs, null);
        StartupTrace.Done("first");
        StartupTrace.Begin(logs, null);
        StartupTrace.Done("second");
        var text = File.ReadAllText(Path.Combine(logs, "startup.log"));
        Assert.DoesNotContain("first", text, StringComparison.Ordinal);
        Assert.Contains("second", text, StringComparison.Ordinal);

        // A file where the folder should be.
        var blocked = Path.Combine(_dir, "blocked");
        File.WriteAllText(blocked, "x");
        var echo = new StringWriter();
        StartupTrace.Begin(blocked, echo);
        Assert.Null(StartupTrace.File);
        StartupTrace.Done("still told");
        Assert.Contains("still told", echo.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Avalonia_warnings_and_its_Linux_platform_messages_are_traced_and_passed_on()
    {
        var inner = new Recorder();
        var sink = StartupTrace.Sink(inner);
        var echo = new StringWriter();
        StartupTrace.Begin(Path.Combine(_dir, "logs"), echo);

        Assert.True(sink.IsEnabled(LogEventLevel.Information, LogArea.X11Platform));
        Assert.True(sink.IsEnabled(LogEventLevel.Warning, LogArea.Layout));
        Assert.False(sink.IsEnabled(LogEventLevel.Information, LogArea.Layout));
        sink.Log(LogEventLevel.Information, LogArea.FreeDesktopPlatform, null, "Unable to connect to DBus");
        sink.Log(LogEventLevel.Warning, LogArea.Binding, null, "Cannot find {Property}", "Title");
        sink.Log(LogEventLevel.Debug, LogArea.Layout, null, "measure", 1);
        Assert.Contains("Avalonia Information [FreeDesktopPlatform] Unable to connect to DBus", echo.ToString(), StringComparison.Ordinal);
        Assert.Contains("Avalonia Warning [Binding] Cannot find {Property} Title", echo.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("measure", echo.ToString(), StringComparison.Ordinal);
        Assert.Equal(3, inner.Count);

        // After the start only the original sink is asked.
        StartupTrace.Done("Started");
        Assert.False(sink.IsEnabled(LogEventLevel.Warning, LogArea.Layout));
        Assert.False(StartupTrace.Sink(null).IsEnabled(LogEventLevel.Error, LogArea.Layout));
    }

    private sealed class Recorder : ILogSink
    {
        public int Count { get; private set; }

        public bool IsEnabled(LogEventLevel level, string area) => false;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate) => Count++;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues) => Count++;
    }
}
