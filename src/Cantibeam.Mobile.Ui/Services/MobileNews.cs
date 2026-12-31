using System.Globalization;
using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>A notification for the phone to show.</summary>
/// <param name="Id">The same for the same chat or note, so a newer notification replaces the older one.</param>
/// <param name="Text">What it says; for a chat the unread messages, one on a line with the newest last.</param>
/// <param name="Route">The page of the app that opens when the person taps it.</param>
public sealed record MobileNotice(int Id, string Title, string Text, string Route)
{
    /// <summary>
    /// What the phone shows in place of the title and text where the person set it to hide what notifications say,
    /// such as on the lock screen: how many messages, not which chat or what they say. Null leaves that to the phone.
    /// </summary>
    public string? Hidden { get; init; }
}

/// <summary>
/// Notifications for new chat messages and notes, for a new task, for a reminder of a task shortly before the
/// service, and for a service the member has a task in that someone else changed. The phone asks the portal what is new: every little while as long
/// as the app is open, and now and then (the phone decides when) while it is closed. Nothing is pushed by the
/// portal, so no message passes Google or Apple. A notification for a chat shows what the new messages say when
/// this phone holds the chat key: the phone decrypts them itself, the portal cannot read them. Whether that shows
/// on the lock screen is up to the phone's own settings (<see cref="MobileNotice.Hidden"/>). Without the key it
/// only says how many messages there are.
/// </summary>
public sealed class MobileNews(MobileSession session, ChatSession chats, IMobilePlatform platform, MobileText text) : IDisposable
{
    /// <summary>"1" while notifications are on.</summary>
    internal const string OnKey = "cantibeam.notify";

    /// <summary>What was seen at the last check: per chat its last message, and the unread notes.</summary>
    internal const string SeenKey = "cantibeam.notified";

    private const int NoteLength = 140;

    /// <summary>The most messages of one chat a notification shows.</summary>
    public const int PreviewLines = 5;

    /// <summary>How many days before a service the member is reminded of a task in it.</summary>
    public const int ReminderDays = 2;

    private readonly SemaphoreSlim _checking = new(1, 1);

    /// <summary>True while the person wants notifications.</summary>
    public bool IsOn { get; private set; }

    /// <summary>How often the open app asks the portal for news.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The page the person looks at; a chat that is open on screen gets no notification.</summary>
    public string? Viewing { get; set; }

    /// <summary>Reads whether notifications are on, and keeps the phone checking while the app is closed if so.</summary>
    public async Task StartAsync()
    {
        IsOn = await platform.ReadAsync(OnKey) == "1";
        if (IsOn)
        {
            platform.WatchForNews(true);
        }
    }

    /// <summary>
    /// Turns notifications on; false when the person does not allow the app to show them. What is unread at this
    /// moment is not announced, only what comes after.
    /// </summary>
    public async Task<bool> TurnOnAsync(CancellationToken cancellationToken = default)
    {
        if (!await platform.AllowNotificationsAsync())
        {
            return false;
        }

        await platform.WriteAsync(OnKey, "1");
        await platform.WriteAsync(SeenKey, null);
        IsOn = true;
        platform.WatchForNews(true);
        await CheckAsync(cancellationToken);
        return true;
    }

    /// <summary>Turns notifications off.</summary>
    public async Task TurnOffAsync()
    {
        await platform.WriteAsync(OnKey, null);
        await platform.WriteAsync(SeenKey, null);
        IsOn = false;
        platform.WatchForNews(false);
    }

