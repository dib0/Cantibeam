using Cantibeam.Core.Songs;
using Cantibeam.Core.Storage;
using Microsoft.Data.Sqlite;

namespace Cantibeam.Tests;

public sealed class SongUsageTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cantibeam-usage-").FullName;

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete(_dir, recursive: true);
    }

    private static readonly DateTimeOffset Sunday = new(2026, 11, 1, 10, 0, 0, TimeSpan.FromHours(1));

    [Fact]
    public async Task Uses_are_noted_once_per_service_and_kept_after_the_song_is_deleted()
    {
        var ct = TestContext.Current.CancellationToken;
        using var repo = new SongRepository(Path.Combine(_dir, "db.sqlite"));
        await repo.InitialiseAsync(ct);
        var grace = new Song { Title = "Amazing Grace", Author = "John Newton", Ccli = "22025", Copyright = "Public domain" };
        grace.Id = await repo.SaveAsync(grace, ct);

        Assert.True(await repo.RecordUseAsync(grace, Sunday, ct));
        Assert.False(await repo.RecordUseAsync(grace, Sunday.AddMinutes(40), ct)); // same service
        Assert.True(await repo.RecordUseAsync(grace, Sunday.AddDays(7), ct));
        // A song from a schedule file, not in the library: matched by title.
        var visitor = new Song { Title = "Visiting Song" };
        Assert.True(await repo.RecordUseAsync(visitor, Sunday, ct));
        Assert.False(await repo.RecordUseAsync(new Song { Title = "visiting song" }, Sunday.AddHours(1), ct));

        await repo.DeleteAsync(grace.Id, ct);
        var uses = await repo.GetUsesAsync(Sunday.AddDays(-1), Sunday.AddDays(30), ct);
        Assert.Equal(3, uses.Count);
        Assert.Equal(grace.Id, uses[0].SongId);
        Assert.Null(uses.Single(u => u.Title == "Visiting Song").SongId);
        Assert.Equal(Sunday, uses[0].UsedAt);
        Assert.Equal("22025", uses[0].Ccli);

        // The period excludes its end.
        Assert.Equal(2, (await repo.GetUsesAsync(Sunday, Sunday.AddDays(7), ct)).Count);

        // Kept for a number of years: older uses go.
        Assert.Equal(2, await repo.DeleteUsesBeforeAsync(Sunday.AddDays(1), ct));
        Assert.Equal(0, await repo.DeleteUsesBeforeAsync(Sunday.AddDays(1), ct));
        Assert.Single(await repo.GetUsesAsync(DateTimeOffset.MinValue, DateTimeOffset.MaxValue, ct));

        Assert.Equal(1, await repo.ClearUsesAsync(ct));
        Assert.Empty(await repo.GetUsesAsync(DateTimeOffset.MinValue.AddYears(1), DateTimeOffset.MaxValue.AddYears(-1), ct));
    }

    [Fact]
    public async Task A_database_from_before_the_log_gets_it()
    {
        var ct = TestContext.Current.CancellationToken;
        var file = Path.Combine(_dir, "old.sqlite");
        using (var repo = new SongRepository(file))
        {
            await repo.InitialiseAsync(ct);
        }

        using (var connection = new SqliteConnection($"Data Source={file}"))
        {
            connection.Open();
            using var cmd = connection.CreateCommand();
            cmd.CommandText = "DROP TABLE song_usage; PRAGMA user_version = 1;";
            cmd.ExecuteNonQuery();
        }

        SqliteConnection.ClearAllPools();
        using var upgraded = new SongRepository(file);
        await upgraded.InitialiseAsync(ct);
        Assert.True(await upgraded.RecordUseAsync(new Song { Title = "Old" }, Sunday, ct));
    }

    [Fact]
    public void The_report_counts_per_song_and_makes_a_safe_csv()
    {
        var uses = new[]
        {
            new SongUse(1, "Amazing Grace", "John Newton", "22025", "Public domain", Sunday),
            new SongUse(1, "Amazing Grace (My Chains)", "John Newton", " 22025 ", "Public domain", Sunday.AddDays(7)),
            new SongUse(null, "=HYPERLINK(\"x\")", "Someone, \"Jr\"", string.Empty, string.Empty, Sunday),
            new SongUse(null, "=hyperlink(\"x\")", string.Empty, string.Empty, string.Empty, Sunday.AddDays(14)),
            new SongUse(2, "Be Thou My Vision", string.Empty, string.Empty, string.Empty, Sunday),
        };
        var summary = SongUsageReport.Summarise(uses);
        Assert.Equal(["=hyperlink(\"x\")", "Amazing Grace (My Chains)", "Be Thou My Vision"], summary.Select(s => s.Title));
        Assert.Equal([2, 2, 1], summary.Select(s => s.Times));
        Assert.Equal("22025", summary[1].Ccli);
        Assert.Equal(Sunday, summary[1].FirstUsed);
        Assert.Equal(Sunday.AddDays(7), summary[1].LastUsed);
        Assert.Equal(Sunday.AddDays(7).LocalDateTime, summary[1].LastUsedLocal);
        var lastDate = Sunday.AddDays(7).LocalDateTime.ToString("d", System.Globalization.CultureInfo.CurrentCulture);
        Assert.Equal($"Amazing Grace (My Chains), 22025, 2×, {lastDate}", summary[1].ToString());
        Assert.DoesNotContain(", ,", summary[2].ToString(), StringComparison.Ordinal); // no CCLI number: left out

        var csv = SongUsageReport.ToCsv(summary).Split(Environment.NewLine);
        Assert.Equal("\"Title\",\"Author\",\"CCLI song number\",\"Copyright\",\"Times used\",\"First used\",\"Last used\"", csv[0]);
        Assert.Equal("\"'=hyperlink(\"\"x\"\")\",\"\",\"\",\"\",2,2026-11-01,2026-11-15", csv[1]);
        Assert.StartsWith("\"Amazing Grace (My Chains)\",\"John Newton\",\"22025\",\"Public domain\",2,", csv[2], StringComparison.Ordinal);
        Assert.Throws<ArgumentNullException>(() => SongUsageReport.Summarise(null!));
        Assert.Throws<ArgumentNullException>(() => SongUsageReport.ToCsv(null!));
    }
}
