using System.Globalization;
using Cantibeam.Mobile.Ui.Services;

namespace Cantibeam.Mobile;

/// <summary>What the pages need from the phone, with the services .NET MAUI has for Android and iOS alike.</summary>
public sealed partial class PhonePlatform : IMobilePlatform
{
    private static string? _route;

    private static event Action? Routed;

    /// <inheritdoc />
    public event Action? RouteRequested
    {
        add => Routed += value;
        remove => Routed -= value;
    }

    /// <inheritdoc />
    public string? TakeRoute() => Interlocked.Exchange(ref _route, null);

    /// <summary>The person tapped a notification: the app opens that page, now or as soon as it has started.</summary>
    internal static void Route(string? route)
    {
        if (!string.IsNullOrEmpty(route))
        {
            _route = route;
            Routed?.Invoke();
        }
    }

    private static readonly List<PickedFile> SharedFiles = [];
    private static int _sharedCount;

    /// <inheritdoc />
    public IReadOnlyList<PickedFile> TakeSharedFiles()
    {
        lock (SharedFiles)
        {
            PickedFile[] taken = [.. SharedFiles];
            SharedFiles.Clear();
            return taken;
        }
    }

    /// <summary>
    /// Another app shared files with Cantibeam: the app opens the page that asks where they go, now or as soon as
    /// it has started and is unlocked. A file that could not be read comes without content, and the page says so.
    /// Files that come before the page took the earlier ones join them.
    /// </summary>
    internal static void Receive(IEnumerable<(string? Name, string? ContentType, byte[]? Data)> files)
    {
        lock (SharedFiles)
        {
            foreach (var (name, contentType, data) in files)
            {
                // Only the file's own name: never a path from another app.
                var safe = Path.GetFileName((name ?? string.Empty).Replace('\\', '/'));
                SharedFiles.Add(new PickedFile(string.IsNullOrWhiteSpace(safe) ? "file" : safe, string.IsNullOrEmpty(contentType) ? "application/octet-stream" : contentType, data ?? []));
            }
        }

        Route(string.Create(CultureInfo.InvariantCulture, $"{IMobilePlatform.ShareRoute}?n={Interlocked.Increment(ref _sharedCount)}"));
    }

