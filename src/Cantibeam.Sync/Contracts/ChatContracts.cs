using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cantibeam.Sync.Contracts;

/// <summary>
/// The messages of the portal's chat API. The portal's own chat page uses them at <c>/chat/api</c> (signed in with
/// the browser), the mobile app at <c>/api/v1/member/chat</c> (with its access token). Everything members write and
/// every file they share is encrypted on their own device: the portal passes on what it cannot read. Both sides use
/// these records, so a change here changes the protocol: only add optional members.
/// </summary>
public static class ChatApi
{
    /// <summary>The fewest PBKDF2 rounds a device may use for the key made from the chat password.</summary>
    public const int MinIterations = 100_000;

    /// <summary>What can be wrong with a member or a message that is reported.</summary>
    public static readonly IReadOnlyList<string> ReportReasons = ["spam", "harassment", "inappropriate", "other"];

    /// <summary>The most reports one member can send in a day.</summary>
    public const int ReportsPerDay = 10;

    /// <summary>The most messages one request returns.</summary>
    public const int PageSize = 50;

    /// <summary>The most members of one group.</summary>
    public const int MaxMembers = 200;

    /// <summary>The events of the lines the portal adds to a chat itself.</summary>
    public static class Events
    {
        public const string Created = "created";
        public const string Added = "added";
        public const string Removed = "removed";
        public const string Left = "left";
        public const string Renamed = "renamed";
        public const string NewKeys = "newkeys";
    }
}

/// <summary>A member's chat keys as the portal keeps them: the private key only in its password-wrapped form.</summary>
public sealed record ChatIdentityDto(string PublicKey, string WrappedPrivateKey, string Salt, int Iterations, int Version = 0);

/// <summary>Who uses the chat, their keys (null until a chat password was set) and the limits of the portal.</summary>
/// <param name="Blocked">The members this member blocks: their devices leave these members' messages out.</param>
public sealed record ChatAccountDto(
    Guid UserId, string Name, int PhotoVersion, ChatIdentityDto? Identity, long MaxFileBytes, int FileDays, IReadOnlyList<Guid>? Blocked = null);

/// <summary>
/// Reports a member of a chat, or one of their messages there, to the people who run the portal.
/// </summary>
/// <param name="Reason">One of <see cref="ChatApi.ReportReasons"/>.</param>
/// <param name="Details">What the reporter wants to say about it.</param>
/// <param name="Quote">The text of the reported message as the reporter's device read it; the portal cannot read it itself.</param>
public sealed record ChatReportRequest(Guid ConversationId, Guid UserId, Guid? MessageId, string Reason, string? Details = null, string? Quote = null);

/// <summary>Sets or replaces the member's chat keys. <see cref="Replace"/> must be true to put a new key pair over an existing one.</summary>
public sealed record SetIdentityRequest(string PublicKey, string WrappedPrivateKey, string Salt, int Iterations, bool Replace = false);

/// <summary>A member of the organisation, to start a chat with.</summary>
/// <param name="PublicKey">Their public chat key; null while they have not set a chat password.</param>
/// <param name="PhotoVersion">0 without a profile photo.</param>
public sealed record ChatPersonDto(Guid Id, string Name, int PhotoVersion, string? PublicKey);

/// <summary>A coming service a temporary group can be made for, with the members who have a task in it.</summary>
public sealed record ChatServiceDto(Guid Id, DateOnly Date, string Title, IReadOnlyList<Guid> MemberIds, Guid? ConversationId = null);

/// <summary>Everyone a chat can be started with, and the services a temporary group can be made for.</summary>
public sealed record ChatChoicesDto(IReadOnlyList<ChatPersonDto> People, IReadOnlyList<ChatServiceDto> Services);

/// <summary>A chat in the list.</summary>
/// <param name="Kind">group or direct.</param>
/// <param name="Name">The group's name, or the other member's name.</param>
/// <param name="OtherUserId">For two members: the other one.</param>
/// <param name="ExpiresOn">For a temporary group: the day it disappears with its service.</param>
/// <param name="WaitingForKeys">
/// True when a member has chat keys but not this chat's key yet (new in it, or with a new chat password): a device
/// that has the key encrypts it for them.
/// </param>
public sealed record ChatConversationDto(
    Guid Id, string Kind, string Name, Guid? OtherUserId, int PhotoVersion, long LastSeq, DateTimeOffset LastMessageAt, int Unread,
    Guid? ScheduleId = null, DateOnly? ExpiresOn = null, bool WaitingForKeys = false);

/// <summary>A member of a chat.</summary>
/// <param name="HasKey">True when the chat's current key was encrypted for them.</param>
public sealed record ChatMemberDto(Guid UserId, string Name, bool IsAdmin, int PhotoVersion, string? PublicKey, bool HasKey);

