using System.Linq.Expressions;
using Cantibeam.Portal.Data.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cantibeam.Portal.Data;

/// <summary>Tells the data layer which organisation the current request works for.</summary>
public interface IOrganisationContext
{
    /// <summary>
    /// The organisation of the signed-in user or linked app; null when there is none (then organisation data
    /// cannot be read at all).
    /// </summary>
    Guid? OrganisationId { get; }
}

/// <summary>An organisation context fixed at creation, for background work and tests.</summary>
public sealed class FixedOrganisationContext(Guid? organisationId) : IOrganisationContext
{
    public Guid? OrganisationId { get; } = organisationId;
}

/// <summary>
/// An organisation that becomes known once the context has looked up its user: until then the context sees no
/// organisation data, and once set it cannot change. This saves a second context (and its connection) per
/// operation just to find the organisation first.
/// </summary>
public sealed class LateOrganisationContext : IOrganisationContext
{
    public Guid? OrganisationId { get; private set; }

    /// <summary>Fixes the organisation; a second, different one is refused.</summary>
    public void Set(Guid organisationId)
    {
        if (OrganisationId is { } current && current != organisationId)
        {
            throw new InvalidOperationException("The organisation of a database context cannot change.");
        }

        OrganisationId = organisationId;
    }
}

/// <summary>
/// The portal's database. Every entity that belongs to an organisation is filtered to
/// <see cref="IOrganisationContext.OrganisationId"/>, so no query can see another organisation's data unless it
/// explicitly calls <c>IgnoreQueryFilters()</c> (only the retention job and sign-in do).
/// </summary>
public sealed class PortalDbContext(DbContextOptions<PortalDbContext> options, IOrganisationContext organisation)
    : IdentityDbContext<PortalUser, IdentityRole<Guid>, Guid>(options)
{
    /// <summary>The organisation queries are filtered to; <see cref="Guid.Empty"/> matches nothing.</summary>
    public Guid CurrentOrganisationId => organisation.OrganisationId ?? Guid.Empty;

    public DbSet<Organisation> Organisations => Set<Organisation>();

    public DbSet<Invitation> Invitations => Set<Invitation>();

    public DbSet<AppLink> AppLinks => Set<AppLink>();

    public DbSet<AppToken> AppTokens => Set<AppToken>();

    public DbSet<AuthorisationCode> AuthorisationCodes => Set<AuthorisationCode>();

    public DbSet<LibrarySong> Songs => Set<LibrarySong>();

    public DbSet<LibraryFile> LibraryFiles => Set<LibraryFile>();

    public DbSet<SongUseRecord> SongUses => Set<SongUseRecord>();

    public DbSet<StoredFile> StoredFiles => Set<StoredFile>();

    public DbSet<PortalSchedule> Schedules => Set<PortalSchedule>();

    public DbSet<ScheduleTemplate> ScheduleTemplates => Set<ScheduleTemplate>();

    public DbSet<ScheduleComment> ScheduleComments => Set<ScheduleComment>();

    public DbSet<ScheduleRole> ScheduleRoles => Set<ScheduleRole>();

    public DbSet<Unavailability> Unavailabilities => Set<Unavailability>();

    public DbSet<SongNote> SongNotes => Set<SongNote>();

    public DbSet<SongProposal> SongProposals => Set<SongProposal>();

    public DbSet<Note> Notes => Set<Note>();

    /// <summary>AI systems registered to use the MCP server.</summary>
    public DbSet<OAuthClient> OAuthClients => Set<OAuthClient>();

    /// <summary>Security-relevant events per organisation, for its owners.</summary>
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    /// <summary>The account of the person who runs the portal (not a member of any organisation).</summary>
    public DbSet<Administrator> Administrators => Set<Administrator>();

    /// <summary>The chat keys of members who set a chat password.</summary>
    public DbSet<ChatIdentity> ChatIdentities => Set<ChatIdentity>();

    public DbSet<ProfilePhoto> ProfilePhotos => Set<ProfilePhoto>();

    public DbSet<OrganisationLogo> OrganisationLogos => Set<OrganisationLogo>();

    public DbSet<ChatConversation> ChatConversations => Set<ChatConversation>();

    public DbSet<ChatMember> ChatMembers => Set<ChatMember>();

    public DbSet<ChatKey> ChatKeys => Set<ChatKey>();

    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();

    public DbSet<ChatFile> ChatFiles => Set<ChatFile>();

    public DbSet<ChatBlock> ChatBlocks => Set<ChatBlock>();

    public DbSet<ChatReport> ChatReports => Set<ChatReport>();

    /// <summary>Leases on background jobs, so one instance at a time runs each.</summary>
    public DbSet<JobLease> JobLeases => Set<JobLease>();

    /// <summary>Recent account mails and registrations, counted across instances.</summary>
    public DbSet<MailCount> MailCounts => Set<MailCount>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        base.OnModelCreating(builder);

        builder.Entity<PortalUser>(e =>
        {
            e.HasOne(u => u.Organisation).WithMany().HasForeignKey(u => u.OrganisationId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(u => u.OrganisationId);
        });

        builder.Entity<Invitation>(e =>
        {
            e.HasIndex(i => i.TokenHash).IsUnique();
            e.HasIndex(i => new { i.OrganisationId, i.Email });
        });

        builder.Entity<AppLink>(e =>
        {
            e.HasIndex(l => l.OrganisationId);
            e.HasMany(l => l.Tokens).WithOne(t => t.AppLink).HasForeignKey(t => t.AppLinkId).OnDelete(DeleteBehavior.Cascade);
        });
        builder.Entity<AppToken>(e =>
        {
            e.HasIndex(t => t.TokenHash).IsUnique();
            e.Property(t => t.Kind).HasConversion<string>().HasMaxLength(20);
        });
        builder.Entity<AuthorisationCode>().HasIndex(c => c.CodeHash).IsUnique();
        builder.Entity<AppLink>().Property(l => l.Kind).HasConversion<string>().HasMaxLength(20);
        builder.Entity<OAuthClient>().HasIndex(c => c.ClientId).IsUnique();

        builder.Entity<LibrarySong>(e =>
        {
            // Keyed per organisation: the same library restored on devices of two organisations keeps its ids in both.
            e.HasKey(s => new { s.OrganisationId, s.Id });
            e.Property(s => s.Id).ValueGeneratedNever();
            e.HasIndex(s => new { s.OrganisationId, s.ChangeVersion });
            e.HasIndex(s => new { s.OrganisationId, s.Title });
        });
        builder.Entity<LibraryFile>(e =>
        {
            e.Property(f => f.Kind).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(f => new { f.OrganisationId, f.Kind, f.Name }).IsUnique();
            e.HasIndex(f => new { f.OrganisationId, f.ChangeVersion });
            e.HasOne(f => f.StoredFile).WithMany().HasForeignKey(f => f.StoredFileId).OnDelete(DeleteBehavior.SetNull);
        });
        builder.Entity<SongUseRecord>(e =>
        {
            e.HasKey(u => new { u.OrganisationId, u.Id });
            e.Property(u => u.Id).ValueGeneratedNever();
            e.HasIndex(u => new { u.OrganisationId, u.ChangeVersion });
            e.HasIndex(u => new { u.OrganisationId, u.UsedAt });
        });
        builder.Entity<StoredFile>().HasIndex(f => new { f.OrganisationId, f.ScheduleId });

        builder.Entity<PortalSchedule>(e =>
        {
            e.Property(s => s.Status).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(s => new { s.OrganisationId, s.Date });
        });
        builder.Entity<ScheduleTemplate>().HasIndex(t => new { t.OrganisationId, t.Name });
        builder.Entity<ScheduleComment>().HasIndex(c => new { c.OrganisationId, c.ScheduleId });
        builder.Entity<ScheduleRole>(e =>
        {
            e.HasIndex(r => new { r.OrganisationId, r.ScheduleId });
            e.HasIndex(r => new { r.OrganisationId, r.UserId });
            e.Property(r => r.Answer).HasConversion<string>().HasMaxLength(20);
        });
        builder.Entity<Unavailability>().HasIndex(u => new { u.OrganisationId, u.UserId, u.To });
        builder.Entity<SongNote>().HasIndex(n => new { n.OrganisationId, n.UserId, n.SongId }).IsUnique();
        builder.Entity<SongProposal>().HasIndex(p => new { p.OrganisationId, p.ScheduleId });
        builder.Entity<MailCount>(e =>
        {
            e.Property(m => m.Kind).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(m => new { m.Kind, m.Key, m.At });
        });
        builder.Entity<AuditEntry>(e =>
        {
            e.Property(a => a.Action).HasConversion<string>().HasMaxLength(40);
            e.HasIndex(a => new { a.OrganisationId, a.At });
        });
        builder.Entity<Administrator>().HasIndex(a => a.Email).IsUnique();
        builder.Entity<ChatConversation>(e =>
        {
            e.Property(c => c.Kind).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(c => new { c.OrganisationId, c.DirectKey }).IsUnique();
            e.HasIndex(c => new { c.OrganisationId, c.ScheduleId });
        });
        builder.Entity<ChatMember>(e =>
        {
            e.HasIndex(m => new { m.ConversationId, m.UserId }).IsUnique();
            e.HasIndex(m => new { m.OrganisationId, m.UserId });
        });
        builder.Entity<ChatKey>().HasIndex(k => new { k.ConversationId, k.UserId, k.Version }).IsUnique();
        builder.Entity<ChatMessage>(e =>
        {
            e.Property(m => m.Kind).HasConversion<string>().HasMaxLength(20);
            e.HasIndex(m => new { m.ConversationId, m.Seq }).IsUnique();
        });
        builder.Entity<ChatFile>().HasIndex(f => new { f.OrganisationId, f.ConversationId });
        builder.Entity<ChatBlock>(e =>
        {
            e.HasIndex(b => new { b.UserId, b.BlockedUserId }).IsUnique();
            e.HasIndex(b => new { b.OrganisationId, b.BlockedUserId });
        });
        builder.Entity<ChatReport>().HasIndex(r => new { r.HandledAt, r.CreatedAt });
        builder.Entity<Note>(e =>
        {
            e.HasIndex(n => new { n.OrganisationId, n.RecipientId });
            e.HasIndex(n => new { n.OrganisationId, n.ScheduleId });
        });

        foreach (var type in builder.Model.GetEntityTypes().Where(t => typeof(IOrganisationOwned).IsAssignableFrom(t.ClrType)))
        {
            builder.Entity(type.ClrType).HasQueryFilter(OrganisationFilter(type.ClrType));
        }

        // Deleted schedules wait in the trash: hidden like another organisation's, so no list, sync or assistant
        // sees them. Only the trash itself and the clean-up jobs look past this filter.
        builder.Entity<PortalSchedule>().HasQueryFilter(s => s.OrganisationId == CurrentOrganisationId && s.DeletedAt == null);

        if (string.Equals(Database.ProviderName, "Microsoft.EntityFrameworkCore.Sqlite", StringComparison.Ordinal))
        {
            // SQLite cannot compare or sort DateTimeOffset text; store UTC ticks instead.
            foreach (var property in builder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                         .Where(p => p.ClrType == typeof(DateTimeOffset) || p.ClrType == typeof(DateTimeOffset?)))
            {
                property.SetValueConverter(new DateTimeOffsetToBinaryConverter());
            }
        }
        else if (string.Equals(Database.ProviderName, "MySql.EntityFrameworkCore", StringComparison.Ordinal))
        {
            // MySQL's datetime drops fractions of a second unless told otherwise; sync compares exact times.
            foreach (var property in builder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                         .Where(p => p.ClrType == typeof(DateTimeOffset) || p.ClrType == typeof(DateTimeOffset?)))
            {
                property.SetPrecision(6);
            }

            // MySql.Data hands a date column back as DateTime and then cannot cast it to DateOnly (seen on
            // MariaDB); read and write it as DateTime and keep the column a plain date.
            foreach (var property in builder.Model.GetEntityTypes().SelectMany(t => t.GetProperties())
                         .Where(p => p.ClrType == typeof(DateOnly) || p.ClrType == typeof(DateOnly?)))
            {
                property.SetValueConverter(new ValueConverter<DateOnly, DateTime>(
                    d => d.ToDateTime(TimeOnly.MinValue), d => DateOnly.FromDateTime(d)));
                property.SetColumnType("date");
            }
        }
    }

    // e => e.OrganisationId == this.CurrentOrganisationId, built per entity type. Referencing the context
    // makes EF read the property at every query instead of baking a value into the cached model.
    private LambdaExpression OrganisationFilter(Type type)
    {
        var entity = Expression.Parameter(type, "e");
        var body = Expression.Equal(
            Expression.Property(entity, nameof(IOrganisationOwned.OrganisationId)),
            Expression.Property(Expression.Constant(this), nameof(CurrentOrganisationId)));
        return Expression.Lambda(body, entity);
    }
}
