using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MailMessage = Cantibeam.Portal.Services.Mail.MailMessage;

namespace Cantibeam.Portal.Services.Administration;

/// <summary>The portal in numbers, for the administrator's first page.</summary>
public sealed record PortalTotals(int Organisations, int Accounts, int Blocked, int BeingDeleted, int OpenReports = 0);

/// <summary>A report a member made in the chat, as the administrator reads it.</summary>
public sealed record AdminReport(
    Guid Id, DateTimeOffset CreatedAt, Guid OrganisationId, string OrganisationName, string ReporterName, Guid ReportedUserId, string ReportedName,
    string ConversationName, bool AboutMessage, string Reason, string Details, string Quote, DateTimeOffset? HandledAt);

/// <summary>An organisation in the administrator's list.</summary>
public sealed record AdminOrganisationRow(Guid Id, string Name, int Members, DateTimeOffset CreatedAt, DateTimeOffset? BlockedAt, DateTimeOffset? DeletionDueAt);

/// <summary>The organisations found, at most <see cref="PortalAdministration.ListLimit"/>, and how many there are in all.</summary>
public sealed record AdminOrganisationList(IReadOnlyList<AdminOrganisationRow> Organisations, int Total);

/// <summary>An account in a list.</summary>
public sealed record AdminAccountRow(Guid Id, string DisplayName, string Email, bool IsOwner, Guid OrganisationId, string OrganisationName);

/// <summary>One organisation with its members and how much it holds. Its content itself is not shown to the administrator.</summary>
public sealed record AdminOrganisation(
    Guid Id, string Name, string Language, DateTimeOffset CreatedAt, DateTimeOffset? BlockedAt, DateTimeOffset? DeletionDueAt,
    int Schedules, int Songs, int LinkedApps, IReadOnlyList<AdminAccountRow> Members);

/// <summary>One account as the administrator sees it.</summary>
public sealed record AdminAccount(
    Guid Id, string DisplayName, string Email, bool EmailConfirmed, bool IsOwner, bool TwoStep, DateTimeOffset? LockedUntil,
    DateTimeOffset CreatedAt, Guid OrganisationId, string OrganisationName);