/// <summary>A chat's key in one version, encrypted for the member who asks.</summary>
public sealed record ChatKeyDto(int Version, string Envelope);

/// <summary>A chat with its members and the asking member's keys.</summary>
/// <param name="NeedsRekey">True when someone left: the next device to write makes a new key first.</param>
public sealed record ChatConversationDetailDto(
    ChatConversationDto Summary, int KeyVersion, bool NeedsRekey, bool IsAdmin, IReadOnlyList<ChatMemberDto> Members, IReadOnlyList<ChatKeyDto> Keys);

/// <summary>A new chat. The device chooses the id, because the keys it encrypts are bound to it.</summary>
/// <param name="Kind">group or direct.</param>
/// <param name="MemberIds">The other members; for two members exactly one.</param>
/// <param name="Keys">The chat's first key, encrypted for each member who has chat keys (the maker included).</param>
public sealed record NewConversationRequest(
    Guid Id, string Kind, string? Name, IReadOnlyList<Guid> MemberIds, IReadOnlyDictionary<Guid, string> Keys, Guid? ScheduleId = null);

/// <summary>A new name for a group.</summary>
public sealed record RenameConversationRequest(string Name);

/// <summary>Adds a member to a group, with the chat's current key encrypted for them when they have chat keys.</summary>
public sealed record AddChatMemberRequest(Guid UserId, string? Envelope = null);

/// <summary>Makes a member of a group admin, or an admin a plain member.</summary>
public sealed record ChatAdminRequest(bool IsAdmin);

/// <summary>
/// Keys for a chat. With the chat's current <see cref="Version"/>: for members who have none yet. With the next
/// version: a new key for every member, made after someone left.
/// </summary>
public sealed record ChatKeysRequest(int Version, IReadOnlyDictionary<Guid, string> Envelopes);

/// <summary>A message.</summary>
/// <param name="Kind">text, or system for a line the portal added.</param>
/// <param name="Body">Encrypted (IV, ciphertext and tag, base64); empty when deleted or for a line of the portal.</param>
/// <param name="Event">For a line of the portal: what happened (see <see cref="ChatApi.Events"/>).</param>
/// <param name="Subject">For a line of the portal: the name it is about.</param>
public sealed record ChatMessageDto(
    Guid Id, long Seq, string Kind, Guid? SenderId, string SenderName, DateTimeOffset SentAt, int KeyVersion, string Body,
    Guid? FileId = null, bool Deleted = false, string? Event = null, string? Subject = null);

/// <summary>Messages of a chat, oldest first.</summary>
/// <param name="HasEarlier">True when there are older messages than these.</param>
/// <param name="Deleted">Messages that were deleted lately, so a device that shows them can take them away.</param>
public sealed record ChatMessagesDto(IReadOnlyList<ChatMessageDto> Messages, bool HasEarlier, long LastSeq, IReadOnlyList<Guid> Deleted);

/// <summary>A new message, encrypted with the chat's key in <see cref="KeyVersion"/>.</summary>
/// <param name="Id">Chosen by the device, so a message sent twice arrives once.</param>
public sealed record NewChatMessageRequest(Guid Id, int KeyVersion, string Body, Guid? FileId = null);

/// <summary>The newest message the member has seen.</summary>
public sealed record ChatReadRequest(long Seq);

/// <summary>A shared file that arrived.</summary>
public sealed record ChatFileDto(Guid Id, long Size);

/// <summary>A new name for the member.</summary>
public sealed record ChatNameRequest(string Name);

/// <summary>Source-generated JSON for every chat API message, with the web defaults (camelCase).</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ChatAccountDto))]
[JsonSerializable(typeof(SetIdentityRequest))]
[JsonSerializable(typeof(ChatChoicesDto))]
[JsonSerializable(typeof(List<ChatConversationDto>))]
[JsonSerializable(typeof(ChatConversationDetailDto))]
[JsonSerializable(typeof(NewConversationRequest))]
[JsonSerializable(typeof(RenameConversationRequest))]
[JsonSerializable(typeof(AddChatMemberRequest))]
[JsonSerializable(typeof(ChatAdminRequest))]
[JsonSerializable(typeof(ChatKeysRequest))]
[JsonSerializable(typeof(ChatMessagesDto))]
[JsonSerializable(typeof(ChatMessageDto))]
[JsonSerializable(typeof(NewChatMessageRequest))]
[JsonSerializable(typeof(ChatReadRequest))]
[JsonSerializable(typeof(ChatFileDto))]
[JsonSerializable(typeof(ChatNameRequest))]
[JsonSerializable(typeof(ChatReportRequest))]
[JsonSerializable(typeof(MemberErrorDto))]
public sealed partial class ChatJsonContext : JsonSerializerContext;
