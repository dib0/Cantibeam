using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Services.Chat;

/// <summary>A member's profile photo.</summary>
public sealed record PhotoContent(byte[] Data, string ContentType);

/// <summary>
/// Chats between the members of an organisation: groups with admins, two members writing to each other, shared
/// files, and temporary groups that disappear with the service they are about. The portal keeps who is in which
/// chat and passes messages on; the messages and files themselves are encrypted on the members' devices with keys
/// the portal never has, so nothing here can read them. What the portal does see: the members, the names of
/// groups, when a message was sent and by whom, and how large it is.
/// </summary>
public sealed class ChatService(PortalDb portal, OrganisationFiles files, IOptions<PortalOptions> options)
{
    /// <summary>A file that was uploaded but never sent in a message is removed after this long.</summary>
    public static readonly TimeSpan UnsentFileLifetime = TimeSpan.FromDays(1);

    /// <summary>How long a deleted message is reported to devices that may still show it.</summary>
    public static readonly TimeSpan DeletedNoticeTime = TimeSpan.FromMinutes(15);

    private const int PublicKeyBytes = 65;
    private const int EnvelopeBytes = 65 + 12 + 32 + 16;

    /// <summary>The largest shared file, in bytes (the encrypted form, which is a little larger than the file).</summary>
    public long MaxFileBytes => (long)Math.Max(1, options.Value.MaxChatFileMegabytes) * 1024 * 1024 + 64;

    /// <summary>Who uses the chat, their keys and the portal's limits.</summary>
    public async Task<ChatAccountDto> AccountAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var identity = await db.ChatIdentities.AsNoTracking().SingleOrDefaultAsync(i => i.UserId == userId, cancellationToken).ConfigureAwait(false);
        var photo = await db.ProfilePhotos.Where(p => p.UserId == userId).Select(p => (int?)p.Version).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var blocked = await db.ChatBlocks.AsNoTracking().Where(b => b.UserId == userId).Select(b => b.BlockedUserId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ChatAccountDto(user.Id, user.DisplayName, photo ?? 0,
            identity is null ? null : new ChatIdentityDto(identity.PublicKey, identity.WrappedPrivateKey, identity.Salt, identity.Iterations, identity.Version),
            MaxFileBytes, Math.Max(0, options.Value.ChatFileDays), blocked);
    }

