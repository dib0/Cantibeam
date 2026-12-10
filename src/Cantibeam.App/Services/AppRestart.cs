namespace Cantibeam.App.Services;

/// <summary>Asks for the program to start again once it has closed (see Program.Main).</summary>
public static class AppRestart
{
    public static bool Requested { get; set; }

    /// <summary>Starts this program again; false when it could not be started.</summary>
    [System.Diagnostics.CodeAnalysis.ExcludeFromCodeCoverage]
    public static bool StartAgain()
    {
        if (Environment.ProcessPath is not { } exe)
        {
            return false;
        }

        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false });
            return process is not null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return false;
        }
    }
}
