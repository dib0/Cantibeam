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
            var result = await WebAuthenticator.Default.AuthenticateAsync(new WebAuthenticatorOptions { Url = address, CallbackUrl = callback }, cancellationToken);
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
        var chosen = await FilePicker.Default.PickAsync();
        if (chosen is null)
        {
            return null;
        }

        await using var stream = await chosen.OpenReadAsync();
        using var bytes = new MemoryStream();
        await stream.CopyToAsync(bytes);
        return new PickedFile(chosen.FileName, string.IsNullOrEmpty(chosen.ContentType) ? "application/octet-stream" : chosen.ContentType, bytes.ToArray());
    }

    /// <inheritdoc />
    public async Task<byte[]?> PickPhotoAsync()
    {
        var chosen = (await MediaPicker.Default.PickPhotosAsync(new MediaPickerOptions { SelectionLimit = 1 })).FirstOrDefault();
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