    /// <summary>
    /// Stores the member's chat keys. The same public key with another wrapped private key is a changed chat password.
    /// Another public key replaces the keys (only with <see cref="SetIdentityRequest.Replace"/>): the member loses
    /// the keys of every chat until another member's device encrypts them again for the new public key.
    /// </summary>
    public async Task<ChatAccountDto> SetIdentityAsync(Guid userId, SetIdentityRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // A point that is not on the curve would stop every device that encrypts a chat key for this member.
        if (!IsBase64(request.PublicKey, PublicKeyBytes, PublicKeyBytes) || !Cantibeam.Sync.Client.ChatCrypto.IsPublicKey(request.PublicKey)
            || !IsBase64(request.WrappedPrivateKey, 100, 440) || !IsBase64(request.Salt, 16, 32)
            || request.Iterations is < ChatApi.MinIterations or > 10_000_000)
        {
            throw PortalException.Invalid("These chat keys cannot be used.");
        }

        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var identity = await db.ChatIdentities.SingleOrDefaultAsync(i => i.UserId == userId, cancellationToken).ConfigureAwait(false);
            if (identity is null)
            {
                identity = new ChatIdentity { UserId = userId, OrganisationId = user.OrganisationId, CreatedAt = portal.Now, Version = 1 };
                db.ChatIdentities.Add(identity);
            }
            else if (identity.PublicKey != request.PublicKey)
            {
                if (!request.Replace)
                {
                    throw PortalException.Conflict("You already set a chat password, on another device. Enter that password here.");
                }

                identity.Version++;
                await db.ChatKeys.Where(k => k.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                var mine = await db.ChatMembers.Where(m => m.UserId == userId).Select(m => m.ConversationId).ToListAsync(cancellationToken).ConfigureAwait(false);
                foreach (var conversation in await db.ChatConversations.Where(c => mine.Contains(c.Id)).ToListAsync(cancellationToken).ConfigureAwait(false))
                {
                    Append(db, conversation, SystemLine(conversation, ChatApi.Events.NewKeys, user.DisplayName, user));
                }
            }

            identity.PublicKey = request.PublicKey;
            identity.WrappedPrivateKey = request.WrappedPrivateKey;
            identity.Salt = request.Salt;
            identity.Iterations = request.Iterations;
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return await AccountAsync(userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Changes the member's name, as on the profile page.</summary>
    public async Task SetNameAsync(Guid userId, string name, CancellationToken cancellationToken = default)
    {
        var text = OrganisationService.RequireText(name, 200, "Enter your name.");
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        user.DisplayName = text;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sets the member's profile photo: a JPEG, PNG or WebP picture of at most <see cref="ProfilePhoto.MaxBytes"/>,
    /// which the member's device scaled down. Returns its version.
    /// </summary>
    public async Task<int> SetPhotoAsync(Guid userId, Stream content, CancellationToken cancellationToken = default)
    {
        var (data, type) = await ReadPictureAsync(content, cancellationToken).ConfigureAwait(false);
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var photo = await db.ProfilePhotos.SingleOrDefaultAsync(p => p.UserId == userId, cancellationToken).ConfigureAwait(false);
        if (photo is null)
        {
            photo = new ProfilePhoto { UserId = userId, OrganisationId = user.OrganisationId, Version = 0 };
            db.ProfilePhotos.Add(photo);
        }

        photo.Data = data;
        photo.ContentType = type;
        photo.Version++;
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return photo.Version;
    }

    /// <summary>Sets the member's profile photo and answers the member's chat account with the new photo version.</summary>
    public async Task<ChatAccountDto> AccountWithPhotoAsync(Guid userId, Stream content, CancellationToken cancellationToken = default)
    {
        await SetPhotoAsync(userId, content, cancellationToken).ConfigureAwait(false);
        return await AccountAsync(userId, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes the member's profile photo.</summary>
    public async Task RemovePhotoAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        await db.ProfilePhotos.Where(p => p.UserId == userId).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The profile photo of a member of the same organisation, or null without one.</summary>
    public async Task<PhotoContent?> PhotoAsync(Guid userId, Guid ofUserId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var photo = await db.ProfilePhotos.AsNoTracking().SingleOrDefaultAsync(p => p.UserId == ofUserId, cancellationToken).ConfigureAwait(false);
        return photo is null ? null : new PhotoContent(photo.Data, photo.ContentType);
    }

    /// <summary>Everyone a chat can be started with, and the coming services a temporary group can be made for.</summary>
    public async Task<ChatChoicesDto> ChoicesAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var people = await PeopleAsync(db, null, cancellationToken).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(portal.Now.UtcDateTime);
        var services = await db.Schedules.AsNoTracking().Where(s => s.Date >= today).Select(s => new { s.Id, s.Date, s.Title })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var ids = services.Select(s => s.Id).ToList();
        var roles = await db.ScheduleRoles.AsNoTracking().Where(r => ids.Contains(r.ScheduleId) && r.UserId != null)
            .Select(r => new { r.ScheduleId, UserId = r.UserId!.Value }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var mine = await (from m in db.ChatMembers
                          join c in db.ChatConversations on m.ConversationId equals c.Id
                          where m.UserId == userId && c.ScheduleId != null
                          select new { ScheduleId = c.ScheduleId!.Value, c.Id }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ChatChoicesDto(
            [.. people.Values.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)],
            [.. services.OrderBy(s => s.Date).ThenBy(s => s.Title, StringComparer.CurrentCulture).Select(s => new ChatServiceDto(
                s.Id, s.Date, s.Title,
                [.. roles.Where(r => r.ScheduleId == s.Id && people.ContainsKey(r.UserId)).Select(r => r.UserId).Distinct()],
                mine.FirstOrDefault(m => m.ScheduleId == s.Id)?.Id))]);
    }

    /// <summary>The member's chats, the one with the newest message first.</summary>
    public async Task<List<ChatConversationDto>> ListAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var rows = await (from m in db.ChatMembers.AsNoTracking()
                          join c in db.ChatConversations.AsNoTracking() on m.ConversationId equals c.Id
                          where m.UserId == userId
                          select new { Conversation = c, m.LastReadSeq }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var summaries = await SummariesAsync(db, user, [.. rows.Select(r => (r.Conversation, r.LastReadSeq))], cancellationToken).ConfigureAwait(false);
        return [.. summaries.OrderByDescending(s => s.LastMessageAt)];
    }

    /// <summary>How many messages in all the member's chats the member has not seen yet.</summary>
    public async Task<int> UnreadAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var rows = await (from m in db.ChatMembers.AsNoTracking()
                          join c in db.ChatConversations.AsNoTracking() on m.ConversationId equals c.Id
                          where m.UserId == userId
                          select new { c.LastSeq, m.LastReadSeq }).ToListAsync(cancellationToken).ConfigureAwait(false);
        return (int)Math.Min(int.MaxValue, rows.Sum(r => Math.Max(0, r.LastSeq - r.LastReadSeq)));
    }

    /// <summary>
    /// Starts a group, or a chat with one other member. Two members only ever have one chat together: asking again
    /// returns it. The maker of a group is its admin.
    /// </summary>
    public async Task<ChatConversationDetailDto> CreateAsync(Guid userId, NewConversationRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var direct = string.Equals(request.Kind, "direct", StringComparison.Ordinal);
        if (!direct && !string.Equals(request.Kind, "group", StringComparison.Ordinal))
        {
            throw PortalException.Invalid("Choose a group or one member.");
        }

        var others = (request.MemberIds ?? []).Where(id => id != userId).Distinct().ToList();
        var name = direct ? string.Empty : OrganisationService.RequireText(request.Name, 100, "Enter a name for the group.");
        if (direct && others.Count != 1)
        {
            throw PortalException.Invalid("Choose the member to write to.");
        }

        if (others.Count + 1 > ChatApi.MaxMembers)
        {
            throw PortalException.Invalid("A group holds at most {0} members.", ChatApi.MaxMembers);
        }

        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        Guid id;
        await using (db.ConfigureAwait(false))
        {
            var known = await db.Users.Where(u => others.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId).Select(u => u.Id)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            if (known.Count != others.Count)
            {
                throw PortalException.NotFound();
            }

            if (direct)
            {
                await ChatSafety.RequireNoBlockAsync(db, userId, others[0], cancellationToken).ConfigureAwait(false);
            }

            var directKey = direct ? DirectKeyOf(userId, others[0]) : null;
            var existing = direct
                ? await db.ChatConversations.Where(c => c.DirectKey == directKey).Select(c => (Guid?)c.Id).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
                : null;
            if (existing is { } found)
            {
                id = found;
            }
            else
            {
                if (request.Id == Guid.Empty || await db.ChatConversations.IgnoreQueryFilters().AnyAsync(c => c.Id == request.Id, cancellationToken).ConfigureAwait(false))
                {
                    throw PortalException.Invalid("This chat cannot be made. Try again.");
                }

                if (request.ScheduleId is { } scheduleId && (direct || !await db.Schedules.AnyAsync(s => s.Id == scheduleId, cancellationToken).ConfigureAwait(false)))
                {
                    throw PortalException.NotFound();
                }

                var now = portal.Now;
                var conversation = new ChatConversation
                {
                    Id = request.Id,
                    OrganisationId = user.OrganisationId,
                    Kind = direct ? ChatKind.Direct : ChatKind.Group,
                    Name = name,
                    DirectKey = directKey,
                    ScheduleId = request.ScheduleId,
                    CreatedById = userId,
                    CreatedAt = now,
                    LastMessageAt = now,
                };
                db.ChatConversations.Add(conversation);
                var members = others.Prepend(userId).ToList();
                foreach (var member in members)
                {
                    db.ChatMembers.Add(new ChatMember
                    {
                        OrganisationId = user.OrganisationId, ConversationId = conversation.Id, UserId = member,
                        IsAdmin = !direct && member == userId, JoinedAt = now,
                    });
                }

                AddKeys(db, conversation, request.Keys, members, []);
                if (!direct)
                {
                    Append(db, conversation, SystemLine(conversation, ChatApi.Events.Created, name, user));
                }

                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                id = conversation.Id;
            }
        }

        return await GetAsync(userId, id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>A chat with its members and the asking member's keys of it.</summary>
    public async Task<ChatConversationDetailDto> GetAsync(Guid userId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var (conversation, me) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
        return await DetailAsync(db, user, conversation, me, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Renames a group (its admins only).</summary>
    public Task<ChatConversationDetailDto> RenameAsync(Guid userId, Guid conversationId, string name, CancellationToken cancellationToken = default)
    {
        var text = OrganisationService.RequireText(name, 100, "Enter a name for the group.");
        return ChangeAsync(userId, conversationId, adminOnly: true, (db, user, conversation, _) =>
        {
            conversation.Name = text;
            Append(db, conversation, SystemLine(conversation, ChatApi.Events.Renamed, text, user));
            return Task.CompletedTask;
        }, cancellationToken);
    }

    /// <summary>Deletes a group with its messages and files, for everyone (its admins only).</summary>
    public async Task DeleteAsync(Guid userId, Guid conversationId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var (conversation, me) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
        RequireGroupAdmin(conversation, me);
        await DeleteConversationsAsync(db, files, [conversation.Id], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds a member to a group (its admins only). <paramref name="request"/> carries the chat's current key encrypted
    /// for the new member; without it they can read once a member's device has done that.
    /// </summary>
    public Task<ChatConversationDetailDto> AddMemberAsync(Guid userId, Guid conversationId, AddChatMemberRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ChangeAsync(userId, conversationId, adminOnly: true, async (db, user, conversation, _) =>
        {
            var added = await db.Users.Where(u => u.Id == request.UserId && u.OrganisationId == db.CurrentOrganisationId).Select(u => u.DisplayName)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? throw PortalException.NotFound();
            var count = await db.ChatMembers.CountAsync(m => m.ConversationId == conversationId, cancellationToken).ConfigureAwait(false);
            if (await db.ChatMembers.AnyAsync(m => m.ConversationId == conversationId && m.UserId == request.UserId, cancellationToken).ConfigureAwait(false))
            {
                return;
            }

            if (count >= ChatApi.MaxMembers)
            {
                throw PortalException.Invalid("A group holds at most {0} members.", ChatApi.MaxMembers);
            }

            db.ChatMembers.Add(new ChatMember
            {
                OrganisationId = conversation.OrganisationId, ConversationId = conversationId, UserId = request.UserId,
                JoinedAt = portal.Now, LastReadSeq = conversation.LastSeq,
            });
            if (request.Envelope is not null)
            {
                AddKeys(db, conversation, new Dictionary<Guid, string> { [request.UserId] = request.Envelope }, [request.UserId], []);
            }

            Append(db, conversation, SystemLine(conversation, ChatApi.Events.Added, added, user));
        }, cancellationToken);
    }

    /// <summary>Makes a member of a group admin, or an admin a plain member (its admins only). A group keeps at least one admin.</summary>
    public Task<ChatConversationDetailDto> SetAdminAsync(Guid userId, Guid conversationId, Guid memberId, bool isAdmin, CancellationToken cancellationToken = default) =>
        ChangeAsync(userId, conversationId, adminOnly: true, async (db, _, _, _) =>
        {
            var members = await db.ChatMembers.Where(m => m.ConversationId == conversationId).ToListAsync(cancellationToken).ConfigureAwait(false);
            var member = members.SingleOrDefault(m => m.UserId == memberId) ?? throw PortalException.NotFound();
            if (!isAdmin && member.IsAdmin && members.Count(m => m.IsAdmin) <= 1)
            {
                throw PortalException.Invalid("A group needs at least one admin. Make someone else admin first.");
            }

            member.IsAdmin = isAdmin;
        }, cancellationToken);

    /// <summary>
    /// Removes a member from a group (its admins), or leaves it (the member themselves). The chat then needs a new
    /// key, which the next device to write makes, so whoever left cannot read what follows. A group whose last admin
    /// leaves gets its longest-standing member as admin; a group nobody is left in is deleted. Returns false when the
    /// group is gone.
    /// </summary>
    public async Task<bool> RemoveMemberAsync(Guid userId, Guid conversationId, Guid memberId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var (conversation, me) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
        if (conversation.Kind != ChatKind.Group || (memberId != userId && !me.IsAdmin))
        {
            throw PortalException.Forbidden();
        }

        var name = memberId == userId
            ? user.DisplayName
            : await db.Users.Where(u => u.Id == memberId).Select(u => u.DisplayName).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false) ?? string.Empty;
        if (!await db.ChatMembers.AnyAsync(m => m.ConversationId == conversationId && m.UserId == memberId, cancellationToken).ConfigureAwait(false))
        {
            throw PortalException.NotFound();
        }

        var stays = await TakeOutAsync(db, files, conversation, memberId, memberId == userId ? ChatApi.Events.Left : ChatApi.Events.Removed, name, user, portal.Now, cancellationToken).ConfigureAwait(false);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return stays;
    }

    /// <summary>
    /// Stores keys of a chat that a member's device encrypted for other members: of the current version for members
    /// who have none yet, or of the next version for everyone, after someone left.
    /// </summary>
    public Task<ChatConversationDetailDto> PutKeysAsync(Guid userId, Guid conversationId, ChatKeysRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ChangeAsync(userId, conversationId, adminOnly: false, async (db, _, conversation, _) =>
        {
            var members = await db.ChatMembers.Where(m => m.ConversationId == conversationId).Select(m => m.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);
            if (request.Version == conversation.KeyVersion + 1)
            {
                if (request.Envelopes is null || !request.Envelopes.ContainsKey(userId))
                {
                    throw PortalException.Invalid("These chat keys cannot be used.");
                }

                conversation.KeyVersion = request.Version;
                conversation.NeedsRekey = false;
                AddKeys(db, conversation, request.Envelopes, members, []);
            }
            else if (request.Version == conversation.KeyVersion)
            {
                var have = await db.ChatKeys.Where(k => k.ConversationId == conversationId && k.Version == request.Version).Select(k => k.UserId)
                    .ToListAsync(cancellationToken).ConfigureAwait(false);
                AddKeys(db, conversation, request.Envelopes, members, have);
            }
            else
            {
                throw PortalException.Conflict("This chat changed in the meantime. Try again.");
            }
        }, cancellationToken);
    }

    /// <summary>
    /// Messages of a chat, oldest first: those after <paramref name="after"/>, or the ones just before
    /// <paramref name="before"/>, or the newest. At most <see cref="ChatApi.PageSize"/> at a time.
    /// </summary>
    public async Task<ChatMessagesDto> MessagesAsync(Guid userId, Guid conversationId, long? after, long? before, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var (conversation, _) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
        var query = db.ChatMessages.AsNoTracking().Where(m => m.ConversationId == conversationId);
        List<ChatMessage> messages;
        if (after is { } from)
        {
            messages = await query.Where(m => m.Seq > from).OrderBy(m => m.Seq).Take(ChatApi.PageSize).ToListAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var until = before ?? long.MaxValue;
            messages = await query.Where(m => m.Seq < until).OrderByDescending(m => m.Seq).Take(ChatApi.PageSize).ToListAsync(cancellationToken).ConfigureAwait(false);
            messages.Reverse();
        }

        var senders = messages.Where(m => m.SenderId is not null).Select(m => m.SenderId!.Value).Distinct().ToList();
        var names = await db.Users.AsNoTracking().Where(u => senders.Contains(u.Id) && u.OrganisationId == db.CurrentOrganisationId)
            .ToDictionaryAsync(u => u.Id, u => u.DisplayName, cancellationToken).ConfigureAwait(false);
        var since = portal.Now - DeletedNoticeTime;
        var deleted = await query.Where(m => m.DeletedAt != null && m.DeletedAt > since).Select(m => m.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ChatMessagesDto(
            [.. messages.Select(m => Message(m, m.SenderId is { } id && names.TryGetValue(id, out var name) ? name : m.SenderName))],
            messages.Count > 0 && messages[0].Seq > 1, conversation.LastSeq, deleted);
    }

    /// <summary>
    /// Adds a message a member's device encrypted with the chat's current key. Refused with a conflict when the key
    /// changed or must change first; the device then fetches the chat again and encrypts anew.
    /// </summary>
    public async Task<ChatMessageDto> SendAsync(Guid userId, Guid conversationId, NewChatMessageRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Id == Guid.Empty || request.Body is null || request.Body.Length > ChatMessage.MaxBodyLength || !IsBase64(request.Body, 12 + 16 + 1, ChatMessage.MaxBodyLength))
        {
            throw PortalException.Invalid("This message cannot be sent. It may be too long.");
        }

        for (var attempt = 1; ; attempt++)
        {
            var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
            await using var _ = db.ConfigureAwait(false);
            var (conversation, me) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
            var sent = await db.ChatMessages.AsNoTracking().SingleOrDefaultAsync(m => m.Id == request.Id, cancellationToken).ConfigureAwait(false);
            if (sent is not null)
            {
                // The same message again, after a lost answer.
                return sent.ConversationId == conversationId && sent.SenderId == userId ? Message(sent, user.DisplayName) : throw PortalException.Forbidden();
            }

            if (conversation.Kind == ChatKind.Direct)
            {
                var other = await db.ChatMembers.AsNoTracking().Where(m => m.ConversationId == conversationId && m.UserId != userId).Select(m => m.UserId)
                    .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
                await ChatSafety.RequireNoBlockAsync(db, userId, other, cancellationToken).ConfigureAwait(false);
            }

            if (conversation.NeedsRekey || request.KeyVersion != conversation.KeyVersion)
            {
                throw PortalException.Conflict("This chat changed in the meantime. Try again.");
            }

            if (request.FileId is { } fileId)
            {
                var file = await db.ChatFiles.SingleOrDefaultAsync(f => f.Id == fileId && f.ConversationId == conversationId && f.UploaderId == userId && !f.Sent, cancellationToken)
                    .ConfigureAwait(false) ?? throw PortalException.NotFound();
                file.Sent = true;
            }

            var message = new ChatMessage
            {
                Id = request.Id, OrganisationId = conversation.OrganisationId, ConversationId = conversationId, Kind = ChatMessageKind.Text,
                SenderId = userId, SenderName = user.DisplayName, SentAt = portal.Now, KeyVersion = request.KeyVersion, Body = request.Body, FileId = request.FileId,
            };
            Append(db, conversation, message);
            me.LastReadSeq = message.Seq;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return Message(message, user.DisplayName);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
                // Someone else wrote at the same moment and took this number.
                await Task.Delay(TimeSpan.FromMilliseconds(15 * attempt), portal.Clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Notes the newest message the member has seen.</summary>
    public async Task MarkReadAsync(Guid userId, Guid conversationId, long seq, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var (conversation, me) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
        var read = Math.Clamp(seq, me.LastReadSeq, conversation.LastSeq);
        await db.ChatMembers.Where(m => m.Id == me.Id).ExecuteUpdateAsync(m => m.SetProperty(x => x.LastReadSeq, read), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a message for everyone, with its file: its writer may, and the admins of a group may.</summary>
    public async Task DeleteMessageAsync(Guid userId, Guid messageId, CancellationToken cancellationToken = default)
    {
        var (db, _) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var __ = db.ConfigureAwait(false);
        var message = await db.ChatMessages.SingleOrDefaultAsync(m => m.Id == messageId && m.Kind == ChatMessageKind.Text, cancellationToken).ConfigureAwait(false)
                      ?? throw PortalException.NotFound();
        var (conversation, me) = await RequireMemberAsync(db, message.ConversationId, userId, cancellationToken).ConfigureAwait(false);
        if (message.SenderId != userId && !(conversation.Kind == ChatKind.Group && me.IsAdmin))
        {
            throw PortalException.Forbidden();
        }

        var fileId = message.FileId;
        message.Body = string.Empty;
        message.FileId = null;
        message.DeletedAt = portal.Now;
        if (fileId is { } id)
        {
            await db.ChatFiles.Where(f => f.Id == id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (fileId is { } stored)
        {
            files.Delete(conversation.OrganisationId, stored);
        }
    }

    /// <summary>
    /// Stores a file a member's device encrypted, to send in a message of this chat next. The portal cannot read it,
    /// and does not know its name or type.
    /// </summary>
    public async Task<ChatFileDto> AddFileAsync(Guid userId, Guid conversationId, Stream content, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
        var file = new ChatFile { OrganisationId = user.OrganisationId, ConversationId = conversationId, UploaderId = userId, CreatedAt = portal.Now };
        try
        {
            file.Size = await files.WriteAsync(user.Organisation!, file.Id, content, MaxFileBytes, cancellationToken).ConfigureAwait(false);
            if (file.Size == 0)
            {
                throw PortalException.Invalid("The file is empty.");
            }

            db.ChatFiles.Add(file);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            files.Delete(user.OrganisationId, file.Id);
            throw;
        }

        return new ChatFileDto(file.Id, file.Size);
    }

    /// <summary>The (still encrypted) content of a shared file, for a member of its chat; null when it is gone.</summary>
    public async Task<Stream?> OpenFileAsync(Guid userId, Guid fileId, CancellationToken cancellationToken = default)
    {
        var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
        await using var _ = db.ConfigureAwait(false);
        var file = await db.ChatFiles.AsNoTracking().SingleOrDefaultAsync(f => f.Id == fileId, cancellationToken).ConfigureAwait(false);
        if (file is null)
        {
            return null;
        }

        await RequireMemberAsync(db, file.ConversationId, userId, cancellationToken).ConfigureAwait(false);
        return files.Open(user.Organisation!, file.Id);
    }

    /// <summary>
    /// Removes shared files that were never sent, and those older than the portal keeps them
    /// (<see cref="PortalOptions.ChatFileDays"/>), across all organisations. Returns how many.
    /// </summary>
    public async Task<int> PurgeFilesAsync(CancellationToken cancellationToken = default)
    {
        var now = portal.Now;
        var unsentBefore = now - UnsentFileLifetime;
        var days = options.Value.ChatFileDays;
        var oldBefore = days > 0 ? now - TimeSpan.FromDays(days) : DateTimeOffset.MinValue;
        await using var db = portal.Unscoped();
        var old = await db.ChatFiles.IgnoreQueryFilters().Where(f => (!f.Sent && f.CreatedAt < unsentBefore) || f.CreatedAt < oldBefore)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        db.ChatFiles.RemoveRange(old);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        foreach (var file in old)
        {
            files.Delete(file.OrganisationId, file.Id);
        }

        return old.Count;
    }

    /// <summary>Deletes the temporary groups of a schedule that is being deleted, with their messages and files.</summary>
    internal static async Task DeleteForScheduleAsync(PortalDbContext db, OrganisationFiles files, Guid scheduleId, CancellationToken cancellationToken)
    {
        var ids = await db.ChatConversations.IgnoreQueryFilters().Where(c => c.ScheduleId == scheduleId).Select(c => c.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (ids.Count > 0)
        {
            await DeleteConversationsAsync(db, files, ids, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Takes a member whose account is being removed out of the chat: their keys and photo go, their chats with one
    /// other member are deleted, and they leave their groups. The caller saves <paramref name="db"/>.
    /// </summary>
    internal static async Task RemoveUserAsync(PortalDbContext db, OrganisationFiles files, PortalUser member, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var mine = await (from m in db.ChatMembers
                          join c in db.ChatConversations on m.ConversationId equals c.Id
                          where m.UserId == member.Id
                          select c).ToListAsync(cancellationToken).ConfigureAwait(false);
        var direct = mine.Where(c => c.Kind == ChatKind.Direct).Select(c => c.Id).ToList();
        foreach (var conversation in mine.Where(c => c.Kind == ChatKind.Group))
        {
            await TakeOutAsync(db, files, conversation, member.Id, ChatApi.Events.Left, member.DisplayName, null, now, cancellationToken).ConfigureAwait(false);
        }

        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        if (direct.Count > 0)
        {
            await DeleteConversationsAsync(db, files, direct, cancellationToken).ConfigureAwait(false);
        }

        await db.ChatKeys.Where(k => k.UserId == member.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatIdentities.Where(i => i.UserId == member.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ProfilePhotos.Where(p => p.UserId == member.Id).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await ChatSafety.RemoveUserAsync(db, member.Id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes every chat row of the context's organisation (the organisation itself is being removed).</summary>
    internal static async Task DeleteAllAsync(PortalDbContext db, CancellationToken cancellationToken)
    {
        await db.ChatMessages.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatKeys.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatMembers.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatFiles.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatConversations.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatIdentities.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ProfilePhotos.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatBlocks.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatReports.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task DeleteConversationsAsync(PortalDbContext db, OrganisationFiles files, List<Guid> ids, CancellationToken cancellationToken)
    {
        var stored = await db.ChatFiles.IgnoreQueryFilters().Where(f => ids.Contains(f.ConversationId)).Select(f => new { f.OrganisationId, f.Id })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatMessages.IgnoreQueryFilters().Where(m => ids.Contains(m.ConversationId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatKeys.IgnoreQueryFilters().Where(k => ids.Contains(k.ConversationId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatMembers.IgnoreQueryFilters().Where(m => ids.Contains(m.ConversationId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatFiles.IgnoreQueryFilters().Where(f => ids.Contains(f.ConversationId)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await db.ChatConversations.IgnoreQueryFilters().Where(c => ids.Contains(c.Id)).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        foreach (var file in stored)
        {
            files.Delete(file.OrganisationId, file.Id);
        }
    }

    // Takes one member out of a group. False when nobody is left and the group was deleted. The caller saves.
    private static async Task<bool> TakeOutAsync(
        PortalDbContext db, OrganisationFiles files, ChatConversation conversation, Guid memberId, string @event, string name, PortalUser? actor,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var members = await db.ChatMembers.Where(m => m.ConversationId == conversation.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var leaving = members.Single(m => m.UserId == memberId);
        var staying = members.Where(m => m.UserId != memberId).OrderBy(m => m.JoinedAt).ToList();
        if (staying.Count == 0)
        {
            db.Entry(conversation).State = EntityState.Detached;
            db.Entry(leaving).State = EntityState.Detached;
            await DeleteConversationsAsync(db, files, [conversation.Id], cancellationToken).ConfigureAwait(false);
            return false;
        }

        if (!staying.Any(m => m.IsAdmin))
        {
            staying[0].IsAdmin = true;
        }

        db.ChatMembers.Remove(leaving);
        db.ChatKeys.RemoveRange(await db.ChatKeys.Where(k => k.ConversationId == conversation.Id && k.UserId == memberId).ToListAsync(cancellationToken).ConfigureAwait(false));
        conversation.NeedsRekey = true;
        var line = SystemLine(conversation, @event, name, actor);
        line.SentAt = now;
        Append(db, conversation, line);
        return true;
    }

    // Loads the chat as its member (admins only when asked), applies a change and answers the chat as it is then.
    // Tried again when someone wrote a message at the same moment, or saved the same thing first (two devices that
    // give a waiting member the chat's key): the second look then finds it done.
    private async Task<ChatConversationDetailDto> ChangeAsync(
        Guid userId, Guid conversationId, bool adminOnly, Func<PortalDbContext, PortalUser, ChatConversation, ChatMember, Task> change, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            var (db, user) = await portal.OpenForMemberAsync(userId, ownerOnly: false, cancellationToken).ConfigureAwait(false);
            await using var _ = db.ConfigureAwait(false);
            var (conversation, me) = await RequireMemberAsync(db, conversationId, userId, cancellationToken).ConfigureAwait(false);
            if (adminOnly)
            {
                RequireGroupAdmin(conversation, me);
            }

            await change(db, user, conversation, me).ConfigureAwait(false);
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                return await DetailAsync(db, user, conversation, me, cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateException) when (attempt < 5)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(15 * attempt), portal.Clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static void RequireGroupAdmin(ChatConversation conversation, ChatMember me)
    {
        if (conversation.Kind != ChatKind.Group || !me.IsAdmin)
        {
            throw PortalException.Forbidden();
        }
    }

    // A chat someone is no member of looks the same as one that does not exist.
    private static async Task<(ChatConversation Conversation, ChatMember Me)> RequireMemberAsync(PortalDbContext db, Guid conversationId, Guid userId, CancellationToken cancellationToken)
    {
        var me = await db.ChatMembers.SingleOrDefaultAsync(m => m.ConversationId == conversationId && m.UserId == userId, cancellationToken).ConfigureAwait(false)
                 ?? throw PortalException.NotFound();
        var conversation = await db.ChatConversations.SingleOrDefaultAsync(c => c.Id == conversationId, cancellationToken).ConfigureAwait(false)
                           ?? throw PortalException.NotFound();
        return (conversation, me);
    }

    private async Task<ChatConversationDetailDto> DetailAsync(PortalDbContext db, PortalUser user, ChatConversation conversation, ChatMember me, CancellationToken cancellationToken)
    {
        var members = await db.ChatMembers.AsNoTracking().Where(m => m.ConversationId == conversation.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var people = await PeopleAsync(db, [.. members.Select(m => m.UserId)], cancellationToken).ConfigureAwait(false);
        var keys = await db.ChatKeys.AsNoTracking().Where(k => k.ConversationId == conversation.Id && (k.UserId == user.Id || k.Version == conversation.KeyVersion))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var holders = keys.Where(k => k.Version == conversation.KeyVersion).Select(k => k.UserId).ToHashSet();
        var summary = (await SummariesAsync(db, user, [(conversation, me.LastReadSeq)], cancellationToken).ConfigureAwait(false))[0];
        return new ChatConversationDetailDto(
            summary, conversation.KeyVersion, conversation.NeedsRekey, conversation.Kind == ChatKind.Group && me.IsAdmin,
            [.. members.Where(m => people.ContainsKey(m.UserId)).Select(m => (Member: m, Person: people[m.UserId]))
                .OrderBy(m => m.Person.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(m => new ChatMemberDto(m.Member.UserId, m.Person.Name, m.Member.IsAdmin, m.Person.PhotoVersion, m.Person.PublicKey, holders.Contains(m.Member.UserId)))],
            [.. keys.Where(k => k.UserId == user.Id).OrderBy(k => k.Version).Select(k => new ChatKeyDto(k.Version, k.Envelope))]);
    }

    private async Task<List<ChatConversationDto>> SummariesAsync(
        PortalDbContext db, PortalUser user, List<(ChatConversation Conversation, long LastReadSeq)> rows, CancellationToken cancellationToken)
    {
        var directIds = rows.Where(r => r.Conversation.Kind == ChatKind.Direct).Select(r => r.Conversation.Id).ToList();
        var others = directIds.Count == 0
            ? []
            : await db.ChatMembers.AsNoTracking().Where(m => directIds.Contains(m.ConversationId) && m.UserId != user.Id)
                .ToDictionaryAsync(m => m.ConversationId, m => m.UserId, cancellationToken).ConfigureAwait(false);
        var people = others.Count == 0 ? [] : await PeopleAsync(db, [.. others.Values], cancellationToken).ConfigureAwait(false);
        var scheduleIds = rows.Where(r => r.Conversation.ScheduleId is not null).Select(r => r.Conversation.ScheduleId!.Value).ToList();
        // Also a schedule in the trash: its group lives until the schedule is really removed.
        var dates = scheduleIds.Count == 0
            ? []
            : await db.Schedules.IgnoreQueryFilters().AsNoTracking().Where(s => s.OrganisationId == user.OrganisationId && scheduleIds.Contains(s.Id))
                .ToDictionaryAsync(s => s.Id, s => s.Date, cancellationToken).ConfigureAwait(false);
        var keep = Math.Max(1, user.Organisation!.RetentionDays);
        // Chats in which someone with chat keys has no key of the current version yet.
        var ids = rows.Select(r => r.Conversation.Id).ToList();
        var waiting = (await (from m in db.ChatMembers.AsNoTracking()
                              join c in db.ChatConversations.AsNoTracking() on m.ConversationId equals c.Id
                              join i in db.ChatIdentities.AsNoTracking() on m.UserId equals i.UserId
                              where ids.Contains(c.Id) && !db.ChatKeys.Any(k => k.ConversationId == c.Id && k.UserId == m.UserId && k.Version == c.KeyVersion)
                              select c.Id).Distinct().ToListAsync(cancellationToken).ConfigureAwait(false)).ToHashSet();
        return [.. rows.Select(r =>
        {
            var c = r.Conversation;
            var other = others.TryGetValue(c.Id, out var id) ? id : (Guid?)null;
            var person = other is { } o && people.TryGetValue(o, out var p) ? p : null;
            return new ChatConversationDto(
                c.Id, c.Kind == ChatKind.Direct ? "direct" : "group", c.Kind == ChatKind.Direct ? person?.Name ?? string.Empty : c.Name, other, person?.PhotoVersion ?? 0,
                c.LastSeq, c.LastMessageAt, (int)Math.Max(0, c.LastSeq - r.LastReadSeq), c.ScheduleId,
                c.ScheduleId is { } s && dates.TryGetValue(s, out var date) ? date.AddDays(keep) : null, waiting.Contains(c.Id));
        })];
    }

    // The members of the organisation (all, or the given ones) with their photo version and public key.
    private static async Task<Dictionary<Guid, ChatPersonDto>> PeopleAsync(PortalDbContext db, List<Guid>? only, CancellationToken cancellationToken)
    {
        var users = db.Users.AsNoTracking().Where(u => u.OrganisationId == db.CurrentOrganisationId);
        if (only is not null)
        {
            users = users.Where(u => only.Contains(u.Id));
        }

        var names = await users.Select(u => new { u.Id, u.DisplayName }).ToListAsync(cancellationToken).ConfigureAwait(false);
        var photos = await db.ProfilePhotos.AsNoTracking().Select(p => new { p.UserId, p.Version }).ToDictionaryAsync(p => p.UserId, p => p.Version, cancellationToken).ConfigureAwait(false);
        var keys = await db.ChatIdentities.AsNoTracking().Select(i => new { i.UserId, i.PublicKey }).ToDictionaryAsync(i => i.UserId, i => i.PublicKey, cancellationToken).ConfigureAwait(false);
        return names.ToDictionary(u => u.Id, u => new ChatPersonDto(u.Id, u.DisplayName, photos.GetValueOrDefault(u.Id), keys.GetValueOrDefault(u.Id)));
    }

    // Stores the envelopes that are well formed and meant for one of the members, skipping members who have one.
    private static void AddKeys(PortalDbContext db, ChatConversation conversation, IReadOnlyDictionary<Guid, string>? envelopes, List<Guid> members, List<Guid> have)
    {
        foreach (var (member, envelope) in envelopes ?? new Dictionary<Guid, string>())
        {
            if (!members.Contains(member) || have.Contains(member))
            {
                continue;
            }

            if (!IsBase64(envelope, EnvelopeBytes, EnvelopeBytes))
            {
                throw PortalException.Invalid("These chat keys cannot be used.");
            }

            db.ChatKeys.Add(new ChatKey
            {
                OrganisationId = conversation.OrganisationId, ConversationId = conversation.Id, UserId = member, Version = conversation.KeyVersion, Envelope = envelope,
            });
        }
    }

    // Gives a message the chat's next number.
    private static void Append(PortalDbContext db, ChatConversation conversation, ChatMessage message)
    {
        conversation.LastSeq++;
        conversation.LastMessageAt = message.SentAt;
        message.Seq = conversation.LastSeq;
        db.ChatMessages.Add(message);
    }

    private ChatMessage SystemLine(ChatConversation conversation, string @event, string subject, PortalUser? actor) =>
        SystemLine(conversation, @event, subject, actor, portal.Now);

    private static ChatMessage SystemLine(ChatConversation conversation, string @event, string subject, PortalUser? actor, DateTimeOffset? at = null) => new()
    {
        OrganisationId = conversation.OrganisationId, ConversationId = conversation.Id, Kind = ChatMessageKind.System, SenderId = actor?.Id,
        SenderName = actor?.DisplayName ?? string.Empty, SentAt = at ?? DateTimeOffset.UtcNow, KeyVersion = conversation.KeyVersion, Body = @event + "\n" + subject,
    };

    private static ChatMessageDto Message(ChatMessage m, string senderName)
    {
        if (m.Kind == ChatMessageKind.System)
        {
            var parts = m.Body.Split('\n', 2);
            return new ChatMessageDto(m.Id, m.Seq, "system", m.SenderId, senderName, m.SentAt, m.KeyVersion, string.Empty, Event: parts[0], Subject: parts.Length > 1 ? parts[1] : string.Empty);
        }

        return new ChatMessageDto(m.Id, m.Seq, "text", m.SenderId, senderName, m.SentAt, m.KeyVersion, m.Body, m.FileId, m.DeletedAt is not null);
    }

    private static string DirectKeyOf(Guid a, Guid b)
    {
        var (first, second) = string.CompareOrdinal(a.ToString("N"), b.ToString("N")) < 0 ? (a, b) : (b, a);
        return first.ToString("N") + ":" + second.ToString("N");
    }

    // True for base64 text of between min and max bytes.
    private static bool IsBase64(string? text, int minBytes, int maxBytes)
    {
        if (string.IsNullOrEmpty(text) || text.Length > (long)maxBytes * 4 / 3 + 4)
        {
            return false;
        }

        var buffer = new byte[text.Length];
        return Convert.TryFromBase64String(text, buffer, out var written) && written >= minBytes && written <= maxBytes;
    }

    /// <summary>
    /// Reads a small picture (a profile photo or an organisation's logo): at most <see cref="ProfilePhoto.MaxBytes"/>,
    /// and a JPEG, PNG or WebP by its own first bytes, whatever the sender calls it.
    /// </summary>
    internal static async Task<(byte[] Data, string ContentType)> ReadPictureAsync(Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        int read;
        while ((read = await content.ReadAsync(chunk, cancellationToken).ConfigureAwait(false)) > 0)
        {
            if (buffer.Length + read > ProfilePhoto.MaxBytes)
            {
                throw PortalException.Invalid("The photo is too large. Choose a smaller picture.");
            }

            buffer.Write(chunk, 0, read);
        }

        var data = buffer.ToArray();
        return (data, PictureType(data) ?? throw PortalException.Invalid("Choose a JPEG, PNG or WebP picture."));
    }

    // The picture type by the picture's own first bytes; null for anything else.
    private static string? PictureType(byte[] data)
    {
        if (data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF)
        {
            return "image/jpeg";
        }

        if (data.Length >= 8 && data.AsSpan(0, 8).SequenceEqual<byte>([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }

        return data.Length >= 12 && data.AsSpan(0, 4).SequenceEqual("RIFF"u8) && data.AsSpan(8, 4).SequenceEqual("WEBP"u8) ? "image/webp" : null;
    }
}
