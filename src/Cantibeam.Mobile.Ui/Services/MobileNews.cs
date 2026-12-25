using System.Globalization;
using Cantibeam.Sync.Client;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>A notification for the phone to show.</summary>
/// <param name="Id">The same for the same chat or note, so a newer notification replaces the older one.</param>
/// <param name="Route">The page of the app that opens when the person taps it.</param>
public sealed record MobileNotice(int Id, string Title, string Text, string Route);

/// <summary>
/// Notifications for new chat messages and notes. The phone asks the portal what is new: every little while as long
/// as the app is open, and now and then (the phone decides when) while it is closed. Nothing is pushed by the
/// portal, so no message passes Google or Apple. A notification never shows what a chat message says: the portal
/// cannot read it, and it stays off the lock screen.
/// </summary>
public sealed class MobileNews(MobileSession session, IMobilePlatform platform, MobileText text) : IDisposable
{
    /// <summary>"1" while notifications are on.</summary>
    internal const string OnKey = "cantibeam.notify";

    /// <summary>What was seen at the last check: per chat its last message, and the unread notes.</summary>
    internal const string SeenKey = "cantibeam.notified";

    private const int NoteLength = 140;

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
            // Never empty, so the first check can be told from one that found nothing.
            var now = new Dictionary<string, long>(StringComparer.Ordinal) { ["v"] = 1 };
            var notices = new List<MobileNotice>();
            foreach (var c in await chat.ListAsync(cancellationToken))
            {
                var key = c.Id.ToString("N");
                var route = "chat/" + c.Id.ToString("D");
                now[key] = c.LastSeq;
                if (c.Unread > 0 && c.LastSeq > seen.GetValueOrDefault(key) && !string.Equals(Viewing, route, StringComparison.OrdinalIgnoreCase))
                {
                    notices.Add(new MobileNotice(NoticeId(c.Id), c.Name, c.Unread == 1 ? text.T("New message") : text.F("{0} new messages", c.Unread), route));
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
