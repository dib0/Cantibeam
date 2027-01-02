using Cantibeam.Portal.Services.Mail;
using Cantibeam.Core.Settings;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Storage;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Organisations;

/// <summary>An organisation's settings as shown to its members.</summary>
/// <param name="ViewerIsOwner">True when the member asking is an owner (also while deletion is pending).</param>
/// <param name="McpEnabled">True when members may connect AI assistants to the MCP server.</param>
/// <param name="OwnWords">The organisation's own words for the check of capitals in the song editor, one per line.</param>
/// <param name="AiLightModel">The optional lighter model for small tasks; empty when the ordinary model does those too.</param>
/// <param name="AiDailyLimit">The most AI requests in a day; 0 for no limit.</param>
/// <param name="AiUsedToday">The AI requests made today (UTC).</param>
public sealed record OrganisationView(
    Guid Id, string Name, string Language, int RetentionDays, string AiProvider, string AiModel, string AiBaseUrl, bool HasAiKey,
    DateTimeOffset? DeletionDueAt, bool ViewerIsOwner, bool McpEnabled = false, int LogoVersion = 0, string OwnWords = "",
    string AiLightModel = "", int AiDailyLimit = 0, int AiUsedToday = 0);

/// <summary>The settings an owner can change.</summary>
/// <param name="OwnWords">The organisation's own words for the check of capitals, one per line; null keeps them as they are.</param>
public sealed record OrganisationSettings(string Name, string Language, int RetentionDays, string? OwnWords = null);

/// <summary>The AI service for automatic translation. A null key keeps the stored one; an empty key removes it.</summary>
/// <param name="LightModel">An optional lighter model for small tasks; null keeps the stored one.</param>
/// <param name="DailyLimit">The most AI requests in a day, 0 for no limit; null keeps the stored one.</param>
public sealed record AiSettings(string Provider, string Model, string BaseUrl, string? ApiKey, string? LightModel = null, int? DailyLimit = null);

