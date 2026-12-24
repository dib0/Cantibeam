using System.Buffers.Text;
using System.Text;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Organisations;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MailMessage = Cantibeam.Portal.Services.Mail.MailMessage;

namespace Cantibeam.Portal.Services.Security;

/// <summary>
/// Mails someone the link to choose a new password: asked for by themselves on the sign-in page, or sent by the
/// portal's administrator. Nobody but the owner of the mailbox ever sets the password.
/// </summary>
public sealed class PasswordResetMail(
    UserManager<PortalUser> users, MemberService members, IMailSender mail, IOptions<PortalOptions> options, ILogger<PasswordResetMail> logger)
{
    /// <summary>
    /// Mails <paramref name="user"/> a link that works for one day, in their own language. Returns false (and
    /// logs) when the mail could not be sent. <paramref name="requestBase"/> is the portal's address as the current
    /// request came in, used when the settings do not name one.
    /// </summary>
    public async Task<bool> SendAsync(PortalUser user, Uri requestBase, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(requestBase);
        if (string.IsNullOrEmpty(user.Email))
        {
            return false;
        }

        var code = Base64Url.EncodeToString(Encoding.UTF8.GetBytes(await users.GeneratePasswordResetTokenAsync(user).ConfigureAwait(false)));
        var link = new Uri(options.Value.PublicBase(requestBase), $"account/reset-password?email={Uri.EscapeDataString(user.Email)}&code={code}");
        var language = await members.LanguageOfAsync(user.Id, cancellationToken).ConfigureAwait(false) ?? PortalText.Current;
        try
        {
            await mail.SendAsync(new MailMessage(
                user.Email,
                PortalText.T(language, "Choose a new password for Cantibeam Portal"),
                PortalText.T(language, "Someone asked to reset the password of your Cantibeam Portal account. If that was you, choose a new password with the button below. The link works for one day.\n\nIf you did not ask for this, ignore this e-mail; your password stays the same."),
                link,
                PortalText.T(language, "Choose a new password")), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
        {
            logger.LogError(ex, "Sending the password reset e-mail failed");
            return false;
        }
    }
}
