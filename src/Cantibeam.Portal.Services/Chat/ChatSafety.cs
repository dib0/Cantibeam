using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Chat;

/// <summary>A report a member made in the chat, as an owner reads it.</summary>
public sealed record ChatReportView(
    Guid Id, DateTimeOffset CreatedAt, string ReporterName, string ReportedName, string ConversationName, bool AboutMessage, string Reason, string Details, string Quote,
    DateTimeOffset? HandledAt);

/// <summary>
/// Blocking a member and reporting a member or a message. A block is between two members and nobody else sees it.
/// A report goes to the organisation's owners: they read it on the Organisation page, and a mail tells them there is
/// one. An owner who is reported does not get that report. The portal cannot read chat messages, so a report holds
/// only what the reporter's device sent along.
/// </summary>
public sealed class ChatSafety(PortalDb portal, IOptions<PortalOptions> options, IMailSender mail, ILogger<ChatSafety> logger)
{
    /// <summary>Handled reports are deleted this long after they were handled.</summary>
    public static readonly TimeSpan HandledLifetime = TimeSpan.FromDays(90);

    /// <summary>Every report is deleted this long after it was made, handled or not.</summary>
    public static readonly TimeSpan ReportLifetime = TimeSpan.FromDays(365);

    /// <summary>The most reports an owner is shown.</summary>
    public const int ListLimit = 200;