/// <summary>Creating an organisation, and its settings, deletion and restoring.</summary>
public sealed class OrganisationService(
    PortalDb portal, KeyRing keys, EncryptedFileStore files, UserManager<PortalUser> users, IOptions<PortalOptions> options, MailThrottle throttle, AuditLog audit, ILogger<OrganisationService> logger)
{
    /// <summary>The shortest and longest schedule retention an owner can set, in days.</summary>
    public const int MinRetentionDays = 1;

    public const int MaxRetentionDays = 3650;

    /// <summary>True when people may create an account and organisation themselves.</summary>
    public bool RegistrationEnabled => options.Value.RegistrationEnabled;

    /// <summary>
    /// Creates an organisation with the new user as its owner. Returns the user, or the reasons Identity refused
    /// (password rules; an address already in use gets only a general message, so registering cannot be used to
    /// find out who has an account).
    /// </summary>
    public async Task<(PortalUser? User, IReadOnlyList<string> Errors)> RegisterAsync(
        string email, string displayName, string password, string organisationName, string language, CancellationToken cancellationToken = default)
    {
        if (!RegistrationEnabled)
        {
            throw new PortalException(PortalErrorKind.Forbidden, "Registration is closed on this portal.");
        }

        var name = RequireText(organisationName, 200, "Enter the name of your organisation.");
        var person = RequireText(displayName, 200, "Enter your name.");
        if (!await throttle.TryRegisterAsync(cancellationToken).ConfigureAwait(false))
        {
            logger.LogWarning("Registration refused: more than {Limit} registrations this hour", options.Value.MaxRegistrationsPerHour);
            throw PortalException.Invalid("Many organisations registered in the last hour. Please try again later.");
        }

        var organisation = new Organisation
        {
            Name = name,
            Language = PortalText.Normalise(language),
            WrappedDataKey = keys.NewWrappedDataKey(),
            CreatedAt = portal.Now,
        };

        await using (var db = portal.Unscoped())
        {
            db.Organisations.Add(organisation);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        var user = new PortalUser
        {
            UserName = email?.Trim(),
            Email = email?.Trim(),
            DisplayName = person,
            OrganisationId = organisation.Id,
            IsOwner = true,
            CreatedAt = portal.Now,
        };
        var result = await users.CreateAsync(user, password ?? string.Empty).ConfigureAwait(false);
        if (result.Succeeded)
        {
            await using (var db = portal.For(organisation.Id))
            {
                audit.Add(db, organisation.Id, user, AuditAction.OrganisationRegistered, organisation.Name);
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            logger.LogInformation("Organisation {Organisation} registered", organisation.Id);
            return (user, []);
        }

        // No owner, no organisation: take it away again.
        await using (var db = portal.Unscoped())
        {
            await db.Organisations.Where(o => o.Id == organisation.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        // Whether an address has an account is nobody's business: a taken address gets a general message.
        if (result.Errors.Any(e => e.Code is nameof(IdentityErrorDescriber.DuplicateEmail) or nameof(IdentityErrorDescriber.DuplicateUserName)))
        {
            logger.LogInformation("Registration refused: the address already has an account");
            return (null, [PortalText.T(SomethingWentWrong)]);
        }

        return (null, [.. result.Errors.Select(e => e.Description)]);
    }

    /// <summary>The general message for a refusal whose reason would tell whether an e-mail address has an account.</summary>
    public const string SomethingWentWrong = "Something went wrong. Please try again.";

    /// <summary>The user's organisation; also while its deletion is pending, so owners can restore it.</summary>
    public async Task<OrganisationView> GetAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var user = await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false)
                   ?? throw PortalException.Forbidden();
        var o = user.Organisation!;
        var logo = await db.OrganisationLogos.IgnoreQueryFilters().Where(l => l.OrganisationId == o.Id).Select(l => (int?)l.Version)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return new OrganisationView(o.Id, o.Name, o.Language, o.RetentionDays, o.AiProvider, o.AiModel, o.AiBaseUrl, o.AiApiKeyProtected.Length > 0, o.DeletionDueAt, user.IsOwner, o.McpEnabled,
            logo ?? 0, o.OwnWords, o.AiLightModel, o.AiDailyLimit, o.AiUsedOn == Today ? o.AiUsed : 0);
    }

    /// <summary>
    /// Sets the organisation's logo or photo (owners only): a JPEG, PNG or WebP picture of at most
    /// <see cref="ProfilePhoto.MaxBytes"/>, which the owner's browser scaled down. Returns its version.
    /// </summary>
    public async Task<int> SetLogoAsync(Guid userId, Stream content, CancellationToken cancellationToken = default)
    {
        var (data, type) = await Chat.ChatService.ReadPictureAsync(content, cancellationToken).ConfigureAwait(false);
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: true, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var logo = await db.OrganisationLogos.SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (logo is null)
        {
            logo = new OrganisationLogo { OrganisationId = user.OrganisationId, Version = 0 };
            db.OrganisationLogos.Add(logo);
        }

        logo.Data = data;
        logo.ContentType = type;
        logo.Version++;
        audit.Add(db, user.OrganisationId, user, AuditAction.SettingsChanged);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return logo.Version;
    }

    /// <summary>Removes the organisation's logo (owners only).</summary>
    public async Task RemoveLogoAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: true, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        await db.OrganisationLogos.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        audit.Add(db, user.OrganisationId, user, AuditAction.SettingsChanged);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The logo of the member's organisation, for any of its members; null without one.</summary>
    public async Task<Chat.PhotoContent?> LogoAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var logo = await db.OrganisationLogos.AsNoTracking().SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return logo is null ? null : new Chat.PhotoContent(logo.Data, logo.ContentType);
    }

    /// <summary>The version of the logo of the member's organisation; 0 without one.</summary>
    public async Task<int> LogoVersionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        return await db.OrganisationLogos.Select(l => (int?)l.Version).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? 0;
    }

    /// <summary>
    /// The organisation's own words for the check of capitals and spelling, and its language (for the standard
    /// words of that language), as every member's song editor uses them.
    /// </summary>
    public async Task<(string OwnWords, string Language)> OwnWordsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var organisationId = await OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var found = await db.Organisations.AsNoTracking().Where(o => o.Id == organisationId).Select(o => new { o.OwnWords, o.Language }).SingleAsync(cancellationToken).ConfigureAwait(false);
        return (found.OwnWords, found.Language);
    }

    /// <summary>Changes the name, language, schedule retention and own words (owners only).</summary>
    public async Task UpdateSettingsAsync(Guid userId, OrganisationSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var name = RequireText(settings.Name, 200, "Enter the name of your organisation.");
        if (!PortalText.IsSupported(settings.Language))
        {
            throw PortalException.Invalid("Choose one of the languages in the list.");
        }

        if (settings.RetentionDays is < MinRetentionDays or > MaxRetentionDays)
        {
            throw PortalException.Invalid("Keep schedules between {0} and {1} days.", MinRetentionDays, MaxRetentionDays);
        }

        var words = settings.OwnWords is null ? null : string.Join('\n', settings.OwnWords.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (words?.Length > Cantibeam.Core.Lyrics.WordList.MaxLength)
        {
            throw PortalException.Invalid("The list of your own words is too long: keep it under {0} characters.", Cantibeam.Core.Lyrics.WordList.MaxLength);
        }

        var organisationId = await OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var organisation = owner.Organisation!;
        organisation.OwnWords = words ?? organisation.OwnWords;
        organisation.Name = name;
        organisation.Language = settings.Language;
        organisation.RetentionDays = settings.RetentionDays;
        audit.Add(db, organisationId, owner, AuditAction.SettingsChanged);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Turns AI assistants (the MCP server) on or off for the organisation (owners only). Turning them off removes
    /// every assistant connection at once.
    /// </summary>
    public async Task SetMcpEnabledAsync(Guid userId, bool enabled, CancellationToken cancellationToken = default)
    {
        var organisationId = await OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        if (owner.Organisation!.McpEnabled == enabled)
        {
            return;
        }

        owner.Organisation.McpEnabled = enabled;
        audit.Add(db, organisationId, owner, enabled ? AuditAction.AssistantsTurnedOn : AuditAction.AssistantsTurnedOff);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (!enabled)
        {
            await db.AppLinks.Where(l => l.Kind == AppLinkKind.Assistant).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The most an owner can set as the daily limit of AI requests.</summary>
    public const int MaxAiDailyLimit = 100_000;

    // The day the AI requests are counted for.
    private DateOnly Today => DateOnly.FromDateTime(portal.Clock.GetUtcNow().UtcDateTime);

    /// <summary>
    /// The organisation's AI service for one request a member makes now, counted against the daily limit; null when
    /// no service is set up. Throws when today's limit is reached.
    /// </summary>
    public async Task<AiConfig?> UseAiAsync(Guid organisationId, CancellationToken cancellationToken = default)
    {
        if (await GetAiConfigAsync(organisationId, cancellationToken).ConfigureAwait(false) is not { } config)
        {
            return null;
        }

        var today = Today;
        await using var db = portal.Unscoped();
        // Both in the database itself, so two requests at the same moment cannot both take the last one.
        await db.Organisations.Where(o => o.Id == organisationId && (o.AiUsedOn == null || o.AiUsedOn != today))
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.AiUsedOn, today).SetProperty(o => o.AiUsed, 0), cancellationToken).ConfigureAwait(false);
        var counted = await db.Organisations.Where(o => o.Id == organisationId && (o.AiDailyLimit == 0 || o.AiUsed < o.AiDailyLimit))
            .ExecuteUpdateAsync(s => s.SetProperty(o => o.AiUsed, o => o.AiUsed + 1), cancellationToken).ConfigureAwait(false);
        return counted > 0
            ? config
            : throw PortalException.Invalid("Your organisation has used all its AI requests for today. Try again tomorrow, or ask an owner to raise the limit in the organisation settings.");
    }

    /// <summary>Sets the AI service used for automatic translation (owners only). The key is stored encrypted.</summary>
    public async Task UpdateAiAsync(Guid userId, AiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var provider = string.IsNullOrWhiteSpace(settings.Provider) ? AiProvider.None
            : Enum.TryParse<AiProvider>(settings.Provider, ignoreCase: false, out var p) && Enum.IsDefined(p) ? p
            : throw PortalException.Invalid("Choose one of the AI services in the list.");
        var baseUrl = settings.BaseUrl?.Trim() ?? string.Empty;
        if (provider == AiProvider.Custom && !IsHttpUrl(baseUrl))
        {
            throw PortalException.Invalid("Enter the address of the AI server, starting with https:// or http://.");
        }

        if (provider == AiProvider.Custom && !options.Value.AllowPrivateAiAddresses && IsPrivateHost(new Uri(baseUrl)))
        {
            // Checked again for every connection (AiClient.AllowAddress); this gives a clear message early.
            throw PortalException.Invalid("This portal does not allow AI servers on a private network. Use a public address.");
        }

        if (settings.DailyLimit is < 0 or > MaxAiDailyLimit)
        {
            throw PortalException.Invalid("Enter a number from {0} to {1}.", 0, MaxAiDailyLimit);
        }

        var organisationId = await OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var organisation = owner.Organisation!;
        organisation.AiProvider = provider == AiProvider.None ? string.Empty : provider.ToString();
        organisation.AiModel = Limit(settings.Model?.Trim() ?? string.Empty, 100);
        if (settings.LightModel is { } light)
        {
            organisation.AiLightModel = Limit(light.Trim(), 100);
        }

        if (settings.DailyLimit is { } limit)
        {
            organisation.AiDailyLimit = limit;
        }

        organisation.AiBaseUrl = provider == AiProvider.Custom ? Limit(baseUrl, 400) : string.Empty;
        if (provider == AiProvider.None)
        {
            organisation.AiApiKeyProtected = [];
        }
        else if (settings.ApiKey is not null)
        {
            organisation.AiApiKeyProtected = settings.ApiKey.Trim().Length == 0 ? [] : keys.ProtectSecret(organisation.WrappedDataKey, settings.ApiKey.Trim());
        }

        audit.Add(db, organisationId, owner, AuditAction.AiServiceChanged, provider == AiProvider.None ? string.Empty : provider.ToString());
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>How to reach the organisation's AI service, or null when none is set up (or it lacks a key it needs).</summary>
    public async Task<AiConfig?> GetAiConfigAsync(Guid organisationId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var organisation = await db.Organisations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == organisationId, cancellationToken).ConfigureAwait(false);
        if (organisation is null || !Enum.TryParse<AiProvider>(organisation.AiProvider, out var provider) || provider == AiProvider.None)
        {
            return null;
        }

        string key;
        try
        {
            key = keys.UnprotectSecret(organisation.WrappedDataKey, organisation.AiApiKeyProtected);
        }
        catch (PortalException ex) when (ex.Kind == PortalErrorKind.Unavailable)
        {
            // The pages that only ask whether AI is there keep working; saving or using the key says why it fails.
            logger.LogError("The AI key of organisation {Organisation} cannot be opened: the master key is not the one it was saved with", organisationId);
            return null;
        }

        if (AiProviders.NeedsKey(provider) && key.Length == 0)
        {
            return null;
        }

        return new AiConfig(provider, key.Length == 0 ? null : key, organisation.AiModel,
            provider == AiProvider.Custom && Uri.TryCreate(organisation.AiBaseUrl, UriKind.Absolute, out var baseUrl) ? baseUrl : null)
        {
            // Server-side request forgery: an owner's AI server address must not reach into the portal's network.
            AllowAddress = options.Value.AllowPrivateAiAddresses ? null : NetworkAddresses.IsPublic,
            LightModel = organisation.AiLightModel,
        };
    }

    /// <summary>
    /// Marks the organisation for deletion (owners only). Members lose access at once; owners can restore it
    /// until <see cref="Organisation.RestorePeriod"/> has passed.
    /// </summary>
    public async Task RequestDeletionAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var organisationId = await OrganisationOfAsync(userId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var organisation = owner.Organisation!;
        organisation.DeletionRequestedAt = portal.Now;
        audit.Add(db, organisationId, owner, AuditAction.DeletionRequested);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Deletion of organisation {Organisation} requested", organisationId);
    }

    /// <summary>Cancels a pending deletion (owners only).</summary>
    public async Task RestoreAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var user = await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is not { IsOwner: true, Organisation: not null })
        {
            throw PortalException.Forbidden();
        }

        user.Organisation.DeletionRequestedAt = null;
        audit.Add(db, user.OrganisationId, user, AuditAction.DeletionCancelled);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        logger.LogInformation("Organisation {Organisation} restored", user.OrganisationId);
    }

    /// <summary>Removes the organisations whose restore period is over: all their data, files and accounts. Returns how many.</summary>
    public async Task<int> PurgeDeletedAsync(CancellationToken cancellationToken = default)
    {
        var due = portal.Now - Organisation.RestorePeriod;
        List<Guid> ids;
        await using (var db = portal.Unscoped())
        {
            ids = await db.Organisations.Where(o => o.DeletionRequestedAt != null && o.DeletionRequestedAt <= due)
                .Select(o => o.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        foreach (var id in ids)
        {
            await PurgeAsync(id, cancellationToken).ConfigureAwait(false);
        }

        return ids.Count;
    }

    /// <summary>Removes one organisation and everything of it, at once.</summary>
    internal async Task PurgeAsync(Guid organisationId, CancellationToken cancellationToken)
    {
        await using (var db = portal.For(organisationId))
        {
            // Filtered to this organisation by the context, so these cannot touch another one.
            await db.Notes.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await Chat.ChatService.DeleteAllAsync(db, cancellationToken).ConfigureAwait(false);
            await db.OrganisationLogos.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.AuditEntries.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Schedules.IgnoreQueryFilters().Where(s => s.OrganisationId == organisationId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false); // Also those in the trash.
            await db.ScheduleTemplates.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.ScheduleComments.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.ScheduleRoles.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Unavailabilities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.SongNotes.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.SongProposals.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.LibraryFiles.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.StoredFiles.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Songs.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.SongUses.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Invitations.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.AppLinks.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.AuthorisationCodes.Where(c => c.OrganisationId == organisationId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            var userIds = await db.Users.Where(u => u.OrganisationId == organisationId).Select(u => u.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
            await db.UserTokens.Where(t => userIds.Contains(t.UserId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.UserLogins.Where(t => userIds.Contains(t.UserId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.UserClaims.Where(t => userIds.Contains(t.UserId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Users.Where(u => u.OrganisationId == organisationId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            await db.Organisations.Where(o => o.Id == organisationId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        files.DeleteOrganisation(organisationId);
        logger.LogInformation("Organisation {Organisation} purged", organisationId);
    }

    /// <summary>The organisation of a user; refuses users that do not exist.</summary>
    internal Task<Guid> OrganisationOfAsync(Guid userId, CancellationToken cancellationToken) => portal.OrganisationOfAsync(userId, cancellationToken);

    internal static string RequireText(string? text, int maxLength, string missingMessage)
    {
        var trimmed = text?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            throw PortalException.Invalid(missingMessage);
        }

        return trimmed.Length <= maxLength ? trimmed : throw PortalException.Invalid("Use at most {0} characters.", maxLength);
    }

    private static string Limit(string text, int maxLength) =>
        text.Length <= maxLength ? text : throw PortalException.Invalid("Use at most {0} characters.", maxLength);

    private static bool IsHttpUrl(string text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    // An address that is plainly not on the public internet: a private or local IP address, or a local name.
    private static bool IsPrivateHost(Uri address) =>
        System.Net.IPAddress.TryParse(address.IdnHost.Trim('[', ']'), out var ip)
            ? !NetworkAddresses.IsPublic(ip)
            : address.IsLoopback || address.IdnHost.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
              || address.IdnHost.EndsWith(".internal", StringComparison.OrdinalIgnoreCase)
              || !address.IdnHost.Contains('.', StringComparison.Ordinal);
}
