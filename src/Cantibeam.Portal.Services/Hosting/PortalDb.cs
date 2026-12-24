using Cantibeam.Portal.Data;
using Cantibeam.Portal.Data.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Services.Hosting;

/// <summary>
/// Makes a short-lived database context for one organisation. Services open one per operation (the pattern
/// Blazor Server needs), and the context can only see that organisation's data.
/// </summary>
public sealed class PortalDb(DbContextOptions<PortalDbContext> options, TimeProvider clock)
{
    /// <summary>The clock every service uses, so tests can move time.</summary>
    public TimeProvider Clock { get; } = clock;

    /// <summary>The current time (UTC).</summary>
    public DateTimeOffset Now => Clock.GetUtcNow();

    /// <summary>A context limited to <paramref name="organisationId"/>.</summary>
    public PortalDbContext For(Guid organisationId) => new(options, new FixedOrganisationContext(organisationId));

    /// <summary>
    /// A context that sees no organisation data, only accounts and organisations themselves (sign-in, OAuth, the
    /// retention job, which uses <c>IgnoreQueryFilters</c> deliberately).
    /// </summary>
    public PortalDbContext Unscoped() => new(options, new FixedOrganisationContext(null));

    /// <summary>
    /// Loads the user and checks they still exist and their organisation is not blocked or being deleted. Every service call
    /// starts here, so a removed member or a demoted owner loses access at once, whatever their session says.
    /// </summary>
    public async Task<PortalUser> RequireMemberAsync(PortalDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var user = await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user?.Organisation is null || user.OrganisationId != db.CurrentOrganisationId)
        {
            throw PortalException.Forbidden();
        }

        if (user.Organisation.DeletionRequestedAt is not null)
        {
            throw new PortalException(PortalErrorKind.Forbidden, "This organisation is being deleted.");
        }

        if (user.Organisation.BlockedAt is not null)
        {
            throw new PortalException(PortalErrorKind.Forbidden, "This organisation is blocked. Ask the administrator of this portal why.");
        }

        return user;
    }

    /// <summary>As <see cref="RequireMemberAsync"/>, and the user must be an owner.</summary>
    public async Task<PortalUser> RequireOwnerAsync(PortalDbContext db, Guid userId, CancellationToken cancellationToken)
    {
        var user = await RequireMemberAsync(db, userId, cancellationToken).ConfigureAwait(false);
        return user.IsOwner ? user : throw PortalException.Forbidden();
    }

    /// <summary>The organisation of a user; refuses users that do not exist.</summary>
    public async Task<Guid> OrganisationOfAsync(Guid userId, CancellationToken cancellationToken)
    {
        await using var db = Unscoped();
        var organisationId = await db.Users.Where(u => u.Id == userId).Select(u => (Guid?)u.OrganisationId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return organisationId ?? throw PortalException.Forbidden();
    }

    /// <summary>
    /// A context for the user's organisation, after checking the user with <see cref="RequireMemberAsync"/> (or
    /// <see cref="RequireOwnerAsync"/>). The caller disposes the context.
    /// </summary>
    public async Task<(PortalDbContext Db, PortalUser User)> OpenForMemberAsync(Guid userId, bool ownerOnly, CancellationToken cancellationToken)
    {
        // The organisation is not known yet: it comes from the user this same context loads. Until it is set the
        // context sees no organisation data at all.
        var organisation = new LateOrganisationContext();
        var db = new PortalDbContext(options, organisation);
        try
        {
            // One connection for the whole operation. Left alone, every query takes a connection from the pool
            // and gives it back, and a database server over the network is asked twice more each time (is it
            // still there, which database) before the query itself.
            await db.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var user = await db.Users.Include(u => u.Organisation).SingleOrDefaultAsync(u => u.Id == userId, cancellationToken).ConfigureAwait(false);
            if (user?.Organisation is null)
            {
                throw PortalException.Forbidden();
            }

            organisation.Set(user.OrganisationId);
            if (user.Organisation.DeletionRequestedAt is not null)
            {
                throw new PortalException(PortalErrorKind.Forbidden, "This organisation is being deleted.");
            }

            if (user.Organisation.BlockedAt is not null)
            {
                throw new PortalException(PortalErrorKind.Forbidden, "This organisation is blocked. Ask the administrator of this portal why.");
            }

            if (ownerOnly && !user.IsOwner)
            {
                throw PortalException.Forbidden();
            }

            return (db, user);
        }
        catch
        {
            await db.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Runs <paramref name="work"/> with a fresh context, again when another writer changed the same rows first
    /// (the organisation's change counter or a schedule version), up to five times.
    /// </summary>
    public async Task<T> RetryOnConflictAsync<T>(Guid organisationId, Func<PortalDbContext, Task<T>> work, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(work);
        for (var attempt = 1; ; attempt++)
        {
            await using var db = For(organisationId);
            try
            {
                return await work(db).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException) when (attempt < 5)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20 * attempt), Clock, cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
