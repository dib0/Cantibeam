using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Sync;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// The page a Cantibeam app opens to be linked (OAuth authorisation): checks the request, shows what will be
/// shared, and on approval makes the code the app exchanges for its tokens.
/// </summary>
public sealed partial class ConsentViewModel(CurrentUser user, AppLinkService links, MemberService members) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial ProfileView? Profile { get; set; }

    /// <summary>Why the request cannot be handled at all (then nothing is sent back to the app).</summary>
    [ObservableProperty]
    public partial string? RequestError { get; set; }

    public async Task LoadAsync(string? clientId, string? redirectUri, string? responseType, string? challenge, string? method)
    {
        try
        {
            AppLinkService.ValidateRequest(clientId, redirectUri, responseType, challenge, method);
        }
        catch (OAuthException ex)
        {
            RequestError = ex.Message;
            return;
        }

        await RunAsync(async id => Profile = await members.GetProfileAsync(id).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>Approves: returns the URI to send the browser to (the app's loopback address with the code).</summary>
    public async Task<string?> ApproveAsync(string deviceName, string redirectUri, string challenge, string? state)
    {
        string? target = null;
        await RunAsync(async id =>
        {
            var code = await links.CreateCodeAsync(id, string.IsNullOrWhiteSpace(deviceName) ? "Cantibeam" : deviceName.Trim(), redirectUri, challenge).ConfigureAwait(false);
            target = Redirect(redirectUri, ("code", code), ("state", state));
        }).ConfigureAwait(false);
        return target;
    }

    /// <summary>The URI that tells the app the user said no.</summary>
    public static string Deny(string redirectUri, string? state) => Redirect(redirectUri, ("error", "access_denied"), ("state", state));

    internal static string Redirect(string redirectUri, params (string Name, string? Value)[] values) =>
        redirectUri + "?" + string.Join('&', values.Where(v => v.Value is not null).Select(v => v.Name + "=" + Uri.EscapeDataString(v.Value!)));
}
