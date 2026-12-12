using System.Globalization;
using System.Net;
using Cantibeam.Portal.Services.Hosting;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Cantibeam.Portal.Services.Mail;

/// <summary>An e-mail to send.</summary>
/// <param name="To">The recipient's address.</param>
/// <param name="Subject">The subject line.</param>
/// <param name="Text">The plain-text body.</param>
/// <param name="Link">An optional address the mail asks the reader to open; shown as a button in the HTML part.</param>
/// <param name="LinkText">The button text.</param>
public sealed record MailMessage(string To, string Subject, string Text, Uri? Link = null, string? LinkText = null);

/// <summary>Sends the portal's e-mails.</summary>
public interface IMailSender
{
    Task SendAsync(MailMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// Sends mail through the SMTP server in the settings; without one, writes each message as an .eml file in
/// <c>&lt;data&gt;/mail</c>, so a test installation works without a mail server.
/// </summary>
public sealed class MailSender(IOptions<SmtpOptions> smtp, IOptions<PortalOptions> portal, ILogger<MailSender> logger) : IMailSender
{
    public async Task SendAsync(MailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var mime = Build(message, smtp.Value.From);
        var settings = smtp.Value;
        if (string.IsNullOrWhiteSpace(settings.Host))
        {
            var directory = Path.Combine(portal.Value.DataPath, "mail");
            Directory.CreateDirectory(directory);
            var file = Path.Combine(directory, $"{DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}-{Guid.NewGuid():N}.eml");
            await mime.WriteToAsync(file, cancellationToken).ConfigureAwait(false);
            logger.LogInformation("No SMTP server set: mail to {Recipient} written to {File}", message.To, file);
            return;
        }

        using var client = new SmtpClient();
        var security = settings.Security.Trim().ToUpperInvariant() switch
        {
            "SSLONCONNECT" => SecureSocketOptions.SslOnConnect,
            "NONE" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls,
        };
        await client.ConnectAsync(settings.Host, settings.Port, security, cancellationToken).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(settings.UserName))
        {
            await client.AuthenticateAsync(settings.UserName, settings.Password, cancellationToken).ConfigureAwait(false);
        }

        await client.SendAsync(mime, cancellationToken).ConfigureAwait(false);
        await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// True for the errors a failed delivery raises (no connection, a timeout, a failed TLS handshake, refused login,
    /// a rejected address, a full disk for the .eml fallback): callers log these and carry on, other errors are bugs
    /// and propagate.
    /// </summary>
    public static bool IsDeliveryFailure(Exception error) =>
        error is IOException or InvalidOperationException or System.Net.Sockets.SocketException or UnauthorizedAccessException
            or TimeoutException or SslHandshakeException
            or MailKit.ServiceNotConnectedException or MailKit.ProtocolException or SmtpCommandException or AuthenticationException
            or ParseException;

    /// <summary>The MIME message: plain text plus a simple, accessible HTML version.</summary>
    internal static MimeMessage Build(MailMessage message, string from)
    {
        var mime = new MimeMessage();
        mime.From.Add(MailboxAddress.Parse(from));
        mime.To.Add(MailboxAddress.Parse(message.To));
        mime.Subject = message.Subject;
        var text = message.Link is null ? message.Text : $"{message.Text}\n\n{message.Link}";
        var paragraphs = string.Concat(message.Text.Split("\n\n").Select(p => $"<p>{WebUtility.HtmlEncode(p).Replace("\n", "<br>", StringComparison.Ordinal)}</p>"));
        var button = message.Link is null
            ? string.Empty
            : $"""<p><a href="{WebUtility.HtmlEncode(message.Link.ToString())}" style="display:inline-block;padding:12px 22px;border-radius:999px;background:#f3b556;color:#1d1404;font-weight:600;text-decoration:none">{WebUtility.HtmlEncode(message.LinkText ?? message.Link.ToString())}</a></p><p style="color:#555">{WebUtility.HtmlEncode(message.Link.ToString())}</p>""";
        var html = $"""<!DOCTYPE html><html><body style="font-family:Inter,Segoe UI,Arial,sans-serif;font-size:16px;line-height:1.6;color:#14110a">{paragraphs}{button}</body></html>""";
        mime.Body = new BodyBuilder { TextBody = text, HtmlBody = html }.ToMessageBody();
        return mime;
    }
}
