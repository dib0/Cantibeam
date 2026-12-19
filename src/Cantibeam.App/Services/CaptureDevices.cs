using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Runtime.Versioning;

namespace Cantibeam.App.Services;

/// <summary>
/// The cameras, capture cards and microphones this computer has, by the names VLC opens them with. Windows asks
/// DirectShow's device enumerator; Linux lists /dev/video*; elsewhere only the default device is used.
/// </summary>
public static class CaptureDevices
{
    // DirectShow's video input device category.
    private static readonly Guid VideoInputCategory = new("860BB310-5D01-11d0-BD3B-00A0C911CE86");

    // DirectShow's audio input device category.
    private static readonly Guid AudioInputCategory = new("33D9A762-90C8-11d0-BD43-00A0C911CE86");

    /// <summary>The sound inputs that can be chosen by name; empty where only the default one can be used.</summary>
    public static IReadOnlyList<string> Sound() => OperatingSystem.IsWindows() ? DirectShow(AudioInputCategory) : [];

    /// <summary>The cameras and capture cards, sorted; the default camera ("") is not in the list.</summary>
    public static IReadOnlyList<string> List()
    {
        if (OperatingSystem.IsWindows())
        {
            return DirectShow(VideoInputCategory);
        }

        return OperatingSystem.IsLinux() ? Linux("/dev") : [];
    }

    /// <summary>
    /// Why camera backgrounds cannot play here, or null when they can. On Windows VLC needs its DirectShow plugin,
    /// which the VLC NuGet package leaves out; Cantibeam ships it from Vlc/libdshow_plugin.dll.
    /// </summary>
    public static string? CameraProblem(string? pluginFolder = null)
    {
        if (!OperatingSystem.IsWindows())
        {
            return null;
        }

        pluginFolder ??= Path.Combine(AppContext.BaseDirectory, "libvlc", Environment.Is64BitProcess ? "win-x64" : "win-x86", "plugins", "access");
        return File.Exists(Path.Combine(pluginFolder, "libdshow_plugin.dll"))
            ? null
            : Loc.T("This copy of Cantibeam cannot open cameras yet: VLC's DirectShow plugin (libdshow_plugin.dll) is missing from its plugins folder. Until then the theme shows its background colour.");
    }

    /// <summary>The video devices in a /dev folder.</summary>
    public static IReadOnlyList<string> Linux(string dev)
    {
        try
        {
            return Directory.Exists(dev) ? [.. Directory.GetFiles(dev, "video*").Order(StringComparer.Ordinal)] : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    [SupportedOSPlatform("windows")]
    private static IReadOnlyList<string> DirectShow(Guid category)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("62BE5D10-60EB-11d0-BD3B-00A0C911CE86"));
            if (type is null || Activator.CreateInstance(type) is not ICreateDevEnum devices)
            {
                return [];
            }

            try
            {
                // S_FALSE (1) means the category is empty.
                if (devices.CreateClassEnumerator(category, out var monikers, 0) != 0 || monikers is null)
                {
                    return [];
                }

                var one = new IMoniker[1];
                while (monikers.Next(1, one, IntPtr.Zero) == 0)
                {
                    var moniker = one[0];
                    try
                    {
                        var bagId = typeof(IPropertyBag).GUID;
                        moniker.BindToStorage(null!, null, ref bagId, out var storage);
                        if (storage is IPropertyBag bag)
                        {
                            if (bag.Read("FriendlyName", out var name, IntPtr.Zero) == 0 && name is string { Length: > 0 } text)
                            {
                                names.Add(text);
                            }

                            Marshal.ReleaseComObject(bag);
                        }
                    }
                    catch (COMException)
                    {
                        // A device that cannot say its name is left out.
                    }
                    finally
                    {
                        Marshal.ReleaseComObject(moniker);
                    }
                }

                Marshal.ReleaseComObject(monikers);
            }
            finally
            {
                Marshal.ReleaseComObject(devices);
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidCastException or NotSupportedException)
        {
            return [];
        }

        return [.. names];
    }

    [ComImport]
    [Guid("29840822-5B84-11D0-BD3B-00A0C911CE86")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICreateDevEnum
    {
        [PreserveSig]
        int CreateClassEnumerator([In] in Guid category, out IEnumMoniker? enumerator, int flags);
    }

    [ComImport]
    [Guid("55272A00-42CB-11CE-8135-00AA004BB851")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyBag
    {
        [PreserveSig]
        int Read([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] out object? value, IntPtr errorLog);

        [PreserveSig]
        int Write([MarshalAs(UnmanagedType.LPWStr)] string name, [MarshalAs(UnmanagedType.Struct)] ref object value);
    }
}
