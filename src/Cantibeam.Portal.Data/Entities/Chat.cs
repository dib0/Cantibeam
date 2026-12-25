using System.ComponentModel.DataAnnotations;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>
/// A member's chat keys. The private key never reaches the portal in the clear: the member's own device encrypts it
/// with a key made from the chat password, and only that wrapped form is kept here, so every device of the member
/// can fetch it and open it with the password.
/// </summary>
public sealed class ChatIdentity : IOrganisationOwned
{
    [Key]
    public Guid UserId { get; set; }

    public Guid OrganisationId { get; set; }

    /// <summary>The public key (ECDH P-256, the uncompressed point), base64.</summary>
    [MaxLength(100)]
    public string PublicKey { get; set; } = string.Empty;

    /// <summary>The private key (PKCS #8), encrypted on the member's device with AES-256-GCM: IV, ciphertext and tag, base64.</summary>
    [MaxLength(600)]
    public string WrappedPrivateKey { get; set; } = string.Empty;

    /// <summary>The salt of the key made from the chat password (PBKDF2-HMAC-SHA256), base64.</summary>
    [MaxLength(64)]
    public string Salt { get; set; } = string.Empty;

    /// <summary>The PBKDF2 rounds the device used.</summary>
    public int Iterations { get; set; }

    /// <summary>Counts the key pairs the member has had; it goes up when a forgotten chat password is replaced.</summary>
    public int Version { get; set; } = 1;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A member's profile photo: a small picture the member's device already scaled down.</summary>
public sealed class ProfilePhoto : IOrganisationOwned
{
    /// <summary>The largest photo, in bytes.</summary>
    public const int MaxBytes = 300 * 1024;

    [Key]
    public Guid UserId { get; set; }

    public Guid OrganisationId { get; set; }

    /// <summary>image/jpeg, image/png or image/webp, as found in the picture itself.</summary>
    [MaxLength(20)]
    public string ContentType { get; set; } = string.Empty;

    /// <summary>The picture itself; the service keeps it under <see cref="MaxBytes"/>.</summary>
    public byte[] Data { get; set; } = [];

    /// <summary>Goes up with every new photo, so devices know to fetch it again.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>An organisation's logo or photo: a small picture the owner's browser already scaled down.</summary>
public sealed class OrganisationLogo : IOrganisationOwned
{
    [Key]
    public Guid OrganisationId { get; set; }

    /// <summary>image/jpeg, image/png or image/webp, as found in the picture itself.</summary>
    [MaxLength(20)]
    public string ContentType { get; set; } = string.Empty;

    /// <summary>The picture itself; the service keeps it under <see cref="ProfilePhoto.MaxBytes"/>.</summary>
    public byte[] Data { get; set; } = [];

    /// <summary>Goes up with every new picture, so devices know to fetch it again.</summary>
    public int Version { get; set; } = 1;
}

/// <summary>What a <see cref="ChatConversation"/> is.</summary>
public enum ChatKind
{
    /// <summary>A group with a name, admins and members.</summary>
    Group,

    /// <summary>Two members writing to each other.</summary>
    Direct,
}

/// <summary>
/// A chat: a group, or two members. The portal knows who is in it and what it is called; what is written and the
/// files shared in it arrive encrypted and can only be read on the members' devices.
/// </summary>
public sealed class ChatConversation : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public ChatKind Kind { get; set; }

    /// <summary>The name of a group; empty for two members.</summary>
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>For two members: both ids, smallest first, so the same two never get a second chat.</summary>
    [MaxLength(80)]
    public string? DirectKey { get; set; }

    /// <summary>The service a temporary group is about; the group is deleted with that schedule.</summary>
    public Guid? ScheduleId { get; set; }

    public Guid CreatedById { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The version of the key new messages are encrypted with; a new one is made when someone leaves.</summary>
    public int KeyVersion { get; set; } = 1;

    /// <summary>True from the moment someone left until a member's device made a new key.</summary>
    public bool NeedsRekey { get; set; }

    /// <summary>The number of the newest message; also guards against two messages getting the same number.</summary>
    [ConcurrencyCheck]
    public long LastSeq { get; set; }

    public DateTimeOffset LastMessageAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>A member of a chat.</summary>
public sealed class ChatMember : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Admins of a group add and remove members, make others admin, rename and delete the group.</summary>
    public bool IsAdmin { get; set; }

    public DateTimeOffset JoinedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The number of the newest message the member has seen.</summary>
    public long LastReadSeq { get; set; }
}

/// <summary>
/// A chat's key in one version, encrypted for one member with that member's public key. Old versions are kept so
/// earlier messages stay readable.
/// </summary>
public sealed class ChatKey : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid UserId { get; set; }

