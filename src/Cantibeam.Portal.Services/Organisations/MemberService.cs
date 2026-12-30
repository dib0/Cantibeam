using System.Net.Mail;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MailMessage = Cantibeam.Portal.Services.Mail.MailMessage;

namespace Cantibeam.Portal.Services.Organisations;

/// <summary>A member as listed for the organisation.</summary>
public sealed record MemberView(Guid Id, string DisplayName, string Email, bool IsOwner, bool CanLinkApps, bool TwoFactorEnabled, DateTimeOffset CreatedAt);

/// <summary>An invitation not yet accepted.</summary>
public sealed record InvitationView(Guid Id, string Email, DateTimeOffset ExpiresAt);

/// <summary>What an invitation link shows before it is accepted.</summary>
public sealed record InvitationInfo(string OrganisationName, string Email, string Language);

/// <summary>The signed-in user's own details.</summary>
/// <param name="AssistantsEnabled">True when the organisation lets members connect AI assistants.</param>
public sealed record ProfileView(Guid Id, string DisplayName, string Email, string? Language, string EffectiveLanguage, bool IsOwner, bool MayLinkApps, string OrganisationName, bool AssistantsEnabled = false, bool NoteMails = true);

/// <summary>Members, invitations, owners and the members' own profiles.</summary>
public sealed class MemberService(PortalDb portal, UserManager<PortalUser> users, IMailSender mail, MailThrottle throttle, AuditLog audit, Storage.OrganisationFiles files, ILogger<MemberService> logger)
{
    /// <summary>The members of the user's organisation, owners first.</summary>
    public async Task<IReadOnlyList<MemberView>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        await portal.RequireMemberAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var members = await db.Users.AsNoTracking().Where(u => u.OrganisationId == db.CurrentOrganisationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. members.OrderByDescending(m => m.IsOwner).ThenBy(m => m.DisplayName, StringComparer.CurrentCultureIgnoreCase)
            .Select(m => new MemberView(m.Id, m.DisplayName, m.Email ?? string.Empty, m.IsOwner, m.CanLinkApps, m.TwoFactorEnabled, m.CreatedAt))];
    }

    /// <summary>The invitations not yet accepted or expired (owners only).</summary>
    public async Task<IReadOnlyList<InvitationView>> ListInvitationsAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var now = portal.Now;
        var open = await db.Invitations.AsNoTracking().Where(i => i.AcceptedAt == null && i.ExpiresAt > now).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. open.OrderBy(i => i.Email, StringComparer.OrdinalIgnoreCase).Select(i => new InvitationView(i.Id, i.Email, i.ExpiresAt))];
    }

    /// <summary>
    /// Invites someone by e-mail (owners only). <paramref name="acceptUrl"/> makes the link from the token.
    /// An address that already has an account is refused, since an account belongs to one organisation; only for
    /// the owner's own members does the message say why.
    /// </summary>
    public async Task InviteAsync(Guid userId, string email, Func<string, Uri> acceptUrl, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(acceptUrl);
        var address = NormaliseEmail(email);
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        if (await users.FindByEmailAsync(address).ConfigureAwait(false) is { } existing)
        {
            // Members of the owner's own organisation are listed for the owner anyway; about anyone else the answer
            // is general, so inviting cannot be used to find out who has an account elsewhere on the portal.
            throw existing.OrganisationId == owner.OrganisationId
                ? PortalException.Invalid("{0} is already a member of your organisation.", address)
                : PortalException.Invalid(OrganisationService.SomethingWentWrong);
        }

        if (!await throttle.TryMailAsync(address, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.Invalid("This address already got several e-mails from the portal today. Please try again tomorrow.");
        }

        // A new invitation replaces an earlier one to the same address.
        await db.Invitations.Where(i => i.Email == address && i.AcceptedAt == null).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        var token = Secrets.NewToken();
        db.Invitations.Add(new Invitation
        {
            OrganisationId = owner.OrganisationId,
            Email = address,
            TokenHash = Secrets.Hash(token),
            InvitedById = owner.Id,
            CreatedAt = portal.Now,
            ExpiresAt = portal.Now + Invitation.Lifetime,
        });
        audit.Add(db, owner.OrganisationId, owner, AuditAction.MemberInvited, address);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        var language = owner.Organisation!.Language;
        try
        {
            await mail.SendAsync(new MailMessage(
                address,
                PortalText.FIn(language, "Invitation to {0} on Cantibeam Portal", owner.Organisation.Name),
                PortalText.FIn(language, "{0} invites you to plan services with {1} on Cantibeam Portal.\n\nThe invitation is valid for 7 days.", owner.DisplayName, owner.Organisation.Name),
                acceptUrl(token),
                PortalText.T(language, "Accept the invitation")), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
        {
            // The invitation stays (an owner can send it again, which replaces it); the owner is told the mail failed.
            logger.LogError(ex, "Sending the invitation e-mail failed");
            throw PortalException.Invalid("The invitation was saved, but the e-mail could not be sent. Ask the administrator to check the mail settings, then send the invitation again.");
        }

        logger.LogInformation("Invitation sent for organisation {Organisation}", owner.OrganisationId);
    }

    /// <summary>Withdraws an invitation (owners only).</summary>
    public async Task RevokeInvitationAsync(Guid userId, Guid invitationId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var email = await db.Invitations.Where(i => i.Id == invitationId).Select(i => i.Email).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (email is null)
        {
            return;
        }

        await db.Invitations.Where(i => i.Id == invitationId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        audit.Add(db, owner.OrganisationId, owner, AuditAction.InvitationWithdrawn, email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>What an invitation link is for; null when it is unknown, used, expired or its organisation is being deleted.</summary>
    public async Task<InvitationInfo?> GetInvitationAsync(string token, CancellationToken cancellationToken = default)
    {
        var (invitation, organisation) = await FindInvitationAsync(token, cancellationToken).ConfigureAwait(false);
        return invitation is null ? null : new InvitationInfo(organisation!.Name, invitation.Email, organisation.Language);
    }

    /// <summary>Accepts an invitation: creates the account with the user's own password. Returns the user or Identity's errors.</summary>
    public async Task<(PortalUser? User, IReadOnlyList<string> Errors)> AcceptInvitationAsync(string token, string displayName, string password, CancellationToken cancellationToken = default)
    {
        var name = OrganisationService.RequireText(displayName, 200, "Enter your name.");
        var (invitation, organisation) = await FindInvitationAsync(token, cancellationToken).ConfigureAwait(false);
        if (invitation is null)
        {
            throw PortalException.Invalid("This invitation is no longer valid. Ask for a new one.");
        }

        var user = new PortalUser
        {
            UserName = invitation.Email,
            Email = invitation.Email,
            // The invitation reached this address, so it is confirmed.
            EmailConfirmed = true,
            DisplayName = name,
            OrganisationId = organisation!.Id,
            CreatedAt = portal.Now,
        };
        var result = await users.CreateAsync(user, password ?? string.Empty).ConfigureAwait(false);
        if (!result.Succeeded)
        {
            return (null, [.. result.Errors.Select(e => e.Description)]);
        }

        await using var db = portal.For(organisation.Id);
        await db.Invitations.Where(i => i.Id == invitation.Id).ExecuteUpdateAsync(s => s.SetProperty(i => i.AcceptedAt, portal.Now), cancellationToken).ConfigureAwait(false);
        audit.Add(db, organisation.Id, user, AuditAction.MemberJoined, user.Email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return (user, []);
    }

    /// <summary>
    /// Makes a member an owner, or an owner a member again (owners only). The last owner cannot step down, so the
    /// organisation can always be managed; to hand it over, make the other person owner first.
    /// </summary>
    public async Task SetOwnerAsync(Guid userId, Guid memberId, bool isOwner, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var member = await FindMemberAsync(db, memberId, cancellationToken).ConfigureAwait(false);
        if (!isOwner && member.IsOwner && await OwnerCountAsync(db, cancellationToken).ConfigureAwait(false) <= 1)
        {
            throw PortalException.Invalid("An organisation needs at least one owner. Make someone else owner first.");
        }

        member.IsOwner = isOwner;
        // A new security stamp makes signed-in sessions of this member pick up the new role. Done here rather
        // than through UserManager, whose context may hold an older copy of the account.
        member.SecurityStamp = Guid.NewGuid().ToString("N");
        audit.Add(db, owner.OrganisationId, owner, isOwner ? AuditAction.OwnerRightsGiven : AuditAction.OwnerRightsTaken, member.Email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Allows or stops a member linking Cantibeam apps (owners only). Stopping it also removes the apps the member
    /// linked before.
    /// </summary>
    public async Task SetCanLinkAppsAsync(Guid userId, Guid memberId, bool canLink, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var member = await FindMemberAsync(db, memberId, cancellationToken).ConfigureAwait(false);
        member.CanLinkApps = canLink;
        audit.Add(db, owner.OrganisationId, owner, canLink ? AuditAction.AppLinkingAllowed : AuditAction.AppLinkingTakenAway, member.Email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (!member.MayLinkApps)
        {
            await db.AppLinks.Where(l => l.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Removes a member from the organisation (owners only): the account is deleted at once, with the member's
    /// app links, notes, chat keys and chats with one other member. Schedules they made and what they wrote in groups stay. The last owner cannot be removed.
    /// </summary>
    public async Task RemoveAsync(Guid userId, Guid memberId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var owner = await portal.RequireOwnerAsync(db, userId, cancellationToken).ConfigureAwait(false);
        var member = await FindMemberAsync(db, memberId, cancellationToken).ConfigureAwait(false);
        if (member.IsOwner && await OwnerCountAsync(db, cancellationToken).ConfigureAwait(false) <= 1)
        {
            throw PortalException.Invalid("An organisation needs at least one owner. Make someone else owner first.");
        }

        await Chat.ChatService.RemoveUserAsync(db, files, member, portal.Now, cancellationToken).ConfigureAwait(false);
        await db.AppLinks.Where(l => l.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Notes.Where(n => n.AuthorId == memberId || n.RecipientId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Unavailabilities.Where(u => u.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.SongNotes.Where(n => n.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.SongProposals.Where(p => p.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Schedules.Where(s => s.LockedById == memberId)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.LockedById, (Guid?)null).SetProperty(x => x.LockedUntil, (DateTimeOffset?)null), cancellationToken).ConfigureAwait(false);
        await db.UserTokens.Where(t => t.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.UserLogins.Where(t => t.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.UserClaims.Where(t => t.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.UserRoles.Where(t => t.UserId == memberId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.Users.Where(u => u.Id == memberId && u.OrganisationId == db.CurrentOrganisationId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        db.Entry(member).State = EntityState.Detached;
        audit.Add(db, owner.OrganisationId, owner, AuditAction.MemberRemoved, member.Email);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        logger.LogInformation("Member {Member} removed from organisation {Organisation}", memberId, member.OrganisationId);
    }

    /// <summary>The signed-in user's profile, with the language the portal uses for them.</summary>
    public async Task<ProfileView> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var user = await portal.RequireMemberAsync(db, userId, cancellationToken).ConfigureAwait(false);
        return new ProfileView(user.Id, user.DisplayName, user.Email ?? string.Empty, user.Language,
            PortalText.Normalise(user.Language ?? user.Organisation!.Language), user.IsOwner, user.MayLinkApps, user.Organisation!.Name, user.Organisation.McpEnabled, !user.NoNoteMails);
    }

    /// <summary>
    /// Changes the user's name and language (null follows the organisation's language), and whether new notes are
    /// e-mailed to them (null keeps it).
    /// </summary>
    public async Task UpdateProfileAsync(Guid userId, string displayName, string? language, bool? noteMails = null, CancellationToken cancellationToken = default)
    {
        var name = OrganisationService.RequireText(displayName, 200, "Enter your name.");
        if (language is not null && !PortalText.IsSupported(language))
        {
            throw PortalException.Invalid("Choose one of the languages in the list.");
        }

        await using var db = await OpenAsync(userId, cancellationToken).ConfigureAwait(false);
        var user = await portal.RequireMemberAsync(db, userId, cancellationToken).ConfigureAwait(false);
        user.DisplayName = name;
        user.Language = language;
        user.NoNoteMails = noteMails is { } wanted ? !wanted : user.NoNoteMails;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The language for a user: their own choice, else their organisation's; null for an unknown user. Read at
    /// every request, so a change shows at once.
    /// </summary>
    public async Task<string?> LanguageOfAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var db = portal.Unscoped();
        var found = await db.Users.Where(u => u.Id == userId).Select(u => new { u.Language, Organisation = u.Organisation!.Language })
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : PortalText.Normalise(found.Language ?? found.Organisation);
    }

    internal static string NormaliseEmail(string? email)
    {
        var trimmed = email?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > 256 || !MailAddress.TryCreate(trimmed, out var address) || address.Address != trimmed)
        {
            throw PortalException.Invalid("Enter a valid e-mail address.");
        }

        return trimmed;
    }

    private async Task<PortalDbContext> OpenAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var lookup = portal.Unscoped();
        var organisationId = await lookup.Users.Where(u => u.Id == userId).Select(u => (Guid?)u.OrganisationId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return portal.For(organisationId ?? throw PortalException.Forbidden());
    }

    private static async Task<PortalUser> FindMemberAsync(PortalDbContext db, Guid memberId, CancellationToken cancellationToken) =>
        await db.Users.SingleOrDefaultAsync(u => u.Id == memberId && u.OrganisationId == db.CurrentOrganisationId, cancellationToken).ConfigureAwait(false)
        ?? throw PortalException.NotFound();

    private static Task<int> OwnerCountAsync(PortalDbContext db, CancellationToken cancellationToken) =>
        db.Users.CountAsync(u => u.OrganisationId == db.CurrentOrganisationId && u.IsOwner, cancellationToken);

    private async Task<(Invitation? Invitation, Organisation? Organisation)> FindInvitationAsync(string token, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 100)
        {
            return (null, null);
        }

        await using var db = portal.Unscoped();
        var hash = Secrets.Hash(token);
        // An invitation is found by its token alone, so the organisation filter is lifted for this one lookup.
        var invitation = await db.Invitations.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(i => i.TokenHash == hash, cancellationToken).ConfigureAwait(false);
        if (invitation is null || invitation.AcceptedAt is not null || invitation.ExpiresAt <= portal.Now)
        {
            return (null, null);
        }

        var organisation = await db.Organisations.AsNoTracking().SingleOrDefaultAsync(o => o.Id == invitation.OrganisationId, cancellationToken).ConfigureAwait(false);
        return organisation is not { IsOpen: true } ? (null, null) : (invitation, organisation);
    }
}
