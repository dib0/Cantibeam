using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Hosting;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Security;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

public sealed class MemberTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Invitations_are_mailed_once_valid_for_a_week_and_replaced_by_a_new_one()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync(language: "nl");
        await portal.Members.InviteAsync(owner.Id, "new@example.org", t => new Uri("https://portal.test/invite/" + t), Ct);
        var mail = Assert.Single(portal.Mail.Sent);
        Assert.Equal("new@example.org", mail.To);
        // The mail is in the organisation's language once the texts are translated; the subject names the organisation.
        Assert.Contains("St. Example", mail.Subject, StringComparison.Ordinal);
        var first = portal.Mail.LastToken();
        var info = await portal.Members.GetInvitationAsync(first, Ct);
        Assert.Equal(("St. Example", "new@example.org", "nl"), (info!.OrganisationName, info.Email, info.Language));
        Assert.Single(await portal.Members.ListInvitationsAsync(owner.Id, Ct));

        await portal.Members.InviteAsync(owner.Id, "new@example.org", t => new Uri("https://portal.test/invite/" + t), Ct);
        Assert.Null(await portal.Members.GetInvitationAsync(first, Ct));
        var second = portal.Mail.LastToken();
        portal.Clock.Advance(TimeSpan.FromDays(8));
        Assert.Null(await portal.Members.GetInvitationAsync(second, Ct));
        Assert.Empty(await portal.Members.ListInvitationsAsync(owner.Id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.AcceptInvitationAsync(second, "Late", "another good password", Ct));
        Assert.Null(await portal.Members.GetInvitationAsync(string.Empty, Ct));
        Assert.Null(await portal.Members.GetInvitationAsync(new string('x', 101), Ct));
    }

    [Fact]
    public async Task A_failed_invitation_mail_is_reported_and_the_invitation_can_be_sent_again()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        portal.Mail.Failure = new System.Net.Sockets.SocketException();
        var error = await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, "new@example.org", t => new Uri("https://portal.test/invite/" + t), Ct));
        Assert.Contains("could not be sent", error.Message, StringComparison.Ordinal);
        Assert.Single(await portal.Members.ListInvitationsAsync(owner.Id, Ct));

        portal.Mail.Failure = null;
        await portal.Members.InviteAsync(owner.Id, "new@example.org", t => new Uri("https://portal.test/invite/" + t), Ct);
        Assert.Single(portal.Mail.Sent);
        Assert.Single(await portal.Members.ListInvitationsAsync(owner.Id, Ct));
    }

    [Fact]
    public async Task The_health_check_tests_the_database_and_the_data_directory()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var context = new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckContext();
        var keys = portal.Get<KeyRing>();
        var healthy = new PortalHealthCheck(portal.Portal, Microsoft.Extensions.Options.Options.Create(new PortalOptions { DataDirectory = portal.DataDirectory }), keys);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, (await healthy.CheckHealthAsync(context, Ct)).Status);
        Assert.Empty(Directory.EnumerateFiles(portal.DataDirectory, ".health-*"));
        await portal.RegisterAsync();
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Healthy, (await healthy.CheckHealthAsync(context, Ct)).Status);

        var missing = new PortalHealthCheck(portal.Portal, Microsoft.Extensions.Options.Options.Create(new PortalOptions { DataDirectory = Path.Combine(portal.DataDirectory, "does", "not", "exist") }), keys);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy, (await missing.CheckHealthAsync(context, Ct)).Status);

        var otherKey = new PortalHealthCheck(portal.Portal, Microsoft.Extensions.Options.Options.Create(new PortalOptions { DataDirectory = portal.DataDirectory }), new KeyRing(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)));
        var result = await otherKey.CheckHealthAsync(context, Ct);
        Assert.Equal(Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy, result.Status);
        Assert.Equal("The master key does not open the stored data.", result.Description);
    }

    [Fact]
    public async Task A_changed_master_key_gives_a_clear_error_instead_of_a_crash()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Claude", "model", "", "sk-test"), Ct);
        Assert.NotNull(await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct));

        // As if the portal started with another master key than the one the data was saved with.
        await using (var db = portal.Portal.Unscoped())
        {
            var organisation = await db.Organisations.SingleAsync(o => o.Id == owner.OrganisationId, Ct);
            organisation.WrappedDataKey = new KeyRing(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32)).NewWrappedDataKey();
            await db.SaveChangesAsync(Ct);
        }

        // Pages that only ask whether AI is set up keep working; changing the key says what is wrong.
        Assert.Null(await portal.Organisations.GetAiConfigAsync(owner.OrganisationId, Ct));
        var error = await Assert.ThrowsAsync<PortalException>(() => portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("Claude", "model", "", "sk-new"), Ct));
        Assert.Equal(PortalErrorKind.Unavailable, error.Kind);
        Assert.StartsWith("The organisation's protected data cannot be opened", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Inviting_or_registering_a_taken_address_does_not_tell_where_it_is_used()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var other = await portal.RegisterAsync(email: "elsewhere@example.org", organisation: "Other church");
        var mine = await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, owner.Email!, t => new Uri("https://p/" + t), Ct));
        Assert.Equal("{0} is already a member of your organisation.", mine.Message);
        var elsewhere = await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, other.Email!, t => new Uri("https://p/" + t), Ct));
        Assert.Equal(OrganisationService.SomethingWentWrong, elsewhere.Message);

        var (user, errors) = await portal.Organisations.RegisterAsync(other.Email!, "Someone", "a good long password", "Third church", "en", Ct);
        Assert.Null(user);
        Assert.Equal([OrganisationService.SomethingWentWrong], errors);
    }

    [Fact]
    public async Task Accepting_creates_a_member_with_their_own_password_once()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Members.InviteAsync(owner.Id, "new@example.org", t => new Uri("https://portal.test/invite/" + t), Ct);
        var token = portal.Mail.LastToken();
        var (refused, errors) = await portal.Members.AcceptInvitationAsync(token, "New", "short", Ct);
        Assert.Null(refused);
        Assert.NotEmpty(errors);
        var (user, _) = await portal.Members.AcceptInvitationAsync(token, "New", "another good password", Ct);
        Assert.False(user!.IsOwner);
        Assert.True(user.EmailConfirmed);
        Assert.Equal(owner.OrganisationId, user.OrganisationId);
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.AcceptInvitationAsync(token, "Again", "another good password", Ct));
    }

    [Fact]
    public async Task Only_owners_invite_and_addresses_with_an_account_are_refused()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(member.Id, "x@example.org", t => new Uri("https://p/" + t), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.ListInvitationsAsync(member.Id, Ct));
        var taken = await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, member.Email!, t => new Uri("https://p/" + t), Ct));
        Assert.Equal(PortalErrorKind.Invalid, taken.Kind);
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, "not an address", t => new Uri("https://p/" + t), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.InviteAsync(owner.Id, "a@b.c <x@y.z>", t => new Uri("https://p/" + t), Ct));
    }

    [Fact]
    public async Task Invitations_can_be_withdrawn()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        await portal.Members.InviteAsync(owner.Id, "new@example.org", t => new Uri("https://p/" + t), Ct);
        var invitation = Assert.Single(await portal.Members.ListInvitationsAsync(owner.Id, Ct));
        await portal.Members.RevokeInvitationAsync(owner.Id, invitation.Id, Ct);
        Assert.Null(await portal.Members.GetInvitationAsync(portal.Mail.LastToken(), Ct));
    }

    [Fact]
    public async Task Ownership_can_be_shared_and_handed_over_but_never_left_empty()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.SetOwnerAsync(owner.Id, owner.Id, false, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.SetOwnerAsync(member.Id, member.Id, true, Ct));

        await portal.Members.SetOwnerAsync(owner.Id, member.Id, true, Ct);
        await portal.Members.SetOwnerAsync(member.Id, owner.Id, false, Ct);
        var members = await portal.Members.ListAsync(member.Id, Ct);
        Assert.True(members.Single(m => m.Id == member.Id).IsOwner);
        Assert.False(members.Single(m => m.Id == owner.Id).IsOwner);
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.SetOwnerAsync(member.Id, Guid.NewGuid(), true, Ct));
    }

    [Fact]
    public async Task Removing_a_member_deletes_the_account_links_and_notes_at_once()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, true, Ct);
        await portal.LinkAppAsync(member);
        await portal.Notes.SendAsync(owner.Id, member.Id, "Hello", null, cancellationToken: Ct);
        var schedule = await portal.Schedules.CreateAsync(member.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        await portal.Schedules.AcquireLockAsync(member.Id, schedule, Ct);

        await portal.Members.RemoveAsync(owner.Id, member.Id, Ct);
        await using var db = portal.Portal.For(owner.OrganisationId);
        Assert.False(await db.Users.AnyAsync(u => u.Id == member.Id, Ct));
        Assert.Equal(0, await db.AppLinks.CountAsync(Ct));
        Assert.Equal(0, await db.Notes.CountAsync(Ct));
        Assert.True((await portal.Schedules.AcquireLockAsync(owner.Id, schedule, Ct)).Acquired);
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.RemoveAsync(owner.Id, owner.Id, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.ListAsync(member.Id, Ct));
    }

    [Fact]
    public async Task Stopping_app_linking_removes_the_members_links()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var member = await portal.AddMemberAsync(owner);
        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, true, Ct);
        var (_, tokens) = await portal.LinkAppAsync(member);
        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, false, Ct);
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.SetCanLinkAppsAsync(member.Id, member.Id, true, Ct));
    }

    [Fact]
    public async Task Members_choose_their_own_language_or_follow_the_organisation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync(language: "fr");
        var member = await portal.AddMemberAsync(owner);
        Assert.Equal("fr", await portal.Members.LanguageOfAsync(member.Id, Ct));
        await portal.Members.UpdateProfileAsync(member.Id, "Mark", "es", cancellationToken: Ct);
        var profile = await portal.Members.GetProfileAsync(member.Id, Ct);
        Assert.Equal(("Mark", "es", "es", "St. Example"), (profile.DisplayName, profile.Language, profile.EffectiveLanguage, profile.OrganisationName));
        Assert.False(profile.MayLinkApps);
        Assert.Equal("es", await portal.Members.LanguageOfAsync(member.Id, Ct));
        await portal.Members.UpdateProfileAsync(member.Id, "Mark", null, cancellationToken: Ct);
        Assert.Equal("fr", await portal.Members.LanguageOfAsync(member.Id, Ct));
        Assert.Null(await portal.Members.LanguageOfAsync(Guid.NewGuid(), Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.UpdateProfileAsync(member.Id, "Mark", "xx", cancellationToken: Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.UpdateProfileAsync(member.Id, " ", null, cancellationToken: Ct));
    }
}
