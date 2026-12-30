using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Organisations;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

public sealed class OrganisationTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Registering_makes_an_organisation_with_its_owner()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync(language: "nl");
        Assert.True(owner.IsOwner);
        var organisation = await portal.Organisations.GetAsync(owner.Id, Ct);
        Assert.Equal("St. Example", organisation.Name);
        Assert.Equal("nl", organisation.Language);
        Assert.Equal(Organisation.DefaultRetentionDays, organisation.RetentionDays);
        Assert.False(organisation.HasAiKey);
        Assert.Null(organisation.DeletionDueAt);
    }

    [Fact]
    public async Task A_refused_registration_leaves_no_organisation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var (user, errors) = await portal.Organisations.RegisterAsync("a@example.org", "A", "short", "Org", "en", Ct);
        Assert.Null(user);
        Assert.NotEmpty(errors);
        await using var db = portal.Portal.Unscoped();
        Assert.Equal(0, await db.Organisations.CountAsync(Ct));

        await portal.RegisterAsync("a@example.org");
        (user, errors) = await portal.Organisations.RegisterAsync("a@example.org", "B", "correct horse battery", "Other", "en", Ct);
        Assert.Null(user);
        Assert.NotEmpty(errors);
    }

    [Theory]
    [InlineData("", "Name")]
    [InlineData("Org", "")]
    public async Task Registration_needs_names(string organisation, string name)
    {
        await using var portal = await PortalFixture.CreateAsync();
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.RegisterAsync("a@example.org", name, "correct horse battery", organisation, "en", Ct));
    }

    [Fact]
    public async Task Registration_can_be_closed()
    {
        await using var portal = await PortalFixture.CreateAsync(s => s["Portal:RegistrationEnabled"] = "false");
        Assert.False(portal.Organisations.RegistrationEnabled);
        var error = await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.RegisterAsync("a@example.org", "A", "correct horse battery", "Org", "en", Ct));
        Assert.Equal(PortalErrorKind.Forbidden, error.Kind);
    }

    [Fact]
    public async Task Owners_change_settings_and_members_cannot()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        await portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("New name", "de", 30), Ct);
        var organisation = await portal.Organisations.GetAsync(member.Id, Ct);
        Assert.Equal(("New name", "de", 30), (organisation.Name, organisation.Language, organisation.RetentionDays));

        // The organisation's own words for the check of capitals: kept one per line, and left alone when not given.
        Assert.Equal(string.Empty, organisation.OwnWords);
        await portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("New name", "de", 30, " Vader \r\n\r\nhallelujah = halleluja"), Ct);
        await portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("New name", "de", 30), Ct);
        Assert.Equal("Vader\nhallelujah = halleluja", (await portal.Organisations.GetAsync(member.Id, Ct)).OwnWords);
        Assert.Equal(("Vader\nhallelujah = halleluja", "de"), await portal.Songs.OwnWordsAsync(member.Id, Ct));
        var tooLong = await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("New name", "de", 30, new string('x', 4001)), Ct));
        Assert.Equal(PortalErrorKind.Invalid, tooLong.Kind);

        var forbidden = await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateSettingsAsync(member.Id, new OrganisationSettings("X", "en", 14), Ct));
        Assert.Equal(PortalErrorKind.Forbidden, forbidden.Kind);
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("X", "xx", 14), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("X", "en", 0), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings(new string('x', 201), "en", 14), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.GetAsync(Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task The_ai_key_is_stored_encrypted_and_kept_unless_replaced()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        Assert.Null(await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct));

        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("OpenAI", "gpt-5", string.Empty, "sk-secret"), Ct);
        await using (var db = portal.Portal.Unscoped())
        {
            var stored = await db.Organisations.SingleAsync(Ct);
            Assert.DoesNotContain("sk-secret", System.Text.Encoding.UTF8.GetString(stored.AiApiKeyProtected), StringComparison.Ordinal);
        }

        var config = await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct);
        Assert.Equal("sk-secret", config!.ApiKey);
        Assert.Equal("gpt-5", config.Model);

        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("OpenAI", "gpt-5-mini", string.Empty, null), Ct);
        Assert.Equal("sk-secret", (await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct))!.ApiKey);
        Assert.True((await portal.Organisations.GetAsync(owner.Id, Ct)).HasAiKey);

        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("OpenAI", string.Empty, string.Empty, string.Empty), Ct);
        Assert.Null(await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct));

        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", "llama", "https://ai.example.org/v1/", null), Ct);
        var custom = await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct);
        Assert.Equal(new Uri("https://ai.example.org/v1/"), custom!.BaseUrl);
        Assert.Null(custom.ApiKey);

        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings(string.Empty, string.Empty, string.Empty, "ignored"), Ct);
        Assert.Null(await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct));
        Assert.Null(await portal.Organisations.GetAiConfigAsync(Guid.NewGuid(), Ct));

        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Skynet", string.Empty, string.Empty, null), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Custom", string.Empty, "ftp://x", null), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("OpenAI", new string('m', 101), string.Empty, null), Ct));
    }

    [Fact]
    public async Task A_deleted_organisation_can_be_restored_within_14_days_and_is_purged_after()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        var other = await portal.RegisterAsync("other@example.org", "Other church");
        await portal.Organisations.RequestDeletionAsync(owner.Id, Ct);

        // Members lose access at once; the owner still sees the organisation, to restore it.
        var blocked = await Assert.ThrowsAsync<PortalException>(() => portal.Schedules.ListAsync(member.Id, null, null, Ct));
        Assert.Equal("This organisation is being deleted.", blocked.Message);
        Assert.NotNull((await portal.Organisations.GetAsync(owner.Id, Ct)).DeletionDueAt);
        await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.RestoreAsync(member.Id, Ct));

        await portal.Organisations.RestoreAsync(owner.Id, Ct);
        Assert.Empty(await portal.Schedules.ListAsync(member.Id, null, null, Ct));

        var advent = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        await portal.Schedules.SaveTemplateAsync(owner.Id, advent, "Advent", Ct);
        await portal.Organisations.RequestDeletionAsync(owner.Id, Ct);
        portal.Clock.Advance(TimeSpan.FromDays(13));
        Assert.Equal(0, await portal.Organisations.PurgeDeletedAsync(Ct));
        portal.Clock.Advance(TimeSpan.FromDays(1));
        Assert.Equal(1, await portal.Organisations.PurgeDeletedAsync(Ct));

        await using var db = portal.Portal.Unscoped();
        Assert.Equal(1, await db.Organisations.CountAsync(Ct));
        Assert.Equal(other.Id, (await db.Users.SingleAsync(Ct)).Id);
        Assert.Equal(0, await db.Schedules.IgnoreQueryFilters().CountAsync(Ct));
        Assert.Equal(0, await db.ScheduleTemplates.IgnoreQueryFilters().CountAsync(Ct));
        Assert.False(Directory.Exists(Path.Combine(portal.DataDirectory, "organisations", owner.OrganisationId.ToString("N"))));
    }

    [Fact]
    public async Task Members_list_owners_first_and_hide_other_organisations()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.AddMemberAsync(owner, "anna@example.org", "Anna");
        await portal.RegisterAsync("other@example.org", "Other church");
        var members = await portal.Members.ListAsync(owner.Id, Ct);
        Assert.Equal(["Olivia Owner", "Anna"], members.Select(m => m.DisplayName));
        Assert.True(members[0].IsOwner);
    }
}
