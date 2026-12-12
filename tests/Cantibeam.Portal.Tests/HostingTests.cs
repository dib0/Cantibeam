using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services.Mail;
using Cantibeam.Portal.Services.Storage;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Cantibeam.Portal.Tests;

public sealed class HostingTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-portal-host-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Theory]
    [InlineData("Sqlite", DatabaseProvider.Sqlite)]
    [InlineData("mysql", DatabaseProvider.MySql)]
    [InlineData(" SqlServer ", DatabaseProvider.SqlServer)]
    public void Providers_are_read_from_the_settings(string name, DatabaseProvider expected) => Assert.Equal(expected, PortalDatabase.ParseProvider(name));

    [Theory]
    [InlineData("Oracle")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("7")]
    public void Unknown_providers_are_refused(string? name) => Assert.Throws<InvalidOperationException>(() => PortalDatabase.ParseProvider(name));

    [Fact]
    public void Sqlite_defaults_to_a_file_in_the_data_directory_and_servers_need_a_connection_string()
    {
        var portal = new PortalOptions { DataDirectory = _dir };
        Assert.Equal($"Data Source={Path.Combine(_dir, "portal.db")}", PortalDatabase.ConnectionString(new DatabaseOptions(), portal));
        Assert.Equal("Server=x", PortalDatabase.ConnectionString(new DatabaseOptions { Provider = "MySql", ConnectionString = "Server=x" }, portal));
        Assert.Throws<InvalidOperationException>(() => PortalDatabase.ConnectionString(new DatabaseOptions { Provider = "SqlServer" }, portal));
    }

    [Theory]
    [InlineData(DatabaseProvider.Sqlite, "Microsoft.EntityFrameworkCore.Sqlite")]
    [InlineData(DatabaseProvider.MySql, "MySql.EntityFrameworkCore")]
    [InlineData(DatabaseProvider.SqlServer, "Microsoft.EntityFrameworkCore.SqlServer")]
    public void Each_provider_gets_its_own_migrations(DatabaseProvider provider, string providerName)
    {
        var options = new DbContextOptionsBuilder<Data.PortalDbContext>();
        PortalDatabase.Configure(options, provider, provider == DatabaseProvider.Sqlite ? "Data Source=:memory:" : "Server=localhost;Database=x;User=x;Password=x");
        using var db = new Data.PortalDbContext(options.Options, new Data.FixedOrganisationContext(null));
        Assert.Equal(providerName, db.Database.ProviderName);
        // Every provider's model must have migrations matching it (no pending model changes).
        Assert.NotEmpty(db.Database.GetMigrations());
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Throws<ArgumentOutOfRangeException>(() => PortalDatabase.Configure(new DbContextOptionsBuilder<Data.PortalDbContext>(), (DatabaseProvider)9, "x"));
    }

    [Fact]
    public void Mysql_bulk_deletes_are_written_so_mariadb_accepts_them()
    {
        // As the provider writes them (the statement from a MariaDB log), and the form both servers accept.
        Assert.Equal(
            "DELETE `a` FROM `AuditEntries` AS `a`\nWHERE `a`.`At` < timestamp('2025-12-12 08:42:49.426257')",
            Data.MySql.PortableDeleteInterceptor.Rewrite("DELETE FROM `AuditEntries` AS `a`\nWHERE `a`.`At` < timestamp('2025-12-12 08:42:49.426257')"));
        Assert.Equal(
            "DELETE `u` FROM `portal`.`Users` AS `u`\r\nWHERE `u`.`Id` = @p0;\r\nDELETE `o` FROM `Organisations` AS `o`",
            Data.MySql.PortableDeleteInterceptor.Rewrite("DELETE FROM `portal`.`Users` AS `u`\r\nWHERE `u`.`Id` = @p0;\r\nDELETE FROM `Organisations` AS `o`"));

        // Other statements, and deletes without an alias, are left alone.
        const string update = "UPDATE `Schedules` AS `s` SET `s`.`LockedById` = NULL";
        Assert.Equal(update, Data.MySql.PortableDeleteInterceptor.Rewrite(update));
        const string plain = "DELETE FROM `MailCounts` WHERE `Id` = @p0";
        Assert.Equal(plain, Data.MySql.PortableDeleteInterceptor.Rewrite(plain));
        const string text = "INSERT INTO `Notes` (`Text`) VALUES ('DELETE FROM `x` AS `y`')";
        Assert.Equal(text, Data.MySql.PortableDeleteInterceptor.Rewrite(text));

        var options = new DbContextOptionsBuilder<Data.PortalDbContext>();
        PortalDatabase.Configure(options, DatabaseProvider.MySql, "Server=localhost;Database=x;User=x;Password=x");
        var interceptors = options.Options.FindExtension<Microsoft.EntityFrameworkCore.Infrastructure.CoreOptionsExtension>()!.Interceptors!;
        Assert.Contains(Data.MySql.PortableDeleteInterceptor.Instance, interceptors);
    }

    [Fact]
    public void Mysql_uses_a_migration_lock_that_works_on_mariadb_and_keeps_the_providers_history()
    {
        var options = new DbContextOptionsBuilder<Data.PortalDbContext>();
        PortalDatabase.Configure(options, DatabaseProvider.MySql, "Server=localhost;Database=x;User=x;Password=x");
        using var db = new Data.PortalDbContext(options.Options, new Data.FixedOrganisationContext(null));
        var history = Microsoft.EntityFrameworkCore.Infrastructure.AccessorExtensions.GetService<Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository>(db);
        Assert.IsType<Data.MySql.PortableMySqlHistoryRepository>(history);

        // The provider's own scripts are kept.
        Assert.Contains("__EFMigrationsHistory", history.GetCreateIfNotExistsScript(), StringComparison.Ordinal);
        Assert.Contains("'20260101000000_X'", history.GetDeleteScript("20260101000000_X"), StringComparison.Ordinal);

        // GET_LOCK: 1 is the lock, NULL (MariaDB, hosted servers) goes on without one, 0 is a timeout.
        Assert.True(Data.MySql.PortableMySqlHistoryRepository.IsLocked(1L));
        Assert.True(Data.MySql.PortableMySqlHistoryRepository.IsLocked(1));
        Assert.False(Data.MySql.PortableMySqlHistoryRepository.IsLocked(DBNull.Value));
        Assert.False(Data.MySql.PortableMySqlHistoryRepository.IsLocked(null));
        Assert.Throws<TimeoutException>(() => Data.MySql.PortableMySqlHistoryRepository.IsLocked(0L));
    }

    [Fact]
    public async Task Without_an_smtp_server_mail_is_written_to_the_data_directory()
    {
        var sender = new MailSender(Options.Create(new SmtpOptions()), Options.Create(new PortalOptions { DataDirectory = _dir }), NullLogger<MailSender>.Instance);
        await sender.SendAsync(new MailMessage("someone@example.org", "Hello", "First line\nSecond\n\nNext <b>paragraph</b>", new Uri("https://portal.test/x?a=1&b=2"), "Open"), TestContext.Current.CancellationToken);
        var file = Assert.Single(Directory.GetFiles(Path.Combine(_dir, "mail"), "*.eml"));
        var text = await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken);
        Assert.Contains("someone@example.org", text, StringComparison.Ordinal);
        Assert.Contains("Subject: Hello", text, StringComparison.Ordinal);

        var mime = MailSender.Build(new MailMessage("a@example.org", "S", "Plain <script>"), "Portal <p@example.org>");
        Assert.Contains("&lt;script&gt;", mime.HtmlBody, StringComparison.Ordinal);
        Assert.Equal("Plain <script>", mime.TextBody?.Trim());
    }

    [Fact]
    public void Translations_fall_back_to_english()
    {
        Assert.Equal("en", PortalText.Normalise("xx"));
        Assert.Equal("nl", PortalText.Normalise("nl"));
        Assert.False(PortalText.IsSupported(null));
        Assert.Equal("Untranslated text", PortalText.T("nl", "Untranslated text"));
        Assert.Equal("1 and 2", PortalText.FIn("en", "{0} and {1}", 1, 2));
        Assert.Equal("Use at most 5 characters.", PortalText.Message(new PortalException(PortalErrorKind.Invalid, "Use at most {0} characters.", 5)));
        Assert.Equal("Plain", PortalText.Message(new PortalException(PortalErrorKind.Invalid, "Plain")));
        // Core's texts come from the desktop app's files.
        Assert.NotEqual("Song", PortalText.T("nl", "Song"));
        Assert.Empty(new PortalException().Arguments);
        Assert.Equal("m", new PortalException("m").Message);
        Assert.Equal("m", new PortalException("m", new InvalidOperationException()).Message);
    }

    [Theory]
    [InlineData("", "http://internal:8080/")]
    [InlineData("https://portal.cantibeam.com", "https://portal.cantibeam.com/")]
    [InlineData(" https://portal.example/sub/ ", "https://portal.example/sub/")]
    [InlineData("ftp://portal.example/", "http://internal:8080/")]
    [InlineData("not a url", "http://internal:8080/")]
    public void Links_use_the_public_address_when_set(string publicUrl, string expected) =>
        Assert.Equal(expected, new PortalOptions { PublicUrl = publicUrl }.PublicBase(new Uri("http://internal:8080/")).AbsoluteUri);

    [Fact]
    public void Schedule_file_paths_carry_the_file_id()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, OrganisationFiles.FileIdOf($"portal-file:{id:N}.mp4"));
        Assert.Equal(id, OrganisationFiles.FileIdOf($"portal-file:{id:N}"));
        Assert.Null(OrganisationFiles.FileIdOf("portal-file:nope.mp4"));
        Assert.Null(OrganisationFiles.FileIdOf("/tmp/x.mp4"));
        Assert.Null(OrganisationFiles.FileIdOf(null));
    }

    [Theory]
    [InlineData(LibraryFileKind.Bible, "kjv.xml", true)]
    [InlineData(LibraryFileKind.Bible, "a/kjv.xml", false)]
    [InlineData(LibraryFileKind.Bible, "..", false)]
    [InlineData(LibraryFileKind.Bible, ".hidden", false)]
    [InlineData(LibraryFileKind.Bible, "trailing.", false)]
    [InlineData(LibraryFileKind.Bible, " spaced", false)]
    [InlineData(LibraryFileKind.Bible, "a:b", false)]
    [InlineData(LibraryFileKind.Bible, "nul.txt", false)]
    [InlineData(LibraryFileKind.Bible, "tab\tname", false)]
    [InlineData(LibraryFileKind.Bible, "", false)]
    [InlineData(LibraryFileKind.Media, "images/a.png", true)]
    [InlineData(LibraryFileKind.Media, "videos/a.mp4", true)]
    [InlineData(LibraryFileKind.Media, "other/a.png", false)]
    [InlineData((LibraryFileKind)7, "a", false)]
    public void Library_names_are_checked(LibraryFileKind kind, string name, bool valid)
    {
        Assert.Equal(valid, LibraryPath.IsValid(kind, name));
        if (valid)
        {
            Assert.StartsWith(_dir, LibraryPath.ToLocalPath(_dir, kind, name), StringComparison.Ordinal);
        }
        else
        {
            Assert.Throws<ArgumentException>(() => LibraryPath.ToLocalPath(_dir, kind, name));
        }
    }
}
