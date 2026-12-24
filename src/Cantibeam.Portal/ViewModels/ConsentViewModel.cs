using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Sync;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// The page a Cantibeam app or an AI assistant opens to be linked (OAuth authorisation): checks the request, shows
/// what will be shared, and on approval makes the code the client exchanges for its tokens.
/// </summary>
public sealed partial class ConsentViewModel(CurrentUser user, AppLinkService links, MemberService members) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial ProfileView? Profile { get; set; }

    /// <summary>Why the request cannot be handled at all (then nothing is sent back to the app).</summary>
    [ObservableProperty]
    public partial string? RequestError { get; set; }

    /// <summary>Who asks: the desktop app or an AI assistant, and its name.</summary>
    [ObservableProperty]
    public partial ConsentRequest? Request { get; set; }

    /// <summary>True for an AI assistant's request.</summary>
    public bool ForAssistant => Request?.Kind == Data.Entities.AppLinkKind.Assistant;

    /// <summary>True when the signed-in member may approve this request.</summary>
    public bool MayApprove => Profile is not null && (ForAssistant ? Profile.AssistantsEnabled : ForMobile || Profile.MayLinkApps);

    /// <summary>True for the mobile app's request: every member may link the app on their own phone.</summary>
    public bool ForMobile => Request?.Kind == Data.Entities.AppLinkKind.Mobile;

    public async Task LoadAsync(string? clientId, string? redirectUri, string? responseType, string? challenge, string? method)
    {
        try
        {
            Request = await links.ValidateRequestAsync(clientId, redirectUri, responseType, challenge, method).ConfigureAwait(false);
        }
        catch (OAuthException ex)
        {
            RequestError = ex.Message;
            return;
        }

        await RunAsync(async id => Profile = await members.GetProfileAsync(id).ConfigureAwait(false)).ConfigureAwait(false);
    }

    /// <summary>Approves: returns the URI to send the browser to (the app's loopback address with the code).</summary>
    public async Task<string?> ApproveAsync(string deviceName, string redirectUri, string challenge, string? state, string? clientId = null)
    {
        string? target = null;
        await RunAsync(async id =>
        {
            var code = await links.CreateCodeAsync(
                id, string.IsNullOrWhiteSpace(deviceName) ? "Cantibeam" : deviceName.Trim(), redirectUri, challenge, clientId ?? Cantibeam.Sync.Contracts.SyncApi.DesktopClientId).ConfigureAwait(false);
            target = Redirect(redirectUri, ("code", code), ("state", state));
        }).ConfigureAwait(false);
        return target;
    }

    /// <summary>The URI that tells the app the user said no.</summary>
    public static string Deny(string redirectUri, string? state) => Redirect(redirectUri, ("error", "access_denied"), ("state", state));

    internal static string Redirect(string redirectUri, params (string Name, string? Value)[] values) =>
        redirectUri + (redirectUri.Contains('?', StringComparison.Ordinal) ? "&" : "?") + string.Join('&', values.Where(v => v.Value is not null).Select(v => v.Name + "=" + Uri.EscapeDataString(v.Value!)));
}