    /// <summary>
    /// Asks the portal what is new since the last check and shows a notification for each chat with new messages and
    /// each new note. Answers what was shown. Shows nothing when notifications are off, the app is not linked or the
    /// portal cannot be reached; the next check then tells.
    /// </summary>
    public async Task<IReadOnlyList<MobileNotice>> CheckAsync(CancellationToken cancellationToken = default)
    {
        await _checking.WaitAsync(cancellationToken);
        try
        {
            await session.StartAsync();
            // Read again: the phone may run this check with the app closed, and signing out turns notifications off.
            IsOn = await platform.ReadAsync(OnKey) == "1";
            if (!IsOn)
            {
                platform.WatchForNews(false);
                return [];
            }

            if (!session.IsLinked || session.Client is not { } client || session.Chat is not { } chat)
            {
                return [];
            }

            var stored = await platform.ReadAsync(SeenKey);
            var seen = Parse(stored);
            // Never empty, so the first check can be told from one that found nothing. From 2 on it knows tasks.
            var now = new Dictionary<string, long>(StringComparer.Ordinal) { ["v"] = 2 };
            var notices = new List<MobileNotice>();
            foreach (var c in await chat.ListAsync(cancellationToken))
            {
                var key = c.Id.ToString("N");
                var route = "chat/" + c.Id.ToString("D");
                now[key] = c.LastSeq;
                if (c.Unread > 0 && c.LastSeq > seen.GetValueOrDefault(key) && !string.Equals(Viewing, route, StringComparison.OrdinalIgnoreCase))
                {
                    var count = c.Unread == 1 ? text.T("New message") : text.F("{0} new messages", c.Unread);
                    notices.Add(new MobileNotice(NoticeId(c.Id), c.Name, await PreviewAsync(c, cancellationToken) ?? count, route) { Hidden = count });
                }
            }

            var overview = await client.OverviewAsync(cancellationToken);
            await session.RememberAsync(overview.Profile);
            foreach (var note in overview.UnreadNotes.Where(n => n.ToMe && !n.SentByMe))
            {
                var key = "n" + note.Id.ToString("N");
                now[key] = 1;
                if (!seen.ContainsKey(key))
                {
                    var words = note.Text.ReplaceLineEndings(" ").Trim();
                    notices.Add(new MobileNotice(NoticeId(note.Id), text.F("Note from {0}", note.AuthorName),
                        words.Length > NoteLength ? words[..NoteLength] + "…" : words, "notes"));
                }
            }

            // Tasks: a new one, a service that someone else changed, and a reminder shortly before the day. An app
            // that did not know tasks yet only notes where things stand, the first time.
            var knewTasks = seen.GetValueOrDefault("v") >= 2;
            foreach (var task in overview.Tasks.Where(t => t.RoleId is not null))
            {
                var route = "schedules/" + task.ScheduleId.ToString("D");
                var taskKey = "t" + task.RoleId!.Value.ToString("N");
                var changeKey = "m" + task.ScheduleId.ToString("N");
                var remindKey = "r" + task.RoleId.Value.ToString("N");
                var stamp = task.Modified?.UtcTicks ?? 0;
                var days = task.Date.DayNumber - overview.Today.DayNumber;
                var isNew = !seen.ContainsKey(taskKey);
                now[taskKey] = 1;
                now[changeKey] = Math.Max(stamp, now.GetValueOrDefault(changeKey));
                var remind = days is >= 0 and <= ReminderDays && task.Answer != Cantibeam.Sync.Contracts.MemberApi.Declined && !seen.ContainsKey(remindKey);
                if (days is >= 0 and <= ReminderDays && (remind || seen.ContainsKey(remindKey)))
                {
                    now[remindKey] = 1;
                }

                if (!knewTasks)
                {
                    continue;
                }

                var when = days == 0 ? text.T("Today") : days == 1 ? text.T("Tomorrow") : task.Date.ToString("ddd d MMM", text.Culture);
                if (isNew)
                {
                    notices.Add(new MobileNotice(NoticeId(task.RoleId.Value), text.F("New task: {0}", task.Role),
                        text.F("{0}, {1}. Open it to say whether you can.", task.Title, when), route));
                }
                else if (remind)
                {
                    notices.Add(new MobileNotice(NoticeId(task.RoleId.Value), text.F("{0}: {1}", when, task.Role), task.Title, route));
                }
                else if (stamp > seen.GetValueOrDefault(changeKey) && seen.ContainsKey(changeKey) && !task.ChangedByMe
                         && !string.Equals(Viewing, route, StringComparison.OrdinalIgnoreCase) && !notices.Any(n => n.Route == route))
                {
                    notices.Add(new MobileNotice(NoticeId(task.ScheduleId), task.Title, text.F("The schedule of {0} was changed.", when), route));
                }
            }

            await platform.WriteAsync(SeenKey, string.Join(';', now.Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture))));
            if (stored is null)
            {
                // The first check only notes where things stand.
                return [];
            }

            foreach (var notice in notices)
            {
                platform.Notify(notice);
            }

            return notices;
        }
        catch (PortalClientException)
        {
            return [];
        }
        catch (HttpRequestException)
        {
            return [];
        }
        finally
        {
            _checking.Release();
        }
    }

    public void Dispose() => _checking.Dispose();

    // What the unread messages of a chat say, the newest few; null when this phone cannot read them.
    private async Task<string?> PreviewAsync(ChatConversationDto chat, CancellationToken cancellationToken)
    {
        IReadOnlyList<ChatLine> unread;
        try
        {
            unread = await chats.UnreadAsync(chat, cancellationToken);
        }
        catch (Exception ex) when (ex is PortalClientException or HttpRequestException or FormatException or System.Security.Cryptography.CryptographicException)
        {
            return null; // The notification then says how many there are.
        }

        var lines = unread.TakeLast(PreviewLines).Select(line =>
        {
            var words = line.Content!.Text.ReplaceLineEndings(" ").Trim();
            if (line.Content.File is { } file)
            {
                words = words.Length == 0 ? "📎 " + file.Name : "📎 " + words;
            }

            words = words.Length > NoteLength ? words[..NoteLength] + "…" : words;
            return chat.Kind == "group" ? line.Message.SenderName + ": " + words : words;
        }).ToList();
        return lines.Count == 0 ? null : string.Join('\n', lines);
    }

    private static int NoticeId(Guid id) => id.GetHashCode() & int.MaxValue;

    private static Dictionary<string, long> Parse(string? stored)
    {
        var seen = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (var pair in (stored ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            if (at > 0 && long.TryParse(pair.AsSpan(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value))
            {
                seen[pair[..at]] = value;
            }
        }

        return seen;
    }
}
