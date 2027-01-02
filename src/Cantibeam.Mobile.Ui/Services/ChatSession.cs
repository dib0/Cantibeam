using Cantibeam.Sync.Client;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Mobile.Ui.Services;

/// <summary>A file the person chose on the phone.</summary>
public sealed record PickedFile(string Name, string ContentType, byte[] Data);

/// <summary>A message with what this phone could read of it; <see cref="Content"/> is null for a line it has no key for.</summary>
public sealed record ChatLine(ChatMessageDto Message, ChatContent? Content);

/// <summary>A chat as the phone has it open: its members, the keys this phone was given, and the messages read so far.</summary>
public sealed class OpenChat(Guid id)
{
    public Guid Id { get; } = id;

    public ChatConversationDetailDto? Detail { get; internal set; }

    public List<ChatLine> Lines { get; } = [];

    public long LastSeq { get; internal set; }

    public bool HasEarlier { get; internal set; }

    internal Dictionary<int, byte[]> Keys { get; } = [];

    /// <summary>
    /// The members whose security code is not the one this phone saw in this chat before, and of whom the chat
    /// itself does not say so: shown as a small notice, so the member can compare the code again.
    /// </summary>
    public List<string> CodeChanges { get; } = [];

    /// <summary>True when this phone has the key of that version.</summary>
    public bool HasKey(int version) => Keys.ContainsKey(version);

    /// <summary>True when this phone can write: it has the current key, or the chat waits for a new one it can make.</summary>
    public bool CanWrite => Detail is { } d && (Keys.ContainsKey(d.KeyVersion) || d.NeedsRekey);
}

/// <summary>
/// The chat on this phone. Messages are encrypted and decrypted here: the portal only ever gets what this class
/// encrypted. The member's private key is opened with the chat password and then kept in the phone's protected
/// storage, so the password is asked once.
/// </summary>
public sealed class ChatSession(MobileSession session, IMobilePlatform platform)
{
    /// <summary>Where the private key is kept on the phone; <see cref="MobileSession"/> removes it when the app is unlinked.</summary>
    internal const string KeyName = "cantibeam.chatkey";

    /// <summary>
    /// Where the phone keeps which security code it saw of each member in each chat, to notice when one changes;
    /// <see cref="MobileSession"/> removes it when the app is unlinked.
    /// </summary>
    internal const string CodesName = "cantibeam.chatcodes";

    // The most chat members the phone remembers a code of.
    private const int MaxCodes = 1000;

    private readonly Dictionary<(Guid User, int Version), string?> _photos = [];
    private readonly Dictionary<Guid, DateTimeOffset> _shared = [];
    private byte[]? _privateKey;
    private string? _keyOf;

    /// <summary>How often an open chat page looks for news.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(4);

    /// <summary>The member's chat account, once read.</summary>
    public ChatAccountDto? Account { get; private set; }

    /// <summary>Unread messages over all chats, as of the last time the list was read.</summary>
    public int Unread { get; private set; }

    /// <summary>Raised when <see cref="Unread"/> changed.</summary>
    public event Action? Changed;

    /// <summary>True when the member has chat keys and this phone has opened them.</summary>
    public bool IsUnlocked => _privateKey is not null && Account?.Identity is { } identity && _keyOf == identity.PublicKey;

    public Guid Me => Account?.UserId ?? Guid.Empty;

    private ChatClient Client => session.Chat ?? throw new PortalClientException(PortalFailure.Unlinked, "This phone is not linked to a portal.");

