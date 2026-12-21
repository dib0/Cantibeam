using Cantibeam.Portal.Data;
using Cantibeam.Portal.Infrastructure;
using Cantibeam.Portal.Services.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;

namespace Cantibeam.Portal.Tests;

public sealed class DatabaseCopyTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-portal-copy-").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Connection(string name) => $"Data Source={Path.Combine(_dir, name)};Pooling=False";

    private static DbContextOptions<PortalDbContext> Sqlite(string connection)
    {
        var options = new DbContextOptionsBuilder<PortalDbContext>();
        PortalDatabase.Configure(options, DatabaseProvider.Sqlite, connection);
        return options.Options;
    }

    private static string SourceOf(PortalFixture portal) => $"Data Source={Path.Combine(portal.DataDirectory, "portal.db")};Pooling=False";

    private static IConfiguration Settings(PortalFixture portal) => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
    {
        ["Portal:DataDirectory"] = portal.DataDirectory,
        ["Database:Provider"] = "Sqlite",
        ["Database:ConnectionString"] = SourceOf(portal),
    }).Build();

    [Fact]
    public async Task Everything_is_copied_to_an_empty_database_and_a_filled_one_is_refused()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.AddMemberAsync(owner);
        await portal.LinkAppAsync(owner);
        var scheduleId = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2027, 1, 3), "Sunday morning", cancellationToken: Ct);

        // More rows than one batch, with numbers the database hands out itself and a gap in them.
        await using (var db = portal.Portal.Unscoped())
        {
            db.UserClaims.AddRange(Enumerable.Range(0, 502).Select(i => new IdentityUserClaim<Guid> { UserId = owner.Id, ClaimType = "t", ClaimValue = $"v{i}" }));
            await db.SaveChangesAsync(Ct);
            await db.UserClaims.Where(c => c.ClaimValue == "v0").ExecuteDeleteAsync(Ct);
        }

        var target = Sqlite(Connection("target.db"));
        var tables = await DatabaseCopy.RunAsync(Sqlite(SourceOf(portal)), target, Ct);

        Assert.Equal(1, tables.Single(t => t.Name == "Organisations").Rows);
        Assert.Equal(2, tables.Single(t => t.Name == "AspNetUsers").Rows);
        Assert.Equal(501, tables.Single(t => t.Name == "AspNetUserClaims").Rows);
        Assert.Equal(tables.Select(t => t.Name).Order(StringComparer.Ordinal), tables.Select(t => t.Name));

        await using (var source = portal.Portal.For(owner.OrganisationId))
        await using (var copy = new PortalDbContext(target, new FixedOrganisationContext(owner.OrganisationId)))
        {
            var was = await source.Schedules.AsNoTracking().SingleAsync(s => s.Id == scheduleId, Ct);
            var now = await copy.Schedules.AsNoTracking().SingleAsync(s => s.Id == scheduleId, Ct);
            Assert.Equal("Sunday morning", now.Title);
            Assert.Equal(was.Date, now.Date);
            Assert.Equal(was.CreatedAt, now.CreatedAt);
            Assert.Equal(was.ItemsJson, now.ItemsJson);

            var user = await copy.Users.Include(u => u.Organisation).SingleAsync(u => u.Id == owner.Id, Ct);
            Assert.Equal(owner.Email, user.Email);
            Assert.Equal(owner.PasswordHash, user.PasswordHash);
            Assert.True(user.IsOwner);
            Assert.Equal(
                await source.Organisations.Select(o => o.WrappedDataKey).SingleAsync(Ct),
                user.Organisation!.WrappedDataKey);
            Assert.Equal(501, await copy.UserClaims.CountAsync(Ct));
            Assert.Equal(await source.AppLinks.CountAsync(Ct), await copy.AppLinks.CountAsync(Ct));

            // The references between the tables are checked again afterwards.
            await Assert.ThrowsAsync<DbUpdateException>(async () =>
            {
                copy.UserClaims.Add(new IdentityUserClaim<Guid> { UserId = Guid.NewGuid() });
                await copy.SaveChangesAsync(Ct);
            });
        }

        var again = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseCopy.RunAsync(Sqlite(SourceOf(portal)), target, Ct));
        Assert.Contains("already holds data", again.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_that_is_missing_or_from_an_older_version_is_refused()
    {
        var missing = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            DatabaseCopy.RunAsync(Sqlite($"Data Source={Path.Combine(_dir, "no", "such", "folder.db")};Pooling=False"), Sqlite(Connection("target.db")), Ct));
        Assert.Contains("cannot be reached", missing.Message, StringComparison.Ordinal);

        var old = Sqlite(Connection("old.db"));
        await using (var db = new PortalDbContext(old, new FixedOrganisationContext(null)))
        {
            await db.GetService<IMigrator>().MigrateAsync(db.Database.GetMigrations().First(), Ct);
        }

        var older = await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseCopy.RunAsync(old, Sqlite(Connection("target.db")), Ct));
        Assert.Contains("older version", older.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(_dir, "target.db")));
    }

    [Fact]
    public void References_are_switched_off_in_each_database_servers_own_way()
    {
        Assert.StartsWith("PRAGMA", DatabaseCopy.ReferenceChecks("Microsoft.EntityFrameworkCore.Sqlite").Off, StringComparison.Ordinal);
        Assert.Equal("SET FOREIGN_KEY_CHECKS = 1;", DatabaseCopy.ReferenceChecks("MySql.EntityFrameworkCore").On);
        Assert.Contains("WITH CHECK CHECK", DatabaseCopy.ReferenceChecks("Microsoft.EntityFrameworkCore.SqlServer").On, StringComparison.Ordinal);
        Assert.Throws<InvalidOperationException>(() => DatabaseCopy.ReferenceChecks("Other"));
    }

    [Fact]
    public async Task The_command_copies_the_portals_own_database_and_says_what_it_did()
    {
        await using var portal = await PortalFixture.CreateAsync();
        await portal.RegisterAsync();
        Assert.True(DatabaseCopyCommand.Matches(["Copy-Database"]));
        Assert.False(DatabaseCopyCommand.Matches([]));
        Assert.False(DatabaseCopyCommand.Matches(["--urls", "http://localhost"]));

        using var output = new StringWriter();
        Assert.Equal(0, await DatabaseCopyCommand.RunAsync(["copy-database", "--to", "sqlite", "--to-connection", Connection("target.db")], Settings(portal), output, Ct));
        var text = output.ToString();
        Assert.Contains("Copying the Sqlite database to Sqlite...", text, StringComparison.Ordinal);
        Assert.Contains("  AspNetUsers: 1", text, StringComparison.Ordinal);
        Assert.Contains("Database__Provider=Sqlite", text, StringComparison.Ordinal);
        Assert.DoesNotContain("AspNetUserClaims", text, StringComparison.Ordinal);

        // And back, naming the source: only its connection (the provider is the configured one), or both.
        using var back = new StringWriter();
        Assert.Equal(0, await DatabaseCopyCommand.RunAsync(["copy-database", "--from-connection", Connection("target.db"), "--to", "Sqlite", "--to-connection", Connection("back.db")], Settings(portal), back, Ct));
        Assert.Equal(1, await DatabaseCopyCommand.RunAsync(["copy-database", "--from", "Sqlite", "--from-connection", Connection("target.db"), "--to", "Sqlite", "--to-connection", Connection("back.db")], Settings(portal), back, Ct));
        Assert.Contains("Not copied: The target database already holds data", back.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_command_explains_what_it_cannot_do()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var settings = Settings(portal);

        async Task<(int Code, string Text)> RunAsync(params string[] args)
        {
            using var output = new StringWriter();
            var code = await DatabaseCopyCommand.RunAsync(["copy-database", .. args], settings, output, Ct);
            return (code, output.ToString());
        }

        // Not understood: the usage, exit code 2.
        foreach (var args in new string[][] { [], ["--from", "Sqlite"], ["--to"], ["--to", "Sqlite", "--force", "yes"], ["--to", "Sqlite", "--to", "MySql"] })
        {
            var (code, text) = await RunAsync(args);
            Assert.Equal(2, code);
            Assert.Contains("Usage: Cantibeam.Portal copy-database", text, StringComparison.Ordinal);
        }

        // Understood, but refused: one line that says why, exit code 1.
        var sameDefault = await RunAsync("--from", "Sqlite", "--to", "Sqlite");
        Assert.Equal((1, true), (sameDefault.Code, sameDefault.Text.Contains("the same database", StringComparison.Ordinal)));
        var same = await RunAsync("--to", "Sqlite", "--to-connection", SourceOf(portal));
        Assert.Equal((1, true), (same.Code, same.Text.Contains("the same database", StringComparison.Ordinal)));
        var unknown = await RunAsync("--to", "Oracle");
        Assert.Equal((1, true), (unknown.Code, unknown.Text.Contains("is not supported", StringComparison.Ordinal)));
        var noConnection = await RunAsync("--to", "MySql");
        Assert.Equal((1, true), (noConnection.Code, noConnection.Text.Contains("Database:ConnectionString is required", StringComparison.Ordinal)));
        var unreachable = await RunAsync("--from", "Sqlite", "--from-connection", $"Data Source={Path.Combine(_dir, "no", "such.db")};Pooling=False", "--to", "Sqlite", "--to-connection", Connection("t.db"));
        Assert.Equal((1, true), (unreachable.Code, unreachable.Text.Contains("cannot be reached", StringComparison.Ordinal)));

        // Without settings at all, the source is the SQLite file in the default data folder: the same as the target.
        using var bare = new StringWriter();
        Assert.Equal(1, await DatabaseCopyCommand.RunAsync(["copy-database", "--to", "Sqlite"], new ConfigurationBuilder().Build(), bare, Ct));
    }
}