    /// <summary>
    /// Reads a shared file into memory; null when it is more than <paramref name="room"/> bytes, which is what the
    /// files read before it left of what the app takes.
    /// </summary>
    internal static async Task<byte[]?> ReadSharedAsync(Stream stream, long room = IMobilePlatform.MaxSharedBytes)
    {
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(buffer)) > 0)
        {
            if (bytes.Length + read > room)
            {
                return null;
            }

            bytes.Write(buffer, 0, read);
        }

        return bytes.ToArray();
    }

    private static int _own;
    private static bool _skipped;

    private static event Action? Left;

    private static event Action? Back;

    /// <inheritdoc />
    public event Action? LeftApp
    {
        add => Left += value;
        remove => Left -= value;
    }

    /// <inheritdoc />
    public event Action? CameBack
    {
        add => Back += value;
        remove => Back -= value;
    }

    /// <summary>
    /// The app went out of sight. Not counted while the app itself put something in front: the browser to sign in,
    /// or the phone's screen to choose a file or a photo.
    /// </summary>
    internal static void Background()
    {
        if (_own > 0)
        {
            _skipped = true;
            return;
        }

        Left?.Invoke();
    }

    /// <summary>The app is on screen again.</summary>
    internal static void Foreground()
    {
        if (_skipped)
        {
            _skipped = false;
            return;
        }

        Back?.Invoke();
    }

    private static async Task<T> OwnAsync<T>(Func<Task<T>> work)
    {
        Interlocked.Increment(ref _own);
        try
        {
            return await work();
        }
        finally
        {
            Interlocked.Decrement(ref _own);
        }
    }

    /// <inheritdoc />
    public partial Task<bool> CanUseBiometricsAsync();

    /// <inheritdoc />
    public partial Task<bool> BiometricAsync(string title, string cancel);

    /// <inheritdoc />
    public partial Task<bool> AllowNotificationsAsync();

    /// <inheritdoc />
    public partial void Notify(MobileNotice notice);

    /// <inheritdoc />
    public partial void WatchForNews(bool enabled);

    /// <inheritdoc />
    public string DeviceName
    {
        get
        {
            var name = DeviceInfo.Current.Name;
            return string.IsNullOrWhiteSpace(name) ? DeviceInfo.Current.Model : name;
        }
    }

    /// <inheritdoc />
    public string Language => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

    /// <summary>
    /// Signs in with the phone's own browser sheet (a Custom Tab on Android, an authentication session on iOS): the
    /// app never sees the password, and the person's sign-in in the browser is reused.
    /// </summary>
    public async Task<Uri?> SignInAsync(Uri address, Uri callback, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callback);
        try
        {
            var result = await OwnAsync(() => WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions { Url = address, CallbackUrl = callback }, cancellationToken));
            var query = string.Join('&', result.Properties.Select(p => Uri.EscapeDataString(p.Key) + "=" + Uri.EscapeDataString(p.Value ?? string.Empty)));
            return new Uri(callback.OriginalString + "?" + query);
        }
        catch (OperationCanceledException)
        {
            // The person closed the browser.
            return null;
        }
    }

    /// <inheritdoc />
    public Task OpenAsync(Uri address) => Browser.Default.OpenAsync(address, BrowserLaunchMode.SystemPreferred);

    /// <inheritdoc />
    public async Task<PickedFile?> PickFileAsync()
    {
        var chosen = await OwnAsync(() => FilePicker.Default.PickAsync());
        if (chosen is null)
        {
            return null;
        }

        // No more of it is read than the app takes: a film of some gigabytes would use up the phone's memory.
        await using var stream = await chosen.OpenReadAsync();
        return new PickedFile(chosen.FileName, string.IsNullOrEmpty(chosen.ContentType) ? "application/octet-stream" : chosen.ContentType, await ReadSharedAsync(stream) ?? []);
    }

    /// <inheritdoc />
    public async Task<byte[]?> PickPhotoAsync()
    {
        var chosen = (await OwnAsync(() => MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions { SelectionLimit = 1 }))).FirstOrDefault();
        if (chosen is null)
        {
            return null;
        }

        await using var stream = await chosen.OpenReadAsync();
        // Made small on the phone: the portal keeps profile photos of at most 300 kB.
        using var picture = Microsoft.Maui.Graphics.Platform.PlatformImage.FromStream(stream);
        using var small = picture.Downsize(256, disposeOriginal: false);
        return await small.AsBytesAsync(Microsoft.Maui.Graphics.ImageFormat.Jpeg, 0.85f);
    }

    /// <inheritdoc />
    public Task ShareLinkAsync(string title, Uri address)
    {
        ArgumentNullException.ThrowIfNull(address);
        return MainThread.InvokeOnMainThreadAsync(() => Share.Default.RequestAsync(new ShareTextRequest { Title = title, Subject = title, Uri = address.AbsoluteUri }));
    }

    /// <summary>Writes the file to the app's temporary folder and offers it to the phone's other apps, to open or keep.</summary>
    public async Task SaveFileAsync(string name, string contentType, byte[] data)
    {
        var folder = Path.Combine(FileSystem.CacheDirectory, "shared");
        Directory.CreateDirectory(folder);
        // Only the file's own name: never a path from a message.
        var safe = Path.GetFileName(name.Replace('\\', '/'));
        var path = Path.Combine(folder, string.IsNullOrWhiteSpace(safe) ? "file" : safe);
        await File.WriteAllBytesAsync(path, data);
        await Share.Default.RequestAsync(new ShareFileRequest(safe, new ShareFile(path, contentType)));
    }

    /// <inheritdoc />
    public void KeepScreenOn(bool awake) => MainThread.BeginInvokeOnMainThread(() => DeviceDisplay.Current.KeepScreenOn = awake);

    /// <inheritdoc />
    public async Task<string?> ReadFileAsync(string name)
    {
        var path = FilePath(name);
        try
        {
            return File.Exists(path) ? await File.ReadAllTextAsync(path) : null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public async Task WriteFileAsync(string name, string? text)
    {
        var path = FilePath(name);
        try
        {
            if (text is null)
            {
                File.Delete(path);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await File.WriteAllTextAsync(path, text);
            }
        }
        catch (IOException)
        {
            // A full phone: what was to be kept for later is not kept, and the app goes on.
        }
    }

    // In the app's own folder, which no other app reads; only a plain file name gets there.
    private static string FilePath(string name) =>
        Path.Combine(FileSystem.AppDataDirectory, "kept", string.Concat(name.Where(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-')));

    /// <inheritdoc />
    public async Task<string?> ReadAsync(string key)
    {
        try
        {
            return await SecureStorage.Default.GetAsync(key);
        }
        catch (Exception)
        {
            // The phone's key store lost its key (a restored backup, for one): as if nothing was stored.
            SecureStorage.Default.Remove(key);
            return null;
        }
    }

    /// <inheritdoc />
    public async Task WriteAsync(string key, string? value)
    {
        if (value is null)
        {
            SecureStorage.Default.Remove(key);
        }
        else
        {
            await SecureStorage.Default.SetAsync(key, value);
        }
    }
}
