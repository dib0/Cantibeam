namespace Cantibeam.Mobile.Ui.Services;

/// <summary>What the pages need from the phone itself; the Android and iOS apps supply it.</summary>
public interface IMobilePlatform
{
    /// <summary>The phone's name, to tell linked apps apart on the portal.</summary>
    string DeviceName { get; }

    /// <summary>The language of the phone, as a two-letter code.</summary>
    string Language { get; }

    /// <summary>
    /// Opens <paramref name="address"/> in the phone's browser for signing in, and waits until the browser comes back
    /// to an address that starts with <paramref name="callback"/>. Returns that address, or null when the person
    /// closed the browser.
    /// </summary>
    Task<Uri?> SignInAsync(Uri address, Uri callback, CancellationToken cancellationToken = default);

    /// <summary>Opens an address in the phone's browser.</summary>
    Task OpenAsync(Uri address);

    /// <summary>A value kept in the phone's protected storage, or null.</summary>
    Task<string?> ReadAsync(string key);

    /// <summary>Keeps a value in the phone's protected storage; null removes it.</summary>
    Task WriteAsync(string key, string? value);
}
