using System.ComponentModel.DataAnnotations;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>An invitation to join an organisation, sent by e-mail. Only a hash of its token is stored.</summary>
public sealed class Invitation : IOrganisationOwned
{
    /// <summary>How long an invitation can be accepted.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(7);

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    [MaxLength(256)]
    public string Email { get; set; } = string.Empty;

    /// <summary>SHA-256 of the token in the e-mailed link, lower-case hex.</summary>
    [MaxLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    public Guid InvitedById { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow + Lifetime;

    public DateTimeOffset? AcceptedAt { get; set; }
}

/// <summary>What is linked through an <see cref="AppLink"/>.</summary>
public enum AppLinkKind
{
    /// <summary>The Cantibeam desktop app: syncs the library and downloads schedules.</summary>
    Desktop,

    /// <summary>An AI assistant using the MCP server: reads the library, creates and adds to schedules.</summary>
    Assistant,

    /// <summary>The Cantibeam mobile app: shows a member what the portal's pages show, on a phone.</summary>
    Mobile,

    /// <summary>A chat bridge (to Matrix, say): reads and writes the chats of the member who linked it, and nothing else.</summary>
    Bridge,
}

/// <summary>A Cantibeam app or AI assistant linked to an organisation. Deleting it revokes its tokens.</summary>
public sealed class AppLink : IOrganisationOwned
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganisationId { get; set; }

    /// <summary>The user who linked the app; the app acts on their behalf.</summary>
    public Guid UserId { get; set; }

    [MaxLength(100)]
    public string DeviceName { get; set; } = string.Empty;

    public AppLinkKind Kind { get; set; } = AppLinkKind.Desktop;

    /// <summary>For an assistant: the <see cref="OAuthClient.ClientId"/> it registered with.</summary>
    [MaxLength(64)]
    public string? ClientId { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The last time the app used the link.</summary>
    public DateTimeOffset? LastSeenAt { get; set; }

    public List<AppToken> Tokens { get; set; } = [];
}

/// <summary>What an <see cref="AppToken"/> is for.</summary>
public enum AppTokenKind
{
    /// <summary>Sent with each API call; lives an hour.</summary>
    Access,

    /// <summary>Exchanged for a new access token; replaced at every use.</summary>
    Refresh,
}

/// <summary>A token of an app link. Only a hash is stored.</summary>
public sealed class AppToken
{
    /// <summary>How long an access token is valid.</summary>
    public static readonly TimeSpan AccessLifetime = TimeSpan.FromHours(1);

    /// <summary>How long a refresh token may go unused before the app must be linked again.</summary>
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(90);

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid AppLinkId { get; set; }

    public AppLink? AppLink { get; set; }

    public AppTokenKind Kind { get; set; }

    /// <summary>SHA-256 of the token, lower-case hex.</summary>
    [MaxLength(64)]
    public string TokenHash { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; }

    /// <summary>
    /// For a refresh token: when it was exchanged. A refresh token used a second time means it was stolen, and
    /// the whole link is revoked (RFC 6819 section 5.2.2.3).
    /// </summary>
    public DateTimeOffset? UsedAt { get; set; }
}

/// <summary>A one-time OAuth authorisation code, waiting to be exchanged by the app that asked for it.</summary>
public sealed class AuthorisationCode
{
    /// <summary>How long a code can be exchanged.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);

    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(64)]
    public string CodeHash { get; set; } = string.Empty;

    public Guid OrganisationId { get; set; }

    public Guid UserId { get; set; }

    [MaxLength(100)]
    public string DeviceName { get; set; } = string.Empty;

    /// <summary>The PKCE code challenge (S256), base64url.</summary>
    [MaxLength(128)]
    public string CodeChallenge { get; set; } = string.Empty;

    [MaxLength(400)]
    public string RedirectUri { get; set; } = string.Empty;

    /// <summary>The client that asked: the desktop app's fixed id, or a registered assistant's.</summary>
    [MaxLength(64)]
    public string ClientId { get; set; } = string.Empty;

    public DateTimeOffset ExpiresAt { get; set; } = DateTimeOffset.UtcNow + Lifetime;

    public bool Used { get; set; }
}

/// <summary>
/// An AI system that registered itself to use the MCP server (OAuth dynamic client registration, RFC 7591). It is
/// a public client: it proves itself with PKCE, and a code is only ever sent to one of its registered addresses.
/// It belongs to no organisation until a member approves it on the consent page.
/// </summary>
public sealed class OAuthClient
{
    /// <summary>Clients that were never used, or not for this long, are removed.</summary>
    public static readonly TimeSpan UnusedLifetime = TimeSpan.FromDays(90);

    /// <summary>The most redirect addresses a client may register.</summary>
    public const int MaxRedirectUris = 5;

    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The random public id the client sends as client_id.</summary>
    [MaxLength(64)]
    public string ClientId { get; set; } = string.Empty;

    /// <summary>The name the client gave, shown on the consent page and in the linked apps.</summary>
    [MaxLength(100)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The registered redirect addresses, one per line; a request must use one of them exactly.</summary>
    [MaxLength(2100)]
    public string RedirectUris { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset? LastUsedAt { get; set; }

    /// <summary>The registered redirect addresses.</summary>
    public IReadOnlyList<string> RedirectUriList => RedirectUris.Split('\n', StringSplitOptions.RemoveEmptyEntries);
}
