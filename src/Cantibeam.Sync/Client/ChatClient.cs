using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Cantibeam.Sync.Contracts;

namespace Cantibeam.Sync.Client;

/// <summary>
/// The mobile app's side of the chat API. It carries what <see cref="ChatCrypto"/> encrypted: nothing a member
/// writes passes here in the clear. Every call throws <see cref="PortalClientException"/> when it does not work;
/// a <see cref="PortalFailure.Changed"/> failure on sending means the chat's key changed and the message must be
/// encrypted again.
/// </summary>
public sealed class ChatClient(PortalClient portal)
{
    private static ChatJsonContext Json => ChatJsonContext.Default;

    public Task<ChatAccountDto> AccountAsync(CancellationToken cancellationToken = default) => GetAsync("me", Json.ChatAccountDto, cancellationToken);

    public Task<ChatAccountDto> SetIdentityAsync(SetIdentityRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Put, "identity", request, Json.SetIdentityRequest, Json.ChatAccountDto, cancellationToken);

    public Task SetNameAsync(string name, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Put, Api("name")) { Content = JsonContent.Create(new ChatNameRequest(name), Json.ChatNameRequest) }, _ => Task.FromResult(true), cancellationToken);

    /// <summary>Sets the profile photo: a small JPEG, PNG or WebP picture.</summary>
    public Task<ChatAccountDto> SetPhotoAsync(byte[] picture, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Put, Api("photo")) { Content = PortalClient.Binary(new ByteArrayContent(picture), PictureType(picture)) },
            r => ReadAsync(r, Json.ChatAccountDto, cancellationToken), cancellationToken);

    /// <summary>The kind of picture, read from its first bytes; plain bytes when it is none the portal takes.</summary>
    internal static string PictureType(ReadOnlySpan<byte> picture) => picture switch
    {
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "image/png",
        [(byte)'R', (byte)'I', (byte)'F', (byte)'F', _, _, _, _, (byte)'W', (byte)'E', (byte)'B', (byte)'P', ..] => "image/webp",
        _ => "application/octet-stream",
    };

    public Task RemovePhotoAsync(CancellationToken cancellationToken = default) => DeleteAsync("photo", cancellationToken);

    /// <summary>A member's profile photo with its content type; null without one.</summary>
    public async Task<(byte[] Data, string ContentType)?> PhotoAsync(Guid userId, int version, CancellationToken cancellationToken = default)
    {
        try
        {
            return await portal.SendAsync<(byte[], string)?>(
                () => new HttpRequestMessage(HttpMethod.Get, Api(string.Create(CultureInfo.InvariantCulture, $"photo/{userId}?v={version}"))),
                async r => (await r.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false), r.Content.Headers.ContentType?.MediaType ?? "image/jpeg"),
                cancellationToken).ConfigureAwait(false);
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Refused)
        {
            return null;
        }
    }

    public Task<ChatChoicesDto> ChoicesAsync(CancellationToken cancellationToken = default) => GetAsync("choices", Json.ChatChoicesDto, cancellationToken);

    public async Task<IReadOnlyList<ChatConversationDto>> ListAsync(CancellationToken cancellationToken = default) =>
        await GetAsync("conversations", Json.ListChatConversationDto, cancellationToken).ConfigureAwait(false);

    public Task<ChatConversationDetailDto> CreateAsync(NewConversationRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, "conversations", request, Json.NewConversationRequest, Json.ChatConversationDetailDto, cancellationToken);

    public Task<ChatConversationDetailDto> GetAsync(Guid id, CancellationToken cancellationToken = default) =>
        GetAsync($"conversations/{id}", Json.ChatConversationDetailDto, cancellationToken);

    public Task<ChatConversationDetailDto> RenameAsync(Guid id, string name, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Patch, $"conversations/{id}", new RenameConversationRequest(name), Json.RenameConversationRequest, Json.ChatConversationDetailDto, cancellationToken);

    public Task DeleteAsync(Guid id, CancellationToken cancellationToken = default) => DeleteAsync($"conversations/{id}", cancellationToken);

    public Task<ChatConversationDetailDto> AddMemberAsync(Guid id, AddChatMemberRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"conversations/{id}/members", request, Json.AddChatMemberRequest, Json.ChatConversationDetailDto, cancellationToken);

    public Task<ChatConversationDetailDto> SetAdminAsync(Guid id, Guid memberId, bool isAdmin, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Patch, $"conversations/{id}/members/{memberId}", new ChatAdminRequest(isAdmin), Json.ChatAdminRequest, Json.ChatConversationDetailDto, cancellationToken);

    /// <summary>Removes a member from a group, or (with the member's own id) leaves it.</summary>
    public Task RemoveMemberAsync(Guid id, Guid memberId, CancellationToken cancellationToken = default) =>
        DeleteAsync($"conversations/{id}/members/{memberId}", cancellationToken);

    public Task<ChatConversationDetailDto> PutKeysAsync(Guid id, ChatKeysRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"conversations/{id}/keys", request, Json.ChatKeysRequest, Json.ChatConversationDetailDto, cancellationToken);

    /// <summary>Messages after <paramref name="after"/>, or before <paramref name="before"/>, or the newest.</summary>
    public Task<ChatMessagesDto> MessagesAsync(Guid id, long? after = null, long? before = null, CancellationToken cancellationToken = default)
    {
        var query = after is { } a ? string.Create(CultureInfo.InvariantCulture, $"?after={a}")
            : before is { } b ? string.Create(CultureInfo.InvariantCulture, $"?before={b}") : string.Empty;
        return GetAsync($"conversations/{id}/messages{query}", Json.ChatMessagesDto, cancellationToken);
    }

    public Task<ChatMessageDto> SendAsync(Guid id, NewChatMessageRequest request, CancellationToken cancellationToken = default) =>
        SendAsync(HttpMethod.Post, $"conversations/{id}/messages", request, Json.NewChatMessageRequest, Json.ChatMessageDto, cancellationToken);

    public Task MarkReadAsync(Guid id, long seq, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api($"conversations/{id}/read")) { Content = JsonContent.Create(new ChatReadRequest(seq), Json.ChatReadRequest) },
            _ => Task.FromResult(true), cancellationToken);

    public Task DeleteMessageAsync(Guid messageId, CancellationToken cancellationToken = default) => DeleteAsync($"messages/{messageId}", cancellationToken);

    /// <summary>Blocks a member: no direct messages either way, and their messages in groups are left out on this member's devices.</summary>
    public Task BlockAsync(Guid userId, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Put, Api($"blocks/{userId}")), _ => Task.FromResult(true), cancellationToken);

    public Task UnblockAsync(Guid userId, CancellationToken cancellationToken = default) => DeleteAsync($"blocks/{userId}", cancellationToken);

    /// <summary>Reports a member or a message to the people who run the portal.</summary>
    public Task ReportAsync(ChatReportRequest request, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api("reports")) { Content = JsonContent.Create(request, Json.ChatReportRequest) },
            _ => Task.FromResult(true), cancellationToken);

    /// <summary>The logo of the member's organisation with its content type; null without one.</summary>
    public async Task<(byte[] Data, string ContentType)?> LogoAsync(int version, CancellationToken cancellationToken = default)
    {
        try
        {
            return await portal.SendAsync<(byte[], string)?>(
                () => new HttpRequestMessage(HttpMethod.Get, Api(string.Create(CultureInfo.InvariantCulture, $"logo?v={version}"))),
                async r => (await r.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false), r.Content.Headers.ContentType?.MediaType ?? "image/png"),
                cancellationToken).ConfigureAwait(false);
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Refused)
        {
            return null;
        }
    }

    /// <summary>Uploads a file that is already encrypted, to send in a message next.</summary>
    public Task<ChatFileDto> UploadFileAsync(Guid id, byte[] cipher, CancellationToken cancellationToken = default) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Post, Api($"conversations/{id}/files")) { Content = PortalClient.Binary(new ByteArrayContent(cipher)) },
            r => ReadAsync(r, Json.ChatFileDto, cancellationToken), cancellationToken, large: true);

    /// <summary>The encrypted content of a shared file; null when the portal no longer has it.</summary>
    public async Task<byte[]?> DownloadFileAsync(Guid fileId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await portal.SendAsync<byte[]?>(() => new HttpRequestMessage(HttpMethod.Get, Api($"files/{fileId}")),
                async r => await r.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false), cancellationToken, large: true).ConfigureAwait(false);
        }
        catch (PortalClientException ex) when (ex.Failure == PortalFailure.Refused)
        {
            return null;
        }
    }

    private Uri Api(string path) => new(portal.Portal, $"api/{SyncApi.ApiVersion}/member/chat/{path}");

    private Task<T> GetAsync<T>(string path, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Get, Api(path)), r => ReadAsync(r, type, cancellationToken), cancellationToken);

    private Task<TAnswer> SendAsync<TRequest, TAnswer>(
        HttpMethod method, string path, TRequest request, JsonTypeInfo<TRequest> requestType, JsonTypeInfo<TAnswer> answerType, CancellationToken cancellationToken) =>
        portal.SendAsync(() => new HttpRequestMessage(method, Api(path)) { Content = JsonContent.Create(request, requestType) },
            r => ReadAsync(r, answerType, cancellationToken), cancellationToken);

    private async Task DeleteAsync(string path, CancellationToken cancellationToken) =>
        await portal.SendAsync(() => new HttpRequestMessage(HttpMethod.Delete, Api(path)), _ => Task.FromResult(true), cancellationToken).ConfigureAwait(false);

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, JsonTypeInfo<T> type, CancellationToken cancellationToken) =>
        await response.Content.ReadFromJsonAsync(type, cancellationToken).ConfigureAwait(false)
        ?? throw new PortalClientException(PortalFailure.Unreachable, "The portal sent an answer that could not be read.");
}
