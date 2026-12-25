using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Organisations;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>Your name and language (empty: the organisation's language).</summary>
public sealed partial class ProfileViewModel(CurrentUser user, MemberService members, ChatService chat) : ViewModelBase(user)
{
    [ObservableProperty]
    public partial ProfileView? Profile { get; set; }

    [ObservableProperty]
    public partial string DisplayName { get; set; } = string.Empty;

    /// <summary>The chosen language code, or empty for the organisation's.</summary>
    [ObservableProperty]
    public partial string Language { get; set; } = string.Empty;

    /// <summary>E-mail me about new notes to me and on schedules I work on.</summary>
    [ObservableProperty]
    public partial bool NoteMails { get; set; } = true;

    /// <summary>The version of the profile photo; 0 without one. Its address carries it, so a new photo shows at once.</summary>
    [ObservableProperty]
    public partial int PhotoVersion { get; set; }

    /// <summary>Reads the photo's version again, after the page's script sent a new one.</summary>
    public Task PhotoChangedAsync() => RunAsync(async id => PhotoVersion = (await chat.AccountAsync(id).ConfigureAwait(false)).PhotoVersion, "Your photo was saved.");

    /// <summary>Removes the profile photo.</summary>
    public Task RemovePhotoAsync() => RunAsync(async id =>
    {
        await chat.RemovePhotoAsync(id).ConfigureAwait(false);
        PhotoVersion = 0;
    }, "Your photo was removed.");

    /// <summary>Shows why the page's script could not send a photo: the portal's own reason, already translated.</summary>
    public void PhotoFailed(string? reason)
    {
        Status = null;
        Error = string.IsNullOrWhiteSpace(reason) ? PortalText.T("The photo could not be saved. Choose another picture.") : reason;
    }

    public Task LoadAsync() => RunAsync(async id =>
    {
        PhotoVersion = (await chat.AccountAsync(id).ConfigureAwait(false)).PhotoVersion;
        Profile = await members.GetProfileAsync(id).ConfigureAwait(false);
        DisplayName = Profile.DisplayName;
        Language = Profile.Language ?? string.Empty;
        NoteMails = Profile.NoteMails;
    });

    /// <summary>Saves; returns true when the language changed, so the page reloads in the new language.</summary>
    public async Task<bool> SaveAsync()
    {
        var before = Profile?.EffectiveLanguage;
        var ok = await RunAsync(async id =>
        {
            await members.UpdateProfileAsync(id, DisplayName, Language.Length == 0 ? null : Language, noteMails: NoteMails).ConfigureAwait(false);
            Profile = await members.GetProfileAsync(id).ConfigureAwait(false);
        }, "Your profile was saved.").ConfigureAwait(false);
        return ok && Profile?.EffectiveLanguage != before;
    }
}