    /// <summary>The members <paramref name="userId"/> blocks.</summary>
    public async Task<IReadOnlyList<Guid>> BlockedAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _1 = db.ConfigureAwait(false);
        return await db.ChatBlocks.AsNoTracking().Where(b => b.UserId == userId).Select(b => b.BlockedUserId).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Blocks another member of the organisation; blocking someone twice changes nothing.</summary>
    public async Task BlockAsync(Guid userId, Guid otherId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        if (otherId == userId || !await db.Users.AnyAsync(u => u.Id == otherId && u.OrganisationId == user.OrganisationId, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.NotFound();
        }

        if (!await db.ChatBlocks.AnyAsync(b => b.UserId == userId && b.BlockedUserId == otherId, cancellationToken).ConfigureAwait(false))
        {
            db.ChatBlocks.Add(new ChatBlock { OrganisationId = user.OrganisationId, UserId = userId, BlockedUserId = otherId, CreatedAt = portal.Now });
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Takes a block away again.</summary>
    public async Task UnblockAsync(Guid userId, Guid otherId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _1 = db.ConfigureAwait(false);
        await db.ChatBlocks.Where(b => b.UserId == userId && b.BlockedUserId == otherId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Reports a member of a chat the reporter is in, or one of that member's messages there. The report is kept and
    /// the organisation's owners are told by e-mail; a mail that cannot be sent does not lose the report.
    /// </summary>
    public async Task ReportAsync(Guid userId, ChatReportRequest request, Uri requestBase, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!ChatApi.ReportReasons.Contains(request.Reason, StringComparer.Ordinal))
        {
            throw PortalException.Invalid("Choose what is wrong.");
        }

        var details = (request.Details ?? string.Empty).Trim();
        var quote = (request.Quote ?? string.Empty).Trim();
        if (details.Length > ChatReport.MaxDetailsLength)
        {
            throw PortalException.Invalid("Keep your explanation under {0} characters.", ChatReport.MaxDetailsLength);
        }

        ChatReport report;
        List<string> owners;
        string language;
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            // Only from inside a chat, and only about someone who is, or wrote, in it.
            if (request.UserId == userId
                || !await db.ChatMembers.AnyAsync(m => m.ConversationId == request.ConversationId && m.UserId == userId, cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.NotFound();
            }

            var conversation = await db.ChatConversations.AsNoTracking().SingleOrDefaultAsync(c => c.Id == request.ConversationId, cancellationToken).ConfigureAwait(false)
                               ?? throw PortalException.NotFound();
            var reported = await db.Users.AsNoTracking().SingleOrDefaultAsync(u => u.Id == request.UserId && u.OrganisationId == user.OrganisationId, cancellationToken)
                               .ConfigureAwait(false)
                           ?? throw PortalException.NotFound();
            if (request.MessageId is { } messageId)
            {
                if (!await db.ChatMessages.AnyAsync(m => m.Id == messageId && m.ConversationId == conversation.Id && m.SenderId == reported.Id, cancellationToken).ConfigureAwait(false))
                {
                    throw PortalException.NotFound();
                }
            }
            else if (!await db.ChatMembers.AnyAsync(m => m.ConversationId == conversation.Id && m.UserId == reported.Id, cancellationToken).ConfigureAwait(false))
            {
                throw PortalException.NotFound();
            }

            var since = portal.Now.AddDays(-1);
            if (await db.ChatReports.CountAsync(r => r.ReporterId == userId && r.CreatedAt > since, cancellationToken).ConfigureAwait(false) >= ChatApi.ReportsPerDay)
            {
                throw PortalException.Invalid("You sent many reports today. Try again tomorrow.");
            }

            report = new ChatReport
            {
                OrganisationId = user.OrganisationId,
                OrganisationName = Cut(user.Organisation!.Name, ChatReport.MaxNameLength),
                ReporterId = userId,
                ReporterName = Cut(user.DisplayName, ChatReport.MaxNameLength),
                ReportedUserId = reported.Id,
                ReportedName = Cut(reported.DisplayName, ChatReport.MaxNameLength),
                ConversationId = conversation.Id,
                ConversationName = conversation.Kind == ChatKind.Group ? Cut(conversation.Name, ChatReport.MaxNameLength) : string.Empty,
                MessageId = request.MessageId,
                Reason = request.Reason,
                Details = details,
                // Only with a message: the words of a message are what the reporter's device read, nothing else.
                Quote = request.MessageId is null ? string.Empty : Cut(quote, ChatReport.MaxQuoteLength),
                CreatedAt = portal.Now,
            };
            db.ChatReports.Add(report);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            language = user.Organisation.Language;
            // Not the one the report is about, and not the one who made it.
            owners = await db.Users.AsNoTracking().Where(u => u.OrganisationId == user.OrganisationId && u.IsOwner && u.Id != reported.Id && u.Id != userId && u.Email != null)
                .Select(u => u.Email!).ToListAsync(cancellationToken).ConfigureAwait(false);
        }

        logger.LogInformation("A chat report was made in organisation {Organisation}", report.OrganisationId);
        // What was reported stays on the Organisation page; the mail only says there is something to read.
        foreach (var owner in owners)
        {
            await SendAsync(new MailMessage(
                owner,
                PortalText.T(language, "A member reported something in the chat"),
                PortalText.FIn(language, "{0} reported {1} in the chat. Reason: {2}. The report is on the Organisation page.",
                    report.ReporterName, report.ReportedName, PortalText.T(language, ReasonText(report.Reason))),
                new Uri(options.Value.PublicBase(requestBase), "organisation#reports"),
                PortalText.T(language, "Open the reports")), cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The organisation's reports for an owner: the open ones first, each group newest first. An owner does not see
    /// a report about themselves. A report holds what the reporter chose to send; nobody can open the chat it is about.
    /// </summary>
    public async Task<IReadOnlyList<ChatReportView>> ListReportsAsync(Guid ownerId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(ownerId, ownerOnly: true, cancellationToken).ConfigureAwait(false);
        await using var _1 = db.ConfigureAwait(false);
        var reports = await db.ChatReports.AsNoTracking().Where(r => r.ReportedUserId != ownerId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. reports.OrderBy(r => r.HandledAt is not null).ThenByDescending(r => r.CreatedAt).Take(ListLimit).Select(r => new ChatReportView(
            r.Id, r.CreatedAt, r.ReporterName, r.ReportedName, r.ConversationName, r.MessageId is not null, r.Reason, r.Details, r.Quote, r.HandledAt))];
    }

    /// <summary>
    /// How many reports wait for this owner: not handled yet, and not about themselves. None for a member who is
    /// not an owner.
    /// </summary>
    public async Task<int> OpenReportCountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _1 = db.ConfigureAwait(false);
        return user.IsOwner
            ? await db.ChatReports.CountAsync(r => r.HandledAt == null && r.ReportedUserId != userId, cancellationToken).ConfigureAwait(false)
            : 0;
    }

    /// <summary>Marks a report as handled, or opens it again (owners, and not a report about themselves).</summary>
    public async Task SetReportHandledAsync(Guid ownerId, Guid reportId, bool handled, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(ownerId, ownerOnly: true, cancellationToken).ConfigureAwait(false);
        await using var _1 = db.ConfigureAwait(false);
        var report = await db.ChatReports.SingleOrDefaultAsync(r => r.Id == reportId && r.ReportedUserId != ownerId, cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
        report.HandledAt = handled ? report.HandledAt ?? portal.Now : null;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes reports that were handled long ago, and every report after a year.</summary>
    public async Task<int> PurgeReportsAsync(CancellationToken cancellationToken = default)
    {
        var handled = portal.Now - HandledLifetime;
        var old = portal.Now - ReportLifetime;
        await using var db = portal.Unscoped();
        return await db.ChatReports.IgnoreQueryFilters().Where(r => r.CreatedAt < old || (r.HandledAt != null && r.HandledAt < handled)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The English text of a report's reason, to translate and show.</summary>
    public static string ReasonText(string reason) => reason switch
    {
        "spam" => "Spam",
        "harassment" => "Harassment or bullying",
        "inappropriate" => "Inappropriate content",
        _ => "Something else",
    };

    /// <summary>Throws when either of two members blocks the other: they cannot write to each other directly.</summary>
    internal static async Task RequireNoBlockAsync(PortalDbContext db, Guid userId, Guid otherId, CancellationToken cancellationToken)
    {
        var blocks = await db.ChatBlocks.AsNoTracking()
            .Where(b => (b.UserId == userId && b.BlockedUserId == otherId) || (b.UserId == otherId && b.BlockedUserId == userId))
            .Select(b => b.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (blocks.Contains(userId))
        {
            throw PortalException.Invalid("You blocked this member. Unblock them to write to them.");
        }

        if (blocks.Count > 0)
        {
            throw PortalException.Invalid("You cannot write to this member.");
        }
    }

    /// <summary>Removes what a member who leaves the organisation blocked, and the blocks on them.</summary>
    internal static Task<int> RemoveUserAsync(PortalDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.ChatBlocks.Where(b => b.UserId == userId || b.BlockedUserId == userId).ExecuteDeleteAsync(cancellationToken);

    private async Task SendAsync(MailMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await mail.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (MailSender.IsDeliveryFailure(ex))
        {
            logger.LogError(ex, "Sending the mail about a chat report failed");
        }
    }

    private static string Cut(string text, int length) => text.Length > length ? text[..length] : text;
}