/// <summary>
/// What the person who runs the portal can do: see, rename, block and delete organisations, read an organisation's
/// activity log, and help a member back into their account (another e-mail address, a link to choose a new
/// password, two-step verification off, a lock-out lifted). The administrator never sets or sees a password, and
/// has no way to open an organisation's schedules, songs or files. Every change is written to the organisation's
/// own activity log, where its owners see it. Each call checks that <c>adminId</c> is the administrator still.
/// </summary>
public sealed class PortalAdministration(
    PortalDb portal, AdministratorAccounts accounts, AuditLog audit, IMailSender mail, IServiceScopeFactory scopes, ILogger<PortalAdministration> logger)
{
    /// <summary>The most organisations or accounts one list shows.</summary>
    public const int ListLimit = 200;

    /// <summary>The most activity log entries shown for an organisation.</summary>
    public const int AuditShown = 1000;

    public async Task<PortalTotals> TotalsAsync(Guid adminId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        return new PortalTotals(
            await db.Organisations.CountAsync(cancellationToken).ConfigureAwait(false),
            await db.Users.CountAsync(cancellationToken).ConfigureAwait(false),
            await db.Organisations.CountAsync(o => o.BlockedAt != null, cancellationToken).ConfigureAwait(false),
            await db.Organisations.CountAsync(o => o.DeletionRequestedAt != null, cancellationToken).ConfigureAwait(false),
            await db.ChatReports.IgnoreQueryFilters().CountAsync(r => r.HandledAt == null, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// The reports members made in the chat: the open ones first, each group newest first. A report holds what the
    /// reporter chose to send; the administrator cannot open the chat it is about.
    /// </summary>
    public async Task<IReadOnlyList<AdminReport>> ListReportsAsync(Guid adminId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        // Over all organisations, so without the filter that keeps a context to one of them.
        var reports = await db.ChatReports.IgnoreQueryFilters().AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. reports.OrderBy(r => r.HandledAt is not null).ThenByDescending(r => r.CreatedAt).Take(ListLimit).Select(r => new AdminReport(
            r.Id, r.CreatedAt, r.OrganisationId, r.OrganisationName, r.ReporterName, r.ReportedUserId, r.ReportedName, r.ConversationName, r.MessageId is not null,
            r.Reason, r.Details, r.Quote, r.HandledAt))];
    }

    /// <summary>Marks a report as handled, or opens it again.</summary>
    public async Task SetReportHandledAsync(Guid adminId, Guid reportId, bool handled, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        var report = await db.ChatReports.IgnoreQueryFilters().SingleOrDefaultAsync(r => r.Id == reportId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        report.HandledAt = handled ? report.HandledAt ?? portal.Now : null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The organisations whose name holds <paramref name="query"/> (all of them when it is empty), by name.</summary>
    public async Task<AdminOrganisationList> ListOrganisationsAsync(Guid adminId, string? query, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        var found = db.Organisations.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(query))
        {
            var pattern = Pattern(query);
            found = found.Where(o => EF.Functions.Like(o.Name, pattern, "!"));
        }

        var total = await found.CountAsync(cancellationToken).ConfigureAwait(false);
        var rows = await found.OrderBy(o => o.Name).Take(ListLimit)
            .Select(o => new { Organisation = o, Members = db.Users.Count(u => u.OrganisationId == o.Id) })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AdminOrganisationList(
            [.. rows.Select(r => new AdminOrganisationRow(r.Organisation.Id, r.Organisation.Name, r.Members, r.Organisation.CreatedAt, r.Organisation.BlockedAt, r.Organisation.DeletionDueAt))],
            total);
    }

    /// <summary>One organisation, with its members.</summary>
    public async Task<AdminOrganisation> GetOrganisationAsync(Guid adminId, Guid organisationId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var o = await db.Organisations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == organisationId, cancellationToken).ConfigureAwait(false)
                ?? throw PortalException.NotFound();
        var members = await db.Users.AsNoTracking().Where(u => u.OrganisationId == organisationId)
            .OrderByDescending(u => u.IsOwner).ThenBy(u => u.DisplayName).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new AdminOrganisation(
            o.Id, o.Name, o.Language, o.CreatedAt, o.BlockedAt, o.DeletionDueAt,
            await db.Schedules.CountAsync(s => s.DeletedAt == null, cancellationToken).ConfigureAwait(false),
            await db.Songs.CountAsync(s => !s.Deleted, cancellationToken).ConfigureAwait(false),
            await db.AppLinks.CountAsync(cancellationToken).ConfigureAwait(false),
            [.. members.Select(u => new AdminAccountRow(u.Id, u.DisplayName, u.Email ?? string.Empty, u.IsOwner, o.Id, o.Name))]);
    }

    /// <summary>Gives the organisation another name.</summary>
    public async Task RenameOrganisationAsync(Guid adminId, Guid organisationId, string? name, CancellationToken cancellationToken = default)
    {
        var newName = OrganisationService.RequireText(name, 200, "Enter a name for the organisation.");
        await ChangeOrganisationAsync(adminId, organisationId, (db, organisation) =>
        {
            if (organisation.Name == newName)
            {
                return false;
            }

            audit.AddByAdministrator(db, organisationId, AuditAction.OrganisationRenamed, $"{organisation.Name} > {newName}");
            organisation.Name = newName;
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Blocks or unblocks the organisation. While blocked, its members and linked apps are refused and its shared
    /// links are off; nothing is removed, and unblocking brings everything back.
    /// </summary>
    public Task SetBlockedAsync(Guid adminId, Guid organisationId, bool blocked, CancellationToken cancellationToken = default) =>
        ChangeOrganisationAsync(adminId, organisationId, (db, organisation) =>
        {
            if (organisation.BlockedAt is not null == blocked)
            {
                return false;
            }

            organisation.BlockedAt = blocked ? portal.Now : null;
            audit.AddByAdministrator(db, organisationId, blocked ? AuditAction.OrganisationBlocked : AuditAction.OrganisationUnblocked);
            logger.LogWarning("Organisation {Organisation} blocked: {Blocked}", organisationId, blocked);
            return true;
        }, cancellationToken);

    /// <summary>
    /// Marks the organisation for deletion, as its owner can: everything is removed after
    /// <see cref="Organisation.RestorePeriod"/>, and until then it can be restored. <paramref name="typedName"/> must
    /// be the organisation's name, so no slip of the hand deletes one.
    /// </summary>
    public Task RequestDeletionAsync(Guid adminId, Guid organisationId, string? typedName, CancellationToken cancellationToken = default) =>
        ChangeOrganisationAsync(adminId, organisationId, (db, organisation) =>
        {
            if (!string.Equals(typedName?.Trim(), organisation.Name.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                throw PortalException.Invalid("Type the name of the organisation to delete it.");
            }

            if (organisation.DeletionRequestedAt is not null)
            {
                return false;
            }

            organisation.DeletionRequestedAt = portal.Now;
            audit.AddByAdministrator(db, organisationId, AuditAction.DeletionRequested);
            logger.LogWarning("Deletion of organisation {Organisation} requested by the administrator", organisationId);
            return true;
        }, cancellationToken);

    /// <summary>Cancels a pending deletion.</summary>
    public Task RestoreOrganisationAsync(Guid adminId, Guid organisationId, CancellationToken cancellationToken = default) =>
        ChangeOrganisationAsync(adminId, organisationId, (db, organisation) =>
        {
            if (organisation.DeletionRequestedAt is null)
            {
                return false;
            }

            organisation.DeletionRequestedAt = null;
            audit.AddByAdministrator(db, organisationId, AuditAction.DeletionCancelled);
            return true;
        }, cancellationToken);

    /// <summary>The organisation's activity log, newest first: what its owners see, and further back.</summary>
    public async Task<IReadOnlyList<AuditView>> AuditAsync(Guid adminId, Guid organisationId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        return await audit.ListForAsync(organisationId, AuditShown, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The accounts whose name or e-mail address holds <paramref name="query"/>, by name; none for an empty query.</summary>
    public async Task<IReadOnlyList<AdminAccountRow>> SearchAccountsAsync(Guid adminId, string? query, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        var pattern = Pattern(query);
        await using var db = portal.Unscoped();
        return await db.Users.AsNoTracking()
            .Where(u => EF.Functions.Like(u.Email!, pattern, "!") || EF.Functions.Like(u.DisplayName, pattern, "!"))
            .OrderBy(u => u.DisplayName).ThenBy(u => u.Email).Take(ListLimit)
            .Select(u => new AdminAccountRow(u.Id, u.DisplayName, u.Email ?? string.Empty, u.IsOwner, u.OrganisationId, u.Organisation!.Name))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>One account.</summary>
    public async Task<AdminAccount> GetAccountAsync(Guid adminId, Guid userId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        var u = await FindAsync(db, userId, cancellationToken).ConfigureAwait(false);
        return new AdminAccount(
            u.Id, u.DisplayName, u.Email ?? string.Empty, u.EmailConfirmed, u.IsOwner, u.TwoFactorEnabled,
            u.LockoutEnd > portal.Now ? u.LockoutEnd : null, u.CreatedAt, u.OrganisationId, u.Organisation!.Name);
    }

    /// <summary>
    /// Gives the account another e-mail address, for someone who lost the old mailbox. The new address counts as
    /// confirmed, the person is signed out everywhere, and the old address is told about the change.
    /// </summary>
    public async Task ChangeEmailAsync(Guid adminId, Guid userId, string? email, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        var address = MemberService.NormaliseEmail(email);
        // As Identity normalises addresses, so its own look-ups find the account.
        var normalised = address.ToUpperInvariant();
        string old;
        string language;
        await using (var db = portal.Unscoped())
        {
            var user = await FindAsync(db, userId, cancellationToken).ConfigureAwait(false);
            old = user.Email ?? string.Empty;
            if (string.Equals(old, address, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            if (await db.Users.AnyAsync(u => u.Id != userId && (u.NormalizedEmail == normalised || u.NormalizedUserName == normalised), cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.Conflict("Another account already has this e-mail address.");
            }

            user.Email = address;
            user.UserName = address;
            user.NormalizedEmail = normalised;
            user.NormalizedUserName = normalised;
            user.EmailConfirmed = true;
            EndSessions(user);
            audit.AddByAdministrator(db, user.OrganisationId, AuditAction.EmailChangedByAdministrator, $"{old} > {address}");
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            language = PortalText.Normalise(user.Language ?? user.Organisation!.Language);
        }

        logger.LogWarning("The administrator changed the e-mail address of account {Account}", userId);
        if (old.Length > 0)
        {
            await NotifyAsync(old,
                PortalText.T(language, "The e-mail address of your Cantibeam Portal account was changed"),
                PortalText.FIn(language, "The administrator of this Cantibeam Portal changed the e-mail address of your account to {0}. From now on you sign in with that address.\n\nIf you did not ask for this, contact the administrator of the portal.", address),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Mails the account's owner a link to choose a new password; the administrator never sets one. Returns false
    /// when the mail could not be sent.
    /// </summary>
    public async Task<bool> SendPasswordResetAsync(Guid adminId, Guid userId, Uri requestBase, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        // An own scope: the account is read fresh, with the security stamp the link is made from.
        await using var scope = scopes.CreateAsyncScope();
        var user = await scope.ServiceProvider.GetRequiredService<UserManager<PortalUser>>().FindByIdAsync(userId.ToString()).ConfigureAwait(false)
                   ?? throw PortalException.NotFound();
        if (!await scope.ServiceProvider.GetRequiredService<PasswordResetMail>().SendAsync(user, requestBase, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await using var db = portal.For(user.OrganisationId);
        audit.AddByAdministrator(db, user.OrganisationId, AuditAction.PasswordResetSentByAdministrator, user.Email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Turns off two-step verification for the account, for someone who lost their phone and recovery codes. The
    /// authenticator key and the recovery codes are removed, the person is signed out everywhere and told by e-mail.
    /// </summary>
    public async Task RemoveTwoStepAsync(Guid adminId, Guid userId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        string email;
        string language;
        await using (var db = portal.Unscoped())
        {
            var user = await FindAsync(db, userId, cancellationToken).ConfigureAwait(false);
            if (!user.TwoFactorEnabled)
            {
                return;
            }

            user.TwoFactorEnabled = false;
            EndSessions(user);
            audit.AddByAdministrator(db, user.OrganisationId, AuditAction.TwoStepRemovedByAdministrator, user.Email);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            // The authenticator key and the recovery codes: turning it on again starts with a new key.
            await db.UserTokens.Where(t => t.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            email = user.Email ?? string.Empty;
            language = PortalText.Normalise(user.Language ?? user.Organisation!.Language);
        }

        logger.LogWarning("The administrator turned off two-step verification of account {Account}", userId);
        if (email.Length > 0)
        {
            await NotifyAsync(email,
                PortalText.T(language, "Two-step verification of your Cantibeam Portal account was turned off"),
                PortalText.T(language, "The administrator of this Cantibeam Portal turned off two-step verification for your account. You now sign in with your password alone; turn it on again under Security.\n\nIf you did not ask for this, change your password and contact the administrator of the portal."),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Lets someone who is locked out after too many wrong attempts sign in again at once.</summary>
    public async Task LiftLockoutAsync(Guid adminId, Guid userId, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        var user = await FindAsync(db, userId, cancellationToken).ConfigureAwait(false);
        if (user.LockoutEnd is null && user.AccessFailedCount == 0)
        {
            return;
        }

        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
        audit.AddByAdministrator(db, user.OrganisationId, AuditAction.LockoutLifted, user.Email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The e-mail addresses to write to about the portal (maintenance, a change of terms): of the owners, or of
    /// everyone. Only confirmed addresses, and none of organisations that are being deleted; sorted, each once.
    /// </summary>
    public async Task<IReadOnlyList<string>> ListAddressesAsync(Guid adminId, bool ownersOnly, CancellationToken cancellationToken = default)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.Unscoped();
        var addresses = await db.Users.AsNoTracking()
            .Where(u => u.EmailConfirmed && u.Email != null && u.Organisation!.DeletionRequestedAt == null && (!ownersOnly || u.IsOwner))
            .Select(u => u.Email!).ToListAsync(cancellationToken).ConfigureAwait(false);
        logger.LogWarning("The administrator listed {Count} e-mail addresses (owners only: {OwnersOnly})", addresses.Count, ownersOnly);
        return [.. addresses.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    }

    // Loads the organisation, applies the change and saves when it says something changed.
    private async Task ChangeOrganisationAsync(Guid adminId, Guid organisationId, Func<PortalDbContext, Organisation, bool> change, CancellationToken cancellationToken)
    {
        await accounts.RequireAsync(adminId, cancellationToken).ConfigureAwait(false);
        await using var db = portal.For(organisationId);
        var organisation = await db.Organisations.SingleOrDefaultAsync(o => o.Id == organisationId, cancellationToken).ConfigureAwait(false)
                           ?? throw PortalException.NotFound();
        if (change(db, organisation))
        {
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static async Task<PortalUser> FindAsync(PortalDbContext db, Guid userId, CancellationToken cancellationToken) =>
        await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false)
        ?? throw PortalException.NotFound();

    // A new security stamp: the sign-in cookies made with the old one stop working within a minute.
    private static void EndSessions(PortalUser user)
    {
        user.SecurityStamp = Guid.NewGuid().ToString("N");
        user.ConcurrencyStamp = Guid.NewGuid().ToString();
    }

    private async Task NotifyAsync(string address, string subject, string text, CancellationToken cancellationToken)
    {
        try
        {
            await mail.SendAsync(new MailMessage(address, subject, text), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
        {
            logger.LogError(ex, "Telling an account's owner about a change by the administrator failed");
        }
    }

    private static string Pattern(string query) =>
        "%" + query.Trim().Replace("!", "!!", StringComparison.Ordinal).Replace("%", "!%", StringComparison.Ordinal).Replace("_", "!_", StringComparison.Ordinal) + "%";
}