    /// <summary>Reads the chat account and, when this phone opened the keys before, the key it kept.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        Account = await Client.AccountAsync(cancellationToken);
        if (!IsUnlocked && Account.Identity is { } identity && await platform.ReadAsync(KeyName) is { } kept)
        {
            var parts = kept.Split('|');
            if (parts.Length == 2 && parts[0] == identity.PublicKey)
            {
                _privateKey = Convert.FromBase64String(parts[1]);
                _keyOf = identity.PublicKey;
            }
        }
    }

    /// <summary>Opens the keys with the chat password; false when it is not the password.</summary>
    public async Task<bool> UnlockAsync(string password)
    {
        var identity = Account?.Identity ?? throw new InvalidOperationException("No chat keys yet.");
        var key = await Task.Run(() => ChatCrypto.Unlock(identity, password));
        if (key is null)
        {
            return false;
        }

        await KeepAsync(key, identity.PublicKey);
        return true;
    }

    /// <summary>Makes chat keys under a new chat password: the first, or (<paramref name="replace"/>) over a forgotten one.</summary>
    public async Task SetUpAsync(string password, bool replace, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(password) || password.Length < 8)
        {
            throw new PortalClientException(PortalFailure.Refused, "Use at least 8 characters.");
        }

        var made = await Task.Run(() => ChatCrypto.CreateIdentity(password), cancellationToken);
        var i = made.Identity;
        Account = await Client.SetIdentityAsync(new SetIdentityRequest(i.PublicKey, i.WrappedPrivateKey, i.Salt, i.Iterations, replace), cancellationToken);
        await KeepAsync(made.PrivateKey, i.PublicKey);
    }

    /// <summary>
    /// Changes the chat password: the same keys, kept on the portal under the new password, so chats and other
    /// devices that were opened already stay as they are. False when <paramref name="current"/> is not the password.
    /// </summary>
    public async Task<bool> ChangePasswordAsync(string current, string next, CancellationToken cancellationToken = default)
    {
        var identity = Account?.Identity ?? throw new InvalidOperationException("No chat keys yet.");
        if (string.IsNullOrEmpty(next) || next.Length < 8)
        {
            throw new PortalClientException(PortalFailure.Refused, "Use at least 8 characters.");
        }

        var key = await Task.Run(() => ChatCrypto.Unlock(identity, current), cancellationToken);
        if (key is null)
        {
            return false;
        }

        var wrapped = await Task.Run(() => ChatCrypto.Wrap(key, identity.PublicKey, next, identity.Iterations), cancellationToken);
        Account = await Client.SetIdentityAsync(new SetIdentityRequest(wrapped.PublicKey, wrapped.WrappedPrivateKey, wrapped.Salt, wrapped.Iterations), cancellationToken);
        await KeepAsync(key, identity.PublicKey);
        return true;
    }

    /// <summary>Removes the key from this phone; the chat password opens it again.</summary>
    public async Task LockAsync()
    {
        _privateKey = null;
        _keyOf = null;
        await platform.WriteAsync(KeyName, null);
    }

    /// <summary>The member's chats, newest first. Also hands a chat's key to members who wait for it.</summary>
    public async Task<IReadOnlyList<ChatConversationDto>> ListAsync(CancellationToken cancellationToken = default)
    {
        var list = await Client.ListAsync(cancellationToken);
        SetUnread(list.Sum(c => c.Unread));
        if (IsUnlocked)
        {
            foreach (var waiting in list.Where(c => c.WaitingForKeys))
            {
                // Once a minute for each chat: it may be this phone itself that waits.
                if (!_shared.TryGetValue(waiting.Id, out var last) || DateTimeOffset.UtcNow - last > TimeSpan.FromMinutes(1))
                {
                    _shared[waiting.Id] = DateTimeOffset.UtcNow;
                    await RefreshAsync(new OpenChat(waiting.Id), cancellationToken);
                }
            }
        }

        return list;
    }

    /// <summary>Counts the unread messages again, for the menu.</summary>
    public async Task CountAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            SetUnread((await Client.ListAsync(cancellationToken)).Sum(c => c.Unread));
        }
        catch (PortalClientException)
        {
            // The menu simply keeps the number it had.
        }
    }

    /// <summary>
    /// What others wrote in a chat that the member has not read yet, oldest first and decrypted, for a notification:
    /// the newest page of it at most. Nothing is marked as read. Empty when this phone does not hold the chat key
    /// (the member locked the chats, or never entered the chat password here) or cannot read the messages yet.
    /// </summary>
    public async Task<IReadOnlyList<ChatLine>> UnreadAsync(ChatConversationDto summary, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(summary);
        if (!IsUnlocked)
        {
            // The phone may ask with the app closed: the key it kept is read first.
            await StartAsync(cancellationToken);
        }

        if (!IsUnlocked || summary.Unread <= 0)
        {
            return [];
        }

        var chat = new OpenChat(summary.Id);
        Unwrap(chat, await Client.GetAsync(summary.Id, cancellationToken));
        Take(chat, (await Client.MessagesAsync(summary.Id, cancellationToken: cancellationToken)).Messages);
        var read = summary.LastSeq - summary.Unread;
        return [.. chat.Lines.Where(l => l.Message.Seq > read && l.Content is not null && l.Message.SenderId != Me
            && !(l.Message.SenderId is { } sender && IsBlocked(sender)))];
    }

    public Task<ChatChoicesDto> ChoicesAsync(CancellationToken cancellationToken = default) => Client.ChoicesAsync(cancellationToken);

    /// <summary>Opens a chat: its members and keys, and the latest messages.</summary>
    public async Task<OpenChat> OpenAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var chat = new OpenChat(id);
        await RefreshAsync(chat, cancellationToken);
        var page = await Client.MessagesAsync(id, cancellationToken: cancellationToken);
        Take(chat, page.Messages);
        chat.HasEarlier = page.HasEarlier;
        chat.LastSeq = page.LastSeq;
        await ReadAsync(chat, cancellationToken);
        await NoteCodesAsync(chat);
        return chat;
    }

    /// <summary>
    /// Compares each member's security code with the one this phone saw in this chat before. The chat's key is given
    /// to a member with new chat keys without asking; this is what tells the member that it happened, also when the
    /// portal's own line about it is missing. Nothing is asked: a notice, as other chat apps give.
    /// </summary>
    private async Task NoteCodesAsync(OpenChat chat)
    {
        if (chat.Detail is not { } detail)
        {
            return;
        }

        // Read each time: unlinking the app removes it from the phone.
        var codes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in (await platform.ReadAsync(CodesName) ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (pair.Split('=') is [var name, var seen])
            {
                codes[name] = seen;
            }
        }

        var changed = false;
        foreach (var member in detail.Members.Where(m => m.UserId != Me && ChatCrypto.IsPublicKey(m.PublicKey)))
        {
            var name = chat.Id.ToString("N") + member.UserId.ToString("N");
            var code = ChatCrypto.SecurityCode(member.PublicKey!).Replace(" ", string.Empty, StringComparison.Ordinal);
            if (codes.TryGetValue(name, out var seen))
            {
                var at = seen.IndexOf(':', StringComparison.Ordinal);
                if (at < 0 || seen[..at] == code)
                {
                    continue;
                }

                // The chat's own line about the new chat password already says it; only a change without one is news.
                _ = long.TryParse(seen[(at + 1)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var since);
                var told = chat.Lines.Any(l => l.Message.Event == ChatApi.Events.NewKeys && l.Message.SenderId == member.UserId && l.Message.Seq > since);
                if (!told && !chat.CodeChanges.Contains(member.Name))
                {
                    chat.CodeChanges.Add(member.Name);
                }
            }

            codes.Remove(name); // So the newest are last, and the oldest go first when there are too many.
            codes[name] = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{code}:{chat.LastSeq}");
            changed = true;
        }

        if (changed)
        {
            foreach (var old in codes.Keys.Take(Math.Max(0, codes.Count - MaxCodes)).ToList())
            {
                codes.Remove(old);
            }

            await platform.WriteAsync(CodesName, string.Join(';', codes.Select(c => c.Key + "=" + c.Value)));
        }
    }

    /// <summary>
    /// Reads the chat's members and keys again, and gives the chat's key to members who have chat keys but not this
    /// chat's key yet (new in it, or with a new chat password).
    /// </summary>
    public async Task RefreshAsync(OpenChat chat, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var detail = await Client.GetAsync(chat.Id, cancellationToken);
        Unwrap(chat, detail);
        var waiting = detail.Members.Where(m => !m.HasKey && m.PublicKey is not null).ToList();
        if (waiting.Count > 0 && !detail.NeedsRekey && chat.Keys.TryGetValue(detail.KeyVersion, out var key)
            && Envelopes(waiting.Select(m => (m.UserId, m.PublicKey)), key, chat.Id, detail.KeyVersion) is { Count: > 0 } envelopes)
        {
            try
            {
                Unwrap(chat, await Client.PutKeysAsync(chat.Id, new ChatKeysRequest(detail.KeyVersion, envelopes), cancellationToken));
            }
            catch (PortalClientException ex) when (ex.Failure is PortalFailure.Changed or PortalFailure.Refused)
            {
                // Another member's device did it, or will.
            }
        }
    }

    // The chat's key for each of these members. A member whose public key cannot be used is left out: they wait for
    // a key, and the chat goes on for everyone else.
    private static Dictionary<Guid, string> Envelopes(IEnumerable<(Guid Id, string? PublicKey)> members, byte[] key, Guid chatId, int version)
    {
        var envelopes = new Dictionary<Guid, string>();
        foreach (var (id, publicKey) in members)
        {
            if (ChatCrypto.TryWrapKey(key, publicKey, chatId, version) is { } envelope)
            {
                envelopes[id] = envelope;
            }
        }

        return envelopes;
    }

    /// <summary>
    /// Looks for news in an open chat. True when something changed on screen. A chat that waited for its key and now
    /// has it is read again from the start.
    /// </summary>
    public async Task<bool> NewsAsync(OpenChat chat, long lastSeqOnPortal, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var changed = false;
        if (chat.Detail is { NeedsRekey: false } d && !chat.HasKey(d.KeyVersion))
        {
            await RefreshAsync(chat, cancellationToken);
            if (chat.HasKey(chat.Detail!.KeyVersion))
            {
                var all = chat.Lines.Select(l => l.Message).ToList();
                chat.Lines.Clear();
                Take(chat, all);
                changed = true;
            }
        }

        if (lastSeqOnPortal <= chat.LastSeq)
        {
            return changed;
        }

        ChatMessagesDto page;
        var system = false;
        do
        {
            page = await Client.MessagesAsync(chat.Id, after: chat.LastSeq, cancellationToken: cancellationToken);
            system |= page.Messages.Any(m => m.Kind == "system");
            if (page.Messages.Any(m => !chat.HasKey(m.KeyVersion)))
            {
                await RefreshAsync(chat, cancellationToken);
            }

            Take(chat, page.Messages);
            chat.LastSeq = page.Messages.Count > 0 ? page.Messages[^1].Seq : page.LastSeq;
            foreach (var gone in page.Deleted)
            {
                MarkDeleted(chat, gone);
            }
        }
        while (page.Messages.Count > 0 && chat.LastSeq < page.LastSeq);

        if (system)
        {
            await RefreshAsync(chat, cancellationToken); // Members or the name changed.
        }

        await ReadAsync(chat, cancellationToken);
        await NoteCodesAsync(chat);
        return true;
    }

    /// <summary>Reads the page of messages before the earliest one shown.</summary>
    public async Task EarlierAsync(OpenChat chat, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var page = await Client.MessagesAsync(chat.Id, before: chat.Lines.Count > 0 ? chat.Lines[0].Message.Seq : 1, cancellationToken: cancellationToken);
        Take(chat, page.Messages);
        chat.HasEarlier = page.HasEarlier;
    }

    /// <summary>Encrypts and sends a message. After someone left, a new key is made first.</summary>
    public async Task SendAsync(OpenChat chat, string text, ChatAttachment? file = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        var id = Guid.NewGuid();
        for (var attempt = 0; ; attempt++)
        {
            if (chat.Detail!.NeedsRekey)
            {
                await RekeyAsync(chat, cancellationToken);
            }

            var version = chat.Detail!.KeyVersion;
            if (!chat.Keys.TryGetValue(version, out var key))
            {
                throw new PortalClientException(PortalFailure.Refused, "You can read and write here once another member of this chat opens their chats.");
            }

            var body = ChatCrypto.Encrypt(key, chat.Id, version, Me, new ChatContent(text, file));
            try
            {
                // What others wrote in between comes with the next look for news; the line is not counted as read yet.
                Take(chat, [await Client.SendAsync(chat.Id, new NewChatMessageRequest(id, version, body, file?.Id), cancellationToken)]);
                return;
            }
            catch (PortalClientException ex) when (ex.Failure == PortalFailure.Changed && attempt < 2)
            {
                await RefreshAsync(chat, cancellationToken); // The chat's key changed: encrypt again with the new one.
            }
        }
    }

    /// <summary>Encrypts a file on the phone, uploads it and sends the message that holds its key.</summary>
    public async Task SendFileAsync(OpenChat chat, PickedFile file, string text, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(file);
        if (file.Data.Length == 0)
        {
            throw new PortalClientException(PortalFailure.Refused, "This file could not be read, or it is too large to share.");
        }

        if (Account is { } account && file.Data.Length > account.MaxFileBytes - 64)
        {
            throw new PortalClientException(PortalFailure.Refused, "This file is too large to share.");
        }

        var (cipher, key, iv) = ChatCrypto.EncryptFile(file.Data);
        var stored = await Client.UploadFileAsync(chat.Id, cipher, cancellationToken);
        await SendAsync(chat, text, new ChatAttachment(stored.Id, file.Name, file.ContentType, file.Data.Length, key, iv), cancellationToken);
    }

    /// <summary>A shared file, decrypted; null when the portal no longer has it or it cannot be opened.</summary>
    public async Task<byte[]?> FileAsync(ChatAttachment file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        return await Client.DownloadFileAsync(file.Id, cancellationToken) is { } cipher ? ChatCrypto.DecryptFile(cipher, file.Key, file.Iv) : null;
    }

    /// <summary>True when this member blocks <paramref name="userId"/>: their messages are left out.</summary>
    public bool IsBlocked(Guid userId) => Account?.Blocked?.Contains(userId) == true;

    /// <summary>Blocks a member, or takes the block away.</summary>
    public async Task SetBlockedAsync(Guid userId, bool blocked, CancellationToken cancellationToken = default)
    {
        if (blocked)
        {
            await Client.BlockAsync(userId, cancellationToken);
        }
        else
        {
            await Client.UnblockAsync(userId, cancellationToken);
        }

        Account = await Client.AccountAsync(cancellationToken);
    }

    /// <summary>
    /// Reports a member of the chat, or one of their messages, to the people who run the portal.
    /// <paramref name="quote"/> is the message's text, which the portal cannot read itself; null leaves it out.
    /// </summary>
    public Task ReportAsync(OpenChat chat, Guid userId, Guid? messageId, string reason, string? details, string? quote, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        return Client.ReportAsync(new ChatReportRequest(chat.Id, userId, messageId, reason, details, messageId is null ? null : quote), cancellationToken);
    }

    public async Task DeleteMessageAsync(OpenChat chat, Guid messageId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        await Client.DeleteMessageAsync(messageId, cancellationToken);
        MarkDeleted(chat, messageId);
    }

    /// <summary>Starts a chat: a group with a name, or a direct chat with the one member given. Answers its id.</summary>
    public async Task<Guid> CreateAsync(string kind, string? name, IReadOnlyCollection<Guid> memberIds, IEnumerable<ChatPersonDto> people, Guid? scheduleId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(memberIds);
        var mine = Account?.Identity ?? throw new InvalidOperationException("No chat keys yet.");
        var id = Guid.NewGuid();
        var key = ChatCrypto.NewConversationKey();
        var keys = Envelopes(people.Where(p => p.Id != Me && memberIds.Contains(p.Id)).Select(p => (p.Id, p.PublicKey)), key, id, 1);
        keys[Me] = ChatCrypto.WrapKey(key, mine.PublicKey, id, 1);
        var detail = await Client.CreateAsync(new NewConversationRequest(id, kind, name, [.. memberIds], keys, scheduleId), cancellationToken);
        return detail.Summary.Id;
    }

    public async Task RenameAsync(OpenChat chat, string name, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        Unwrap(chat, await Client.RenameAsync(chat.Id, name, cancellationToken));
    }

    /// <summary>Adds a member, with the chat's key when that member has chat keys already.</summary>
    public async Task AddMemberAsync(OpenChat chat, ChatPersonDto person, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(person);
        var detail = chat.Detail!;
        var envelope = person.PublicKey is not null && !detail.NeedsRekey && chat.Keys.TryGetValue(detail.KeyVersion, out var key)
            ? ChatCrypto.TryWrapKey(key, person.PublicKey, chat.Id, detail.KeyVersion)
            : null;
        Unwrap(chat, await Client.AddMemberAsync(chat.Id, new AddChatMemberRequest(person.Id, envelope), cancellationToken));
    }

    public async Task SetAdminAsync(OpenChat chat, Guid memberId, bool isAdmin, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        Unwrap(chat, await Client.SetAdminAsync(chat.Id, memberId, isAdmin, cancellationToken));
    }

    /// <summary>Removes a member, or (with the member's own id) leaves the group.</summary>
    public async Task RemoveMemberAsync(OpenChat chat, Guid memberId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(chat);
        await Client.RemoveMemberAsync(chat.Id, memberId, cancellationToken);
        if (memberId != Me)
        {
            await RefreshAsync(chat, cancellationToken);
        }
    }

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => Client.DeleteAsync(id, cancellationToken);

    /// <summary>The member's own name, as others see it.</summary>
    public async Task SetNameAsync(string name, CancellationToken cancellationToken = default)
    {
        await Client.SetNameAsync(name, cancellationToken);
        Account = await Client.AccountAsync(cancellationToken);
    }

    public async Task SetPhotoAsync(byte[] picture, CancellationToken cancellationToken = default) =>
        Account = await Client.SetPhotoAsync(picture, cancellationToken);

    public async Task RemovePhotoAsync(CancellationToken cancellationToken = default)
    {
        await Client.RemovePhotoAsync(cancellationToken);
        Account = await Client.AccountAsync(cancellationToken);
    }

    /// <summary>A member's profile photo as an address a page can show; null without one.</summary>
    public async Task<string?> PhotoAsync(Guid userId, int version, CancellationToken cancellationToken = default)
    {
        if (version <= 0 || session.Chat is null)
        {
            return null;
        }

        if (!_photos.TryGetValue((userId, version), out var address))
        {
            try
            {
                address = await Client.PhotoAsync(userId, version, cancellationToken) is { } photo
                    ? $"data:{photo.ContentType};base64,{Convert.ToBase64String(photo.Data)}"
                    : null;
            }
            catch (PortalClientException)
            {
                return null;
            }

            _photos[(userId, version)] = address;
        }

        return address;
    }

    /// <summary>The organisation's logo as an address a page can show; null without one.</summary>
    public async Task<string?> LogoAsync(int version, CancellationToken cancellationToken = default)
    {
        if (version <= 0 || session.Chat is null)
        {
            return null;
        }

        if (!_photos.TryGetValue((Guid.Empty, version), out var address))
        {
            try
            {
                address = await Client.LogoAsync(version, cancellationToken) is { } logo ? $"data:{logo.ContentType};base64,{Convert.ToBase64String(logo.Data)}" : null;
            }
            catch (PortalClientException)
            {
                return null;
            }

            _photos[(Guid.Empty, version)] = address;
        }

        return address;
    }

    private async Task RekeyAsync(OpenChat chat, CancellationToken cancellationToken)
    {
        var detail = chat.Detail!;
        var key = ChatCrypto.NewConversationKey();
        var version = detail.KeyVersion + 1;
        try
        {
            Unwrap(chat, await Client.PutKeysAsync(chat.Id, new ChatKeysRequest(version,
                Envelopes(detail.Members.Select(m => (m.UserId, m.PublicKey)), key, chat.Id, version)), cancellationToken));
        }
        catch (PortalClientException ex) when (ex.Failure is PortalFailure.Changed or PortalFailure.Refused)
        {
            await RefreshAsync(chat, cancellationToken); // Another member's device was first.
        }
    }

    private async Task ReadAsync(OpenChat chat, CancellationToken cancellationToken)
    {
        try
        {
            await Client.MarkReadAsync(chat.Id, chat.LastSeq, cancellationToken);
        }
        catch (PortalClientException)
        {
            // Stays unread until the next time.
        }
    }

    private async Task KeepAsync(byte[] privateKey, string publicKey)
    {
        _privateKey = privateKey;
        _keyOf = publicKey;
        await platform.WriteAsync(KeyName, publicKey + "|" + Convert.ToBase64String(privateKey));
    }

    private void Unwrap(OpenChat chat, ChatConversationDetailDto detail)
    {
        chat.Detail = detail;
        foreach (var key in detail.Keys.Where(k => !chat.Keys.ContainsKey(k.Version)))
        {
            if (_privateKey is not null && ChatCrypto.UnwrapKey(key.Envelope, _privateKey, chat.Id, key.Version) is { } bytes)
            {
                chat.Keys[key.Version] = bytes;
            }
        }
    }

    private static void Take(OpenChat chat, IEnumerable<ChatMessageDto> messages)
    {
        foreach (var message in messages.Where(m => chat.Lines.TrueForAll(l => l.Message.Id != m.Id)))
        {
            var content = message.Kind == "text" && !message.Deleted && chat.Keys.TryGetValue(message.KeyVersion, out var key)
                ? ChatCrypto.Decrypt(key, chat.Id, message)
                : null;
            chat.Lines.Add(new ChatLine(message, content));
        }

        chat.Lines.Sort((a, b) => a.Message.Seq.CompareTo(b.Message.Seq));
    }

    private static void MarkDeleted(OpenChat chat, Guid messageId)
    {
        var at = chat.Lines.FindIndex(l => l.Message.Id == messageId);
        if (at >= 0)
        {
            chat.Lines[at] = new ChatLine(chat.Lines[at].Message with { Deleted = true }, null);
        }
    }

    private void SetUnread(int unread)
    {
        if (Unread != unread)
        {
            Unread = unread;
            Changed?.Invoke();
        }
    }
}