    public int Version { get; set; }

    /// <summary>The sender's one-time public key, IV, the encrypted key and tag, base64.</summary>
    [MaxLength(400)]
    public string Envelope { get; set; } = string.Empty;
}

/// <summary>What a <see cref="ChatMessage"/> is.</summary>
public enum ChatMessageKind
{
    /// <summary>Written by a member; the portal holds only its encrypted form.</summary>
    Text,

    /// <summary>A line the portal adds itself, such as who was added; it holds no words of members.</summary>
    System,
}

/// <summary>A message in a chat.</summary>
public sealed class ChatMessage : IOrganisationOwned
{
    /// <summary>The longest encrypted message, in base64 characters (well above 4000 characters of text).</summary>
    public const int MaxBodyLength = 32 * 1024;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ConversationId { get; set; }

    /// <summary>The message's number in its chat, counting from 1.</summary>
    public long Seq { get; set; }

    public ChatMessageKind Kind { get; set; }

    public Guid? SenderId { get; set; }

    /// <summary>The sender's name when it was sent, for when the sender has left the organisation.</summary>
    [MaxLength(200)]
    public string SenderName { get; set; } = string.Empty;

    public DateTimeOffset SentAt { get; set; }

    /// <summary>The version of the chat's key it was encrypted with.</summary>
    public int KeyVersion { get; set; }

    /// <summary>
    /// For a member's message: IV, ciphertext and tag, base64. For a line of the portal: the event and the name it is
    /// about, separated by a line break. Empty once the message was deleted.
    /// </summary>
    public string Body { get; set; } = string.Empty;

    /// <summary>The shared file that belongs to the message, so it is removed with it.</summary>
    public Guid? FileId { get; set; }

    public DateTimeOffset? DeletedAt { get; set; }
}

/// <summary>
/// A file shared in a chat. The member's device encrypted it before sending; its name and type are inside the
/// encrypted message, not here.
/// </summary>
public sealed class ChatFile : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    public Guid ConversationId { get; set; }

    public Guid UploaderId { get; set; }

    /// <summary>The size of the encrypted file in bytes.</summary>
    public long Size { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>True once a message was sent with it; a file never sent is removed after a day.</summary>
    public bool Sent { get; set; }
}

/// <summary>
/// One member blocks another: neither can write to the other in a direct chat, and the member who blocked no longer
/// sees the other's messages in groups (their own devices leave them out).
/// </summary>
public sealed class ChatBlock : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    /// <summary>Who blocks.</summary>
    public Guid UserId { get; set; }

    /// <summary>Who is blocked.</summary>
    public Guid BlockedUserId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// A member reported another member, or one of their messages, to the people who run the portal. The names are
/// copied, so the report can still be read after a member or a chat is gone. <see cref="Quote"/> is what the
/// reporter's own device sent along: the portal cannot read a chat message itself.
/// </summary>
public sealed class ChatReport : IOrganisationOwned
{
    public const int MaxNameLength = 200;

    public const int MaxDetailsLength = 1000;

    public const int MaxQuoteLength = 4000;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    [MaxLength(MaxNameLength)]
    public string OrganisationName { get; set; } = string.Empty;

    public Guid ReporterId { get; set; }

    [MaxLength(MaxNameLength)]
    public string ReporterName { get; set; } = string.Empty;

    public Guid ReportedUserId { get; set; }

    [MaxLength(MaxNameLength)]
    public string ReportedName { get; set; } = string.Empty;

    public Guid ConversationId { get; set; }

    /// <summary>The group's name; empty for a chat between two members.</summary>
    [MaxLength(MaxNameLength)]
    public string ConversationName { get; set; } = string.Empty;

    /// <summary>The reported message; null when the member as such was reported.</summary>
    public Guid? MessageId { get; set; }

    /// <summary>One of the reasons the chat offers: spam, harassment, inappropriate or other.</summary>
    [MaxLength(20)]
    public string Reason { get; set; } = string.Empty;

    /// <summary>What the reporter wrote about it.</summary>
    [MaxLength(MaxDetailsLength)]
    public string Details { get; set; } = string.Empty;

    /// <summary>The text of the reported message, as the reporter's device read it; empty when none was sent along.</summary>
    [MaxLength(MaxQuoteLength)]
    public string Quote { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>When the administrator marked it as handled; null while it is open.</summary>
    public DateTimeOffset? HandledAt { get; set; }
}
