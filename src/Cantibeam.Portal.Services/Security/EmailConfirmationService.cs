using System.Buffers.Text;
using System.Text;
using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Organisations;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using MailMessage = Cantibeam.Portal.Services.Mail.MailMessage;

namespace Cantibeam.Portal.Services.Security;

/// <summary>
/// Confirms the e-mail address of a new account. Registering creates the owner without confirmation; signing in
/// is refused until the link mailed by <see cref="SendAsync"/> was opened. Invited people need no confirmation:
/// they got the invitation at that address. Registrations never confirmed are removed after
/// <see cref="UnconfirmedLifetime"/>, so nobody can hold someone else's address.
/// </summary>
public sealed class EmailConfirmationService(
    PortalDb portal, UserManager<PortalUser> users, IMailSender mail, MailThrottle throttle, MemberService members, OrganisationService organisations,
    ILogger<EmailConfirmationService> logger)
{
    /// <summary>How long a registration may stay unconfirmed before it is removed.</summary>
    public static readonly TimeSpan UnconfirmedLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// Mails <paramref name="user"/> a confirmation link. <paramref name="confirmUrl"/> builds the link from the user id
    /// and the code. Returns false (and logs) when the mail could not be sent, or the address had its share of
    /// account mails today (<see cref="MailThrottle"/>): the person can ask for a new one later.
    /// </summary>
    public async Task<bool> SendAsync(PortalUser user, Func<Guid, string, Uri> confirmUrl, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(confirmUrl);
        if (user.EmailConfirmed || string.IsNullOrEmpty(user.Email))
        {
            return false;
        }

        if (!await throttle.TryMailAsync(user.Email, cancellationToken).ConfigureAwait(false))
        {
            logger.LogWarning("Confirmation e-mail not sent: the address had {Limit} account e-mails today", MailThrottle.MailsPerAddressPerDay);
            return false;
        }

        var code = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(await users.GenerateEmailConfirmationTokenAsync(user).ConfigureAwait(false)));
        var language = await members.LanguageOfAsync(user.Id, cancellationToken).ConfigureAwait(false) ?? "en";
        try
        {
            await mail.SendAsync(new MailMessage(
                user.Email,
                PortalText.T(language, "Confirm your e-mail address for Cantibeam Portal"),
                PortalText.T(language, "Welcome to Cantibeam Portal. Confirm that this is your e-mail address with the button below; after that you can sign in. The link works for one day.\n\nIf you did not register, ignore this e-mail: the account is removed after 7 days."),
                confirmUrl(user.Id, code),
                PortalText.T(language, "Confirm my e-mail address")), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
        {
            logger.LogError(ex, "Sending the confirmation e-mail failed");
            return false;
        }
    }

    /// <summary>
    /// Mails a new link to an unconfirmed account with this address. Does nothing for unknown or confirmed
    /// addresses, so the answer never reveals who has an account.
    /// </summary>
    public async Task ResendAsync(string? email, Func<Guid, string, Uri> confirmUrl, CancellationToken cancellationToken = default)
    {
        var user = string.IsNullOrWhiteSpace(email) ? null : await users.FindByEmailAsync(email.Trim()).ConfigureAwait(false);
        if (user is { EmailConfirmed: false })
        {
            await SendAsync(user, confirmUrl, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Confirms the address with the code from the link. False for an unknown user or a wrong or expired code.</summary>
    public async Task<bool> ConfirmAsync(string? userId, string? code)
    {
        if (!Guid.TryParse(userId, out var id) || string.IsNullOrEmpty(code) || code.Length > 4096)
        {
            return false;
        }

        string token;
        try
        {
            token = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(code));
        }
        catch (FormatException)
        {
            return false;
        }

        var user = await users.FindByIdAsync(id.ToString()).ConfigureAwait(false);
        if (user is null)
        {
            return false;
        }

        if (user.EmailConfirmed)
        {
            // A second click on the same link: nothing to do, and nothing wrong.
            return true;
        }

        var result = await users.ConfirmEmailAsync(user, token).ConfigureAwait(false);
        if (result.Succeeded)
        {
            logger.LogInformation("E-mail address of user {User} confirmed", user.Id);
        }

        return result.Succeeded;
    }

    /// <summary>
    /// Marks the address as confirmed without a code, for flows that already proved it (a password reset through
    /// a mailed link).
    /// </summary>
    public async Task MarkConfirmedAsync(PortalUser user)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (!user.EmailConfirmed)
        {
            user.EmailConfirmed = true;
            await users.UpdateAsync(user).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Removes accounts left unconfirmed for longer than <see cref="UnconfirmedLifetime"/>, with their organisation
    /// when nobody in it confirmed an address (which is the case for every abandoned registration). Returns the
    /// number of accounts removed.
    /// </summary>
    public async Task<int> PurgeUnconfirmedAsync(CancellationToken cancellationToken = default)
    {
        var due = portal.Now - UnconfirmedLifetime;
        List<(Guid User, Guid Organisation, bool OrganisationConfirmed)> stale;
        await using (var db = portal.Unscoped())
        {
            var rows = await db.Users.Where(u => !u.EmailConfirmed && u.CreatedAt <= due)
                .Select(u => new { u.Id, u.OrganisationId, Confirmed = db.Users.Any(o => o.OrganisationId == u.OrganisationId && o.EmailConfirmed) })
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            stale = [.. rows.Select(r => (r.Id, r.OrganisationId, r.Confirmed))];
        }

        foreach (var organisation in stale.Where(s => !s.OrganisationConfirmed).Select(s => s.Organisation).Distinct())
        {
            await organisations.PurgeAsync(organisation, cancellationToken).ConfigureAwait(false);
        }

        foreach (var (userId, _, _) in stale.Where(s => s.OrganisationConfirmed))
        {
            var user = await users.FindByIdAsync(userId.ToString()).ConfigureAwait(false);
            if (user is not null)
            {
                await users.DeleteAsync(user).ConfigureAwait(false);
            }
        }

        if (stale.Count > 0)
        {
            logger.LogInformation("Removed {Count} unconfirmed accounts", stale.Count);
        }

        return stale.Count;
    }
}
