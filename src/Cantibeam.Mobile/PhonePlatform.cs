using System.Globalization;
using Cantibeam.Mobile.Ui.Services;

namespace Cantibeam.Mobile;

/// <summary>What the pages need from the phone, with the services .NET MAUI has for Android and iOS alike.</summary>
public sealed class PhonePlatform : IMobilePlatform
{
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
