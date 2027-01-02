using Cantibeam.Core.Settings;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Chat;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Portal.Services.Planning;
using CommunityToolkit.Mvvm.ComponentModel;

namespace Cantibeam.Portal.ViewModels;

/// <summary>
/// The organisation: settings, AI service, members and invitations, linked apps, and deleting or restoring it.
/// Everyone sees it; only owners change it (the services refuse others, the page hides the controls).
/// </summary>
public sealed partial class OrganisationViewModel(
    CurrentUser user, OrganisationService organisations, MemberService members, AppLinkService links, AuditLog audit, SharingService sharing, ChatSafety safety) : ViewModelBase(user)
{
    /// <summary>The path of the calendar feed (after the portal address), or null when it is off.</summary>
    [ObservableProperty]
    public partial string? CalendarLink { get; set; }

    /// <summary>Turns the calendar feed on with a new link (ending the old one), or off.</summary>
    public Task SetCalendarAsync(bool on) => RunAsync(async id => CalendarLink = await sharing.SetCalendarAsync(id, on).ConfigureAwait(false),
        on ? "The calendar has a new link. The old link no longer works." : "The calendar link no longer works.");

    [ObservableProperty]
    public partial OrganisationView? Organisation { get; set; }

    [ObservableProperty]
    public partial ProfileView? Me { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<MemberView> Members { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<InvitationView> Invitations { get; set; } = [];

    [ObservableProperty]
    public partial IReadOnlyList<AppLinkView> Links { get; set; } = [];

    /// <summary>The organisation's recent activity, newest first (owners only).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<AuditView> Activity { get; set; } = [];

    [ObservableProperty]
    public partial string Name { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string Language { get; set; } = "en";

    [ObservableProperty]
    public partial int RetentionDays { get; set; }

    /// <summary>The organisation's own words for the check of capitals in the song editor, one per line.</summary>
    [ObservableProperty]
    public partial string OwnWords { get; set; } = string.Empty;

    /// <summary>The words of the standard list, to read which ones need not be added.</summary>
    public string StandardWords => string.Join(", ", Cantibeam.Core.Lyrics.WordList.StandardFor(Language));

    [ObservableProperty]
    public partial string AiProviderName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string AiModel { get; set; } = string.Empty;

    /// <summary>The optional lighter model for small tasks; empty uses <see cref="AiModel"/>.</summary>
    [ObservableProperty]
    public partial string AiLightModel { get; set; } = string.Empty;

    /// <summary>The most AI requests in a day; 0 for no limit.</summary>
    [ObservableProperty]
    public partial int AiDailyLimit { get; set; }

    [ObservableProperty]
    public partial string AiBaseUrl { get; set; } = string.Empty;

    /// <summary>A new key; empty keeps the stored one.</summary>
    [ObservableProperty]
    public partial string AiKey { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string InviteEmail { get; set; } = string.Empty;

    /// <summary>The AI services to choose from (empty: none).</summary>
    public static IReadOnlyList<AiProvider> Providers { get; } = Enum.GetValues<AiProvider>();

    public bool IsOwner => Organisation?.ViewerIsOwner == true;

    /// <summary>True while the organisation waits to be deleted: only restoring is possible.</summary>
    /// <summary>Reads the organisation again after the page's script sent a new logo.</summary>
    public Task LogoChangedAsync() => RunAsync(async id => Organisation = await organisations.GetAsync(id).ConfigureAwait(false), "The logo was saved.");

    /// <summary>Removes the organisation's logo.</summary>
    public Task RemoveLogoAsync() => RunAsync(async id =>
    {
        await organisations.RemoveLogoAsync(id).ConfigureAwait(false);
        Organisation = await organisations.GetAsync(id).ConfigureAwait(false);
    }, "The logo was removed.");

    /// <summary>Shows why the page's script could not send a logo: the portal's own reason, already translated.</summary>
    public void LogoFailed(string? reason)
    {
        Status = null;
        Error = string.IsNullOrWhiteSpace(reason) ? PortalText.T("The photo could not be saved. Choose another picture.") : reason;
    }

    public bool DeletionPending => Organisation?.DeletionDueAt is not null;

    public Task LoadAsync() => RunAsync(LoadAsync);

    public async Task SaveSettingsAsync()
    {
        if (await RunAsync(id => organisations.UpdateSettingsAsync(id, new OrganisationSettings(Name, Language, RetentionDays, OwnWords)), "The settings were saved.").ConfigureAwait(false))
        {
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    public async Task SaveAiAsync()
    {
        var provider = AiProviderName == nameof(AiProvider.None) ? string.Empty : AiProviderName;
        if (await RunAsync(id => organisations.UpdateAiAsync(id, new AiSettings(provider, AiModel, AiBaseUrl, AiKey.Length == 0 ? null : AiKey, AiLightModel, AiDailyLimit)), "The AI service was saved.").ConfigureAwait(false))
        {
            AiKey = string.Empty;
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Turns AI assistants on or off; off disconnects every assistant at once.</summary>
    public async Task SetAssistantsAsync(bool enabled)
    {
        if (await RunAsync(id => organisations.SetMcpEnabledAsync(id, enabled),
                enabled ? "AI assistants are turned on." : "AI assistants are turned off and disconnected.").ConfigureAwait(false))
        {
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    /// <summary>True when the member sees the linked apps: they may link apps, or connect assistants.</summary>
    public bool ShowsLinks => Me is { } me && (me.MayLinkApps || me.AssistantsEnabled || Links.Count > 0);

    /// <summary>Removes the stored AI key.</summary>
    public async Task ClearAiKeyAsync()
    {
        var provider = AiProviderName == nameof(AiProvider.None) ? string.Empty : AiProviderName;
        if (await RunAsync(id => organisations.UpdateAiAsync(id, new AiSettings(provider, AiModel, AiBaseUrl, string.Empty)), "The key was removed.").ConfigureAwait(false))
        {
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Invites someone by e-mail; <paramref name="baseUri"/> is the portal's address for the link.</summary>
    public async Task InviteAsync(Uri baseUri)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        var email = InviteEmail;
        if (await RunAsync(id => members.InviteAsync(id, email, token => new Uri(baseUri, "account/invitation?token=" + Uri.EscapeDataString(token))), "The invitation was sent.").ConfigureAwait(false))
        {
            InviteEmail = string.Empty;
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    public Task RevokeInvitationAsync(Guid invitationId) => ActAsync(id => members.RevokeInvitationAsync(id, invitationId), "The invitation was withdrawn.");

    public Task SetOwnerAsync(Guid memberId, bool isOwner) =>
        ActAsync(id => members.SetOwnerAsync(id, memberId, isOwner), isOwner ? "They are now an owner." : "They are no longer an owner.");

    public Task SetCanLinkAppsAsync(Guid memberId, bool canLink) =>
        ActAsync(id => members.SetCanLinkAppsAsync(id, memberId, canLink), canLink ? "They may now link apps." : "They may no longer link apps; their links were removed.");

    /// <summary>Removes a member: their account is deleted at once.</summary>
    public Task RemoveMemberAsync(Guid memberId) => ActAsync(id => members.RemoveAsync(id, memberId), "The member and their account were removed.");

    public Task RemoveLinkAsync(Guid linkId) => ActAsync(id => links.RemoveAsync(id, linkId), "The app was unlinked.");

    /// <summary>Asks to delete the organisation; it can be restored for 14 days.</summary>
    public Task RequestDeletionAsync() => ActAsync(id => organisations.RequestDeletionAsync(id), "The organisation will be deleted. You can restore it until then.");

    /// <summary>What members reported in the chat, the open reports first (owners only).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<ChatReportView> Reports { get; set; } = [];

    /// <summary>Marks a report from the chat as handled, or opens it again.</summary>
    public Task SetReportHandledAsync(Guid reportId, bool handled) => handled
        ? ActAsync(id => safety.SetReportHandledAsync(id, reportId, true), "The report is marked as handled.")
        : ActAsync(id => safety.SetReportHandledAsync(id, reportId, false), "The report is open again.");

    public Task RestoreAsync() => ActAsync(id => organisations.RestoreAsync(id), "The organisation was restored.");

    private async Task ActAsync(Func<Guid, Task> action, string done)
    {
        if (await RunAsync(action, done).ConfigureAwait(false))
        {
            await ReloadAsync().ConfigureAwait(false);
        }
    }

    private async Task ReloadAsync()
    {
        var status = Status;
        await RunAsync(LoadAsync).ConfigureAwait(false);
        Status ??= status;
    }

    private async Task LoadAsync(Guid id)
    {
        Organisation = await organisations.GetAsync(id).ConfigureAwait(false);
        OnPropertyChanged(nameof(IsOwner));
        OnPropertyChanged(nameof(DeletionPending));
        if (DeletionPending)
        {
            return;
        }

        Me = await members.GetProfileAsync(id).ConfigureAwait(false);
        Name = Organisation.Name;
        Language = Organisation.Language;
        RetentionDays = Organisation.RetentionDays;
        OwnWords = Organisation.OwnWords;
        AiProviderName = Organisation.AiProvider.Length == 0 ? nameof(AiProvider.None) : Organisation.AiProvider;
        AiModel = Organisation.AiModel;
        AiLightModel = Organisation.AiLightModel;
        AiDailyLimit = Organisation.AiDailyLimit;
        AiBaseUrl = Organisation.AiBaseUrl;
        Members = await members.ListAsync(id).ConfigureAwait(false);
        Invitations = IsOwner ? await members.ListInvitationsAsync(id).ConfigureAwait(false) : [];
        Links = await links.ListAsync(id).ConfigureAwait(false);
        Activity = IsOwner ? await audit.ListAsync(id).ConfigureAwait(false) : [];
        Reports = IsOwner ? await safety.ListReportsAsync(id).ConfigureAwait(false) : [];
        CalendarLink = await sharing.CalendarLinkAsync(id).ConfigureAwait(false);
    }
}
