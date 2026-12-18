using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia.Logging;

namespace Cantibeam.App.Services;

/// <summary>
/// Writes each step of starting Cantibeam to logs/startup.log and to the terminal, until the main window is shown.
/// When a start hangs before anything is on screen (a desktop service that does not answer, say), the last line
/// says where; while it waits, a line is added every few seconds. Avalonia's own warnings, and what its Linux
/// platform reports, go in as well.
/// </summary>
public static class StartupTrace
{
    private static readonly Lock Gate = new();
    private static readonly Stopwatch Clock = new();
    private static string? _file;
    private static TextWriter? _echo;
    private static string _last = string.Empty;
    private static bool _active;
    private static Timer? _watchdog;
    private static bool _hinted;

    /// <summary>The step before Avalonia sets up the window system, where a damaged font cache makes Linux wait.</summary>
    public const string WindowSystemStep = "Setting up the window system";

    /// <summary>Whether this runs on Linux; tests swap it.</summary>
    internal static Func<bool> IsLinux { get; set; } = OperatingSystem.IsLinux;

    /// <summary>The file written to, when the trace runs.</summary>
    public static string? File => _file;

    /// <summary>Starts a new trace in <paramref name="logsDirectory"/>, echoed to <paramref name="echo"/>.</summary>
    public static void Begin(string logsDirectory, TextWriter? echo, TimeSpan? reportEvery = null)
    {
        lock (Gate)
        {
            _watchdog?.Dispose();
            _echo = echo;
            try
            {
                Directory.CreateDirectory(logsDirectory);
                _file = Path.Combine(logsDirectory, "startup.log");
                System.IO.File.WriteAllText(_file, string.Empty);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _file = null;
            }

            _active = true;
            _hinted = false;
            Clock.Restart();
            var every = reportEvery ?? TimeSpan.FromSeconds(15);
            _watchdog = new Timer(_ => StillWaiting(), null, every, every);
        }

        var version = typeof(StartupTrace).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";
        Step($"Cantibeam {version.Split('+')[0]} on {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        Step($"Desktop: {Describe("XDG_CURRENT_DESKTOP")}, session {Describe("XDG_SESSION_TYPE")}, display {Describe("DISPLAY")}, input method {Describe("GTK_IM_MODULE")}");
    }

    /// <summary>Records that start-up reached <paramref name="text"/>.</summary>
    public static void Step(string text)
    {
        lock (Gate)
        {
            if (!_active)
            {
                return;
            }

            _last = text;
            Write(Stamp() + "  " + text);
        }
    }

    /// <summary>Records the last step and stops the trace.</summary>
    public static void Done(string text)
    {
        Step(text);
        lock (Gate)
        {
            _active = false;
            _watchdog?.Dispose();
            _watchdog = null;
        }
    }

    /// <summary>Wraps Avalonia's log sink, so its warnings and Linux platform messages are traced too.</summary>
    public static ILogSink Sink(ILogSink? inner) => new AvaloniaSink(inner);

    private static void StillWaiting()
    {
        lock (Gate)
        {
            if (_active)
            {
                Write(Stamp() + "  ... still waiting after: " + _last);
                if (!_hinted && _last == WindowSystemStep && IsLinux())
                {
                    // Seen on elementary OS: invalid files in the personal fontconfig cache made fontconfig, asked by
                    // Skia for the fonts, work for over twenty minutes, while fc-list still answered at once.
                    _hinted = true;
                    Write("          This is usually a damaged font cache. Close Cantibeam (Ctrl+C) and run:");
                    Write("            mv ~/.cache/fontconfig ~/fontconfig-cache-old && fc-cache -f");
                    Write("          then start Cantibeam again.");
                }
            }
        }
    }

    private static string Stamp() => Clock.Elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture).PadLeft(8);

    private static string Describe(string variable) => Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value : "-";

    private static void Write(string line)
    {
        try
        {
            if (_file is not null)
            {
                System.IO.File.AppendAllText(_file, line + Environment.NewLine);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Tracing must never stop the start.
        }

        try
        {
            _echo?.WriteLine(line);
            _echo?.Flush();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            // No terminal to write to.
        }
    }

    private sealed class AvaloniaSink(ILogSink? inner) : ILogSink
    {
        public bool IsEnabled(LogEventLevel level, string area) => Traced(level, area) || inner?.IsEnabled(level, area) == true;

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate)
        {
            if (Traced(level, area))
            {
                Step($"Avalonia {level} [{area}] {messageTemplate}");
            }

            inner?.Log(level, area, source, messageTemplate);
        }

        public void Log(LogEventLevel level, string area, object? source, string messageTemplate, params object?[] propertyValues)
        {
            if (Traced(level, area))
            {
                Step($"Avalonia {level} [{area}] {messageTemplate} {string.Join(", ", propertyValues)}");
            }

            inner?.Log(level, area, source, messageTemplate, propertyValues);
        }

        private static bool Traced(LogEventLevel level, string area) =>
            _active && (level >= LogEventLevel.Warning || (level >= LogEventLevel.Information && area is LogArea.X11Platform or LogArea.FreeDesktopPlatform or LogArea.Platform));
    }
}
