using System.ComponentModel.DataAnnotations;

namespace Cantibeam.Portal.Data.Entities;

/// <summary>Anything stored for one organisation. Every query on these is filtered to the current organisation.</summary>
public interface IOrganisationOwned
{
    /// <summary>The organisation the record belongs to.</summary>
    Guid OrganisationId { get; set; }
}

/// <summary>A church or team: its members, schedules, library and settings, kept strictly apart from all others.</summary>
public sealed class Organisation
{
    /// <summary>The default number of days a schedule is kept after its date.</summary>
    public const int DefaultRetentionDays = 14;

    /// <summary>How long a deleted organisation can still be restored.</summary>
    public static readonly TimeSpan RestorePeriod = TimeSpan.FromDays(14);

    public Guid Id { get; set; } = Guid.NewGuid();

    [MaxLength(200)]
    public string Name { get; set; } = string.Empty;

    /// <summary>The language of the portal for members who did not choose their own ("en", "nl", ...).</summary>
    [MaxLength(10)]
    public string Language { get; set; } = "en";

    /// <summary>
    /// The organisation's own words for the check of capitals and spelling in the song editor, one per line, added
    /// to the standard list.
    /// </summary>
    [MaxLength(4000)]
    public string OwnWords { get; set; } = string.Empty;

    /// <summary>Days a schedule is kept after its date, with its files.</summary>
    public int RetentionDays { get; set; } = DefaultRetentionDays;

    /// <summary>The organisation's file key, encrypted with the portal's master key.</summary>
    [MaxLength(512)]
    public byte[] WrappedDataKey { get; set; } = [];

    /// <summary>The AI service for automatic translation: "Claude", "OpenAI" or "Custom"; empty when none.</summary>
    [MaxLength(40)]
    public string AiProvider { get; set; } = string.Empty;

    [MaxLength(100)]
    public string AiModel { get; set; } = string.Empty;

    /// <summary>An optional lighter model for small tasks such as choosing songs for a theme; empty uses <see cref="AiModel"/>.</summary>
    [MaxLength(100)]
    public string AiLightModel { get; set; } = string.Empty;

    /// <summary>The most requests members make to the AI service in a day (UTC); 0 for no limit.</summary>
    public int AiDailyLimit { get; set; }

    /// <summary>The day (UTC) <see cref="AiUsed"/> counts; null before the first request.</summary>
    public DateOnly? AiUsedOn { get; set; }

    /// <summary>The requests made to the AI service on <see cref="AiUsedOn"/>.</summary>
    public int AiUsed { get; set; }

    [MaxLength(400)]
    public string AiBaseUrl { get; set; } = string.Empty;

    /// <summary>The AI service's API key, encrypted with the organisation's data key; empty when none.</summary>
    [MaxLength(4096)]
    public byte[] AiApiKeyProtected { get; set; } = [];

    /// <summary>
    /// Counts every change to the organisation's synced library (songs, files, uses), so a device asks for the
    /// changes after the number it last saw. A concurrency token: two writers cannot hand out the same number.
    /// </summary>
    [ConcurrencyCheck]
    public long ChangeCounter { get; set; }

    /// <summary>
    /// True when an owner turned on AI assistants: members may then connect an AI system to the portal's MCP
    /// server, which acts for them with limited rights. Turning it off removes those connections.
    /// </summary>
    public bool McpEnabled { get; set; }

    /// <summary>
    /// The calendar feed: above zero it is on, and its link is made from this number, so a new number makes a new
    /// link and the old one stops working. Turning it off makes the number negative, so turning it on again gives a
    /// link that was never handed out.
    /// </summary>
    public int CalendarVersion { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>When an owner asked to delete the organisation; it is removed <see cref="RestorePeriod"/> later.</summary>
    public DateTimeOffset? DeletionRequestedAt { get; set; }

    /// <summary>When the organisation will be removed, or null when no deletion is pending.</summary>
    public DateTimeOffset? DeletionDueAt => DeletionRequestedAt + RestorePeriod;

    /// <summary>
    /// When the portal's administrator blocked the organisation; null when it is not blocked. While blocked,
    /// members and linked apps cannot use it and its shared links are off; nothing is removed.
    /// </summary>
    public DateTimeOffset? BlockedAt { get; set; }

    /// <summary>True when members and apps may use the organisation: not blocked, and not being deleted.</summary>
    public bool IsOpen => DeletionRequestedAt is null && BlockedAt is null;
}
