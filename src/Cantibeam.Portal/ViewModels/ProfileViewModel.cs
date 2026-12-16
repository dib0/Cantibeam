using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Organisations;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>Your name and language (empty: the organisation's language).</summary>
public sealed partial class ProfileViewModel(CurrentUser user, MemberService members) : ViewModelBase(user)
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

    public Task LoadAsync() => RunAsync(async id =>
    {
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
