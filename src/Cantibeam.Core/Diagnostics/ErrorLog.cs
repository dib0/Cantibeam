using System.Globalization;
using System.Text;

namespace Cantibeam.Core.Diagnostics;

/// <summary>
/// Writes unexpected errors to a dated text file in the logs folder (cantibeam-yyyy-MM-dd.log), so a
/// problem during a service can be looked at afterwards. Writing never throws: a full disk or a locked
/// file must not turn one error into another. Logs older than <see cref="KeepDays"/> days are removed.
/// </summary>
public sealed class ErrorLog
{
    public const int KeepDays = 30;
    private const string Prefix = "cantibeam-";
    private const string Extension = ".log";

    private readonly Func<DateTime> _clock;
    private readonly Lock _gate = new();

    public ErrorLog(string directory, Func<DateTime>? clock = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        Directory = Path.GetFullPath(directory);
        _clock = clock ?? (() => DateTime.Now);
    }

    public string Directory { get; }

    /// <summary>The file errors are written to today.</summary>
    public string CurrentFile => Path.Combine(Directory, Prefix + _clock().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) + Extension);

    /// <summary>Appends <paramref name="exception"/> with its context; returns false when it could not be written.</summary>
    public bool Write(string context, Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var text = new StringBuilder()
            .Append(_clock().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture))
            .Append(" [").Append(context).Append("] ")
            .AppendLine(exception.ToString())
            .AppendLine()
            .ToString();
        try
        {
            lock (_gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(CurrentFile, text, Encoding.UTF8);
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return false;
        }
    }

    /// <summary>Removes log files older than <see cref="KeepDays"/> days.</summary>
    public void RemoveOld()
    {
        try
        {
            if (!System.IO.Directory.Exists(Directory))
            {
                return;
            }

            var cutoff = _clock().Date.AddDays(-KeepDays);
            foreach (var file in System.IO.Directory.EnumerateFiles(Directory, Prefix + "*" + Extension))
            {
                var stamp = Path.GetFileNameWithoutExtension(file)[Prefix.Length..];
                if (DateTime.TryParseExact(stamp, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) && day < cutoff)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Old logs are only clutter; try again next start.
        }
    }
}
