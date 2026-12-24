using System.Buffers.Text;
using System.Text;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Administration;
using Cantibeam.Portal.Services.Security;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace Cantibeam.Portal.Tests;

/// <summary>What the portal's administrator can do with organisations and accounts.</summary>
public sealed class AdministrationTests
{
    private static readonly Uri Base = new("https://portal.test/");
    private static readonly DateOnly Sunday = new(2026, 12, 13);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<(PortalFixture Portal, Guid Admin, PortalAdministration Administration)> StartAsync()
    {
        var portal = await AdministratorAccountTests.PortalAsync();
        var session = await AdministratorAccountTests.SetUpAsync(portal);
        portal.Mail.Sent.Clear();
        return (portal, session.Id, portal.Get<PortalAdministration>());
    }

    private static async Task<PortalException> RefusedAsync(Func<Task> action, PortalErrorKind kind)
    {
        var refused = await Assert.ThrowsAsync<PortalException>(action);
        Assert.Equal(kind, refused.Kind);
        return refused;
    }

    [Fact]
    public async Task Only_the_administrator_gets_in()
    {
        var (portal, _, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync();
        // Not a stranger, and not an owner of an organisation either.
        foreach (var id in new[] { Guid.NewGuid(), owner.Id })
        {
            await RefusedAsync(() => administration.TotalsAsync(id, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.ListOrganisationsAsync(id, null, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.GetOrganisationAsync(id, owner.OrganisationId, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.RenameOrganisationAsync(id, owner.OrganisationId, "Mine now", Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.SetBlockedAsync(id, owner.OrganisationId, true, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.RequestDeletionAsync(id, owner.OrganisationId, "St. Example", Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.RestoreOrganisationAsync(id, owner.OrganisationId, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.AuditAsync(id, owner.OrganisationId, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.SearchAccountsAsync(id, "o", Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.GetAccountAsync(id, owner.Id, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.ChangeEmailAsync(id, owner.Id, "new@example.org", Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.SendPasswordResetAsync(id, owner.Id, Base, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.RemoveTwoStepAsync(id, owner.Id, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.LiftLockoutAsync(id, owner.Id, Ct), PortalErrorKind.Forbidden);
            await RefusedAsync(() => administration.ListAddressesAsync(id, true, Ct), PortalErrorKind.Forbidden);
        }

        Assert.DoesNotContain(portal.Mail.Sent, m => m.Link?.AbsolutePath != "/account/confirm-email");
        Assert.Equal("St. Example", (await portal.Organisations.GetAsync(owner.Id, Ct)).Name);
    }

    [Fact]
    public async Task The_administrator_sees_the_organisations_and_their_members_but_not_their_content()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var olivia = await portal.RegisterAsync();
        var mark = await portal.AddMemberAsync(olivia);
        var peter = await portal.RegisterAsync("peter@example.org", "100% Grace_Church");
        await portal.Schedules.CreateAsync(olivia.Id, Sunday, "Advent", cancellationToken: Ct);
        await portal.LinkAppAsync(olivia);

        Assert.Equal(new PortalTotals(2, 3, 0, 0), await administration.TotalsAsync(admin, Ct));
        var all = await administration.ListOrganisationsAsync(admin, " ", Ct);
        Assert.Equal(2, all.Total);
        Assert.Equal(["100% Grace_Church", "St. Example"], all.Organisations.Select(o => o.Name));
        Assert.Equal([1, 2], all.Organisations.Select(o => o.Members));
        // Searching takes the text as it is: % and _ are not wildcards.
        Assert.Equal(peter.OrganisationId, Assert.Single((await administration.ListOrganisationsAsync(admin, "0% grace_", Ct)).Organisations).Id);
        Assert.Empty((await administration.ListOrganisationsAsync(admin, "0%x", Ct)).Organisations);
        Assert.Empty((await administration.ListOrganisationsAsync(admin, "Grace!Church", Ct)).Organisations);

        var organisation = await administration.GetOrganisationAsync(admin, olivia.OrganisationId, Ct);
        Assert.Equal(("St. Example", "en", 1, 0, 1), (organisation.Name, organisation.Language, organisation.Schedules, organisation.Songs, organisation.LinkedApps));
        Assert.Null(organisation.BlockedAt);
        Assert.Null(organisation.DeletionDueAt);
        // Owners first.
        Assert.Equal([(olivia.Id, true), (mark.Id, false)], organisation.Members.Select(m => (m.Id, m.IsOwner)));
        Assert.Equal("member@example.org", organisation.Members[1].Email);
        await RefusedAsync(() => administration.GetOrganisationAsync(admin, Guid.NewGuid(), Ct), PortalErrorKind.NotFound);
    }

    [Fact]
    public async Task Renaming_is_written_to_the_organisations_own_activity_log()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync();
        await RefusedAsync(() => administration.RenameOrganisationAsync(admin, owner.OrganisationId, "  ", Ct), PortalErrorKind.Invalid);
        await RefusedAsync(() => administration.RenameOrganisationAsync(admin, Guid.NewGuid(), "Nowhere", Ct), PortalErrorKind.NotFound);
        await administration.RenameOrganisationAsync(admin, owner.OrganisationId, " St. Sample ", Ct);
        // The same name again changes nothing and logs nothing.
        await administration.RenameOrganisationAsync(admin, owner.OrganisationId, "St. Sample", Ct);
        Assert.Equal("St. Sample", (await portal.Organisations.GetAsync(owner.Id, Ct)).Name);

        var entry = Assert.Single(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.OrganisationRenamed);
        Assert.Equal((AuditLog.Administrator, "St. Example > St. Sample"), (entry.ActorName, entry.Subject));
        // The owner sees the same entry, with the actor in their own language.
        Assert.Contains(entry, await portal.Get<AuditLog>().ListAsync(owner.Id, Ct));
        Assert.Equal("Portal administrator", AuditLog.ActorText(entry.ActorName));
        Assert.Equal("Cantibeam Portal", AuditLog.ActorText(string.Empty));
        Assert.Equal("Olivia Owner", AuditLog.ActorText("Olivia Owner"));
        Assert.Empty(await administration.AuditAsync(admin, Guid.NewGuid(), Ct));
    }

    [Fact]
    public async Task A_blocked_organisation_is_closed_to_its_members_apps_and_links_until_it_is_unblocked()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync();
        var other = await portal.RegisterAsync("peter@example.org", "Grace Church");
        var schedule = await portal.Schedules.CreateAsync(owner.Id, Sunday, "Advent", cancellationToken: Ct);
        var parts = (await portal.Sharing.ShareAsync(owner.Id, schedule, Ct)).Split('/');
        var (_, tokens) = await portal.LinkAppAsync(owner);
        await portal.Members.InviteAsync(owner.Id, "new@example.org", token => new Uri("https://portal.test/invite/" + token), Ct);
        var invitation = portal.Mail.LastToken();

        await administration.SetBlockedAsync(admin, owner.OrganisationId, true, Ct);
        await administration.SetBlockedAsync(admin, owner.OrganisationId, true, Ct);
        var blocked = await administration.GetOrganisationAsync(admin, owner.OrganisationId, Ct);
        Assert.Equal(portal.Clock.GetUtcNow(), blocked.BlockedAt);
        Assert.Equal(new PortalTotals(2, 2, 1, 0), await administration.TotalsAsync(admin, Ct));

        var refused = await RefusedAsync(() => portal.Schedules.ListAsync(owner.Id, null, null, Ct), PortalErrorKind.Forbidden);
        Assert.StartsWith("This organisation is blocked", refused.Message, StringComparison.Ordinal);
        Assert.Null(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        Assert.Null(await portal.Sharing.GetSharedAsync(Guid.Parse(parts[1]), parts[2], Ct));
        await Assert.ThrowsAsync<PortalException>(() => portal.Members.AcceptInvitationAsync(invitation, "Nora New", "another good password", Ct));
        // Other organisations notice nothing.
        Assert.Empty(await portal.Schedules.ListAsync(other.Id, null, null, Ct));

        await administration.SetBlockedAsync(admin, owner.OrganisationId, false, Ct);
        await administration.SetBlockedAsync(admin, owner.OrganisationId, false, Ct);
        Assert.Single(await portal.Schedules.ListAsync(owner.Id, null, null, Ct));
        Assert.NotNull(await portal.Links.AuthenticateAsync(tokens.AccessToken, Ct));
        Assert.NotNull(await portal.Sharing.GetSharedAsync(Guid.Parse(parts[1]), parts[2], Ct));
        var log = await administration.AuditAsync(admin, owner.OrganisationId, Ct);
        Assert.Single(log, e => e.Action == AuditAction.OrganisationBlocked && e.ActorName == AuditLog.Administrator);
        Assert.Single(log, e => e.Action == AuditAction.OrganisationUnblocked && e.ActorName == AuditLog.Administrator);
        await RefusedAsync(() => administration.SetBlockedAsync(admin, Guid.NewGuid(), true, Ct), PortalErrorKind.NotFound);
    }

    [Fact]
    public async Task Deleting_asks_for_the_name_and_can_be_cancelled_until_the_restore_period_is_over()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync();
        foreach (var wrong in new[] { null, string.Empty, "St. Exampl" })
        {
            var refused = await RefusedAsync(() => administration.RequestDeletionAsync(admin, owner.OrganisationId, wrong, Ct), PortalErrorKind.Invalid);
            Assert.Equal("Type the name of the organisation to delete it.", refused.Message);
        }

        await administration.RequestDeletionAsync(admin, owner.OrganisationId, " st. example ", Ct);
        var requested = portal.Clock.GetUtcNow();
        portal.Clock.Advance(TimeSpan.FromHours(1));
        // Asking again does not move the date.
        await administration.RequestDeletionAsync(admin, owner.OrganisationId, "St. Example", Ct);
        Assert.Equal(requested + Organisation.RestorePeriod, (await administration.GetOrganisationAsync(admin, owner.OrganisationId, Ct)).DeletionDueAt);
        Assert.Equal(new PortalTotals(1, 1, 0, 1), await administration.TotalsAsync(admin, Ct));
        await RefusedAsync(() => portal.Schedules.ListAsync(owner.Id, null, null, Ct), PortalErrorKind.Forbidden);

        await administration.RestoreOrganisationAsync(admin, owner.OrganisationId, Ct);
        await administration.RestoreOrganisationAsync(admin, owner.OrganisationId, Ct);
        Assert.Empty(await portal.Schedules.ListAsync(owner.Id, null, null, Ct));
        var log = await administration.AuditAsync(admin, owner.OrganisationId, Ct);
        Assert.Single(log, e => e.Action == AuditAction.DeletionRequested && e.ActorName == AuditLog.Administrator);
        Assert.Single(log, e => e.Action == AuditAction.DeletionCancelled && e.ActorName == AuditLog.Administrator);

        // Left alone, the organisation goes with everything in it once the restore period is over.
        await administration.RequestDeletionAsync(admin, owner.OrganisationId, "St. Example", Ct);
        portal.Clock.Advance(Organisation.RestorePeriod + TimeSpan.FromMinutes(1));
        await portal.Organisations.PurgeDeletedAsync(Ct);
        Assert.Equal(new PortalTotals(0, 0, 0, 0), await administration.TotalsAsync(admin, Ct));
    }

    [Fact]
    public async Task Accounts_are_found_by_name_or_address()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var olivia = await portal.RegisterAsync();
        var mark = await portal.AddMemberAsync(olivia);
        var peter = await portal.RegisterAsync("peter@example.org", "Grace Church");
        Assert.Empty(await administration.SearchAccountsAsync(admin, "  ", Ct));
        Assert.Empty(await administration.SearchAccountsAsync(admin, null, Ct));
        Assert.Equal(3, (await administration.SearchAccountsAsync(admin, "EXAMPLE.org", Ct)).Count);
        Assert.Empty(await administration.SearchAccountsAsync(admin, "_ark", Ct));
        var found = Assert.Single(await administration.SearchAccountsAsync(admin, "mark m", Ct));
        Assert.Equal(new AdminAccountRow(mark.Id, "Mark Member", "member@example.org", false, olivia.OrganisationId, "St. Example"), found);
        Assert.Equal("Grace Church", Assert.Single(await administration.SearchAccountsAsync(admin, "peter@", Ct)).OrganisationName);

        var account = await administration.GetAccountAsync(admin, peter.Id, Ct);
        Assert.Equal(("Olivia Owner", "peter@example.org", true, true, false), (account.DisplayName, account.Email, account.EmailConfirmed, account.IsOwner, account.TwoStep));
        Assert.Null(account.LockedUntil);
        Assert.Equal((peter.OrganisationId, "Grace Church"), (account.OrganisationId, account.OrganisationName));
        await RefusedAsync(() => administration.GetAccountAsync(admin, Guid.NewGuid(), Ct), PortalErrorKind.NotFound);
    }

    [Fact]
    public async Task A_new_address_signs_the_person_out_and_tells_the_old_address()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync(language: "nl", confirm: false);
        var member = await portal.AddMemberAsync(owner);
        var users = portal.Get<UserManager<PortalUser>>();
        var stamp = (await users.FindByIdAsync(owner.Id.ToString()))!.SecurityStamp;
        portal.Mail.Sent.Clear();

        await RefusedAsync(() => administration.ChangeEmailAsync(admin, owner.Id, "not an address", Ct), PortalErrorKind.Invalid);
        await RefusedAsync(() => administration.ChangeEmailAsync(admin, owner.Id, "MEMBER@example.org", Ct), PortalErrorKind.Conflict);
        await RefusedAsync(() => administration.ChangeEmailAsync(admin, Guid.NewGuid(), "new@example.org", Ct), PortalErrorKind.NotFound);
        // The same address in other capitals is no change.
        await administration.ChangeEmailAsync(admin, owner.Id, "Owner@Example.org", Ct);
        Assert.Empty(portal.Mail.Sent);

        await administration.ChangeEmailAsync(admin, owner.Id, " Olivia@New.example ", Ct);
        var account = await administration.GetAccountAsync(admin, owner.Id, Ct);
        Assert.Equal(("Olivia@New.example", true), (account.Email, account.EmailConfirmed));
        // Identity finds the account by the new address and no longer by the old one.
        var changed = await users.FindByEmailAsync("olivia@new.example");
        Assert.Equal(owner.Id, changed!.Id);
        Assert.Equal(owner.Id, (await users.FindByNameAsync("olivia@new.example"))!.Id);
        Assert.Null(await users.FindByEmailAsync("owner@example.org"));
        Assert.True(await users.CheckPasswordAsync(changed, "correct horse battery"));
        await using (var db = portal.Portal.Unscoped())
        {
            Assert.NotEqual(stamp, (await db.Users.AsNoTracking().SingleAsync(u => u.Id == owner.Id, Ct)).SecurityStamp);
        }

        var mail = Assert.Single(portal.Mail.Sent);
        Assert.Equal("owner@example.org", mail.To);
        Assert.Equal(PortalText.T("nl", "The e-mail address of your Cantibeam Portal account was changed"), mail.Subject);
        Assert.Contains("Olivia@New.example", mail.Text, StringComparison.Ordinal);
        Assert.Null(mail.Link);
        var entry = Assert.Single(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.EmailChangedByAdministrator);
        Assert.Equal((AuditLog.Administrator, "owner@example.org > Olivia@New.example"), (entry.ActorName, entry.Subject));

        // A mail server that is down does not undo the change.
        portal.Mail.Failure = new System.Net.Sockets.SocketException();
        await administration.ChangeEmailAsync(admin, member.Id, "mark@new.example", Ct);
        Assert.Equal("mark@new.example", (await administration.GetAccountAsync(admin, member.Id, Ct)).Email);
    }

    [Fact]
    public async Task The_person_chooses_the_new_password_through_a_mailed_link()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync(language: "de");
        portal.Mail.Sent.Clear();
        await RefusedAsync(() => administration.SendPasswordResetAsync(admin, Guid.NewGuid(), Base, Ct), PortalErrorKind.NotFound);
        Assert.True(await administration.SendPasswordResetAsync(admin, owner.Id, Base, Ct));
        var mail = Assert.Single(portal.Mail.Sent);
        Assert.Equal("owner@example.org", mail.To);
        Assert.Equal(PortalText.T("de", "Choose a new password for Cantibeam Portal"), mail.Subject);
        Assert.Equal("/account/reset-password", mail.Link!.AbsolutePath);
        Assert.Contains("email=owner%40example.org", mail.Link.Query, StringComparison.Ordinal);

        // The code in the link is the one the reset page takes.
        var users = portal.Get<UserManager<PortalUser>>();
        var code = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(mail.Link.Query.Split("code=")[1]));
        var user = await users.FindByIdAsync(owner.Id.ToString());
        Assert.True((await users.ResetPasswordAsync(user!, code, "a brand new password")).Succeeded);
        Assert.Single(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.PasswordResetSentByAdministrator && e.Subject == "owner@example.org");

        // When the mail cannot be sent, the administrator hears so and nothing is logged.
        portal.Mail.Failure = new System.Net.Sockets.SocketException();
        Assert.False(await administration.SendPasswordResetAsync(admin, owner.Id, Base, Ct));
        Assert.Single(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.PasswordResetSentByAdministrator);
    }

    [Fact]
    public async Task Two_step_verification_is_taken_off_with_its_key_and_recovery_codes()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync();
        var users = portal.Get<UserManager<PortalUser>>();
        var user = (await users.FindByIdAsync(owner.Id.ToString()))!;
        portal.Mail.Sent.Clear();
        // Off already: nothing happens.
        await administration.RemoveTwoStepAsync(admin, owner.Id, Ct);
        Assert.Empty(portal.Mail.Sent);

        await users.ResetAuthenticatorKeyAsync(user);
        await users.SetTwoFactorEnabledAsync(user, true);
        await users.GenerateNewTwoFactorRecoveryCodesAsync(user, 10);
        var stamp = user.SecurityStamp;
        Assert.True((await administration.GetAccountAsync(admin, owner.Id, Ct)).TwoStep);

        await administration.RemoveTwoStepAsync(admin, owner.Id, Ct);
        Assert.False((await administration.GetAccountAsync(admin, owner.Id, Ct)).TwoStep);
        await using (var db = portal.Portal.Unscoped())
        {
            Assert.Empty(await db.UserTokens.Where(t => t.UserId == owner.Id).ToListAsync(Ct));
            var stored = await db.Users.SingleAsync(u => u.Id == owner.Id, Ct);
            Assert.False(stored.TwoFactorEnabled);
            Assert.NotEqual(stamp, stored.SecurityStamp);
        }

        var mail = Assert.Single(portal.Mail.Sent);
        Assert.Equal(("owner@example.org", "Two-step verification of your Cantibeam Portal account was turned off"), (mail.To, mail.Subject));
        Assert.Single(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.TwoStepRemovedByAdministrator && e.Subject == "owner@example.org");
        await RefusedAsync(() => administration.RemoveTwoStepAsync(admin, Guid.NewGuid(), Ct), PortalErrorKind.NotFound);
    }

    [Fact]
    public async Task A_locked_out_person_is_let_in_again()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var owner = await portal.RegisterAsync();
        // Not locked: nothing to do, nothing logged.
        await administration.LiftLockoutAsync(admin, owner.Id, Ct);
        Assert.DoesNotContain(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.LockoutLifted);

        var until = portal.Clock.GetUtcNow() + TimeSpan.FromMinutes(15);
        await using (var db = portal.Portal.Unscoped())
        {
            await db.Users.Where(u => u.Id == owner.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, until).SetProperty(u => u.AccessFailedCount, 2), Ct);
        }

        Assert.Equal(until, (await administration.GetAccountAsync(admin, owner.Id, Ct)).LockedUntil);
        await administration.LiftLockoutAsync(admin, owner.Id, Ct);
        Assert.Null((await administration.GetAccountAsync(admin, owner.Id, Ct)).LockedUntil);
        await using (var db = portal.Portal.Unscoped())
        {
            Assert.Equal(0, (await db.Users.SingleAsync(u => u.Id == owner.Id, Ct)).AccessFailedCount);
        }

        Assert.Single(await administration.AuditAsync(admin, owner.OrganisationId, Ct), e => e.Action == AuditAction.LockoutLifted);
        // A lock-out that has run out is not shown as one.
        await using (var db = portal.Portal.Unscoped())
        {
            await db.Users.Where(u => u.Id == owner.Id).ExecuteUpdateAsync(s => s.SetProperty(u => u.LockoutEnd, portal.Clock.GetUtcNow() - TimeSpan.FromMinutes(1)), Ct);
        }

        Assert.Null((await administration.GetAccountAsync(admin, owner.Id, Ct)).LockedUntil);
        await RefusedAsync(() => administration.LiftLockoutAsync(admin, Guid.NewGuid(), Ct), PortalErrorKind.NotFound);
    }

    [Fact]
    public async Task The_address_list_holds_confirmed_addresses_of_living_organisations()
    {
        var (portal, admin, administration) = await StartAsync();
        await using var fixture = portal;
        var olivia = await portal.RegisterAsync("olivia@example.org");
        await portal.AddMemberAsync(olivia, "mark@example.org");
        await portal.RegisterAsync("unconfirmed@example.org", "Hope Church", confirm: false);
        var leaving = await portal.RegisterAsync("leaving@example.org", "Closing Church");
        var blocked = await portal.RegisterAsync("blocked@example.org", "Blocked Church");
        await administration.RequestDeletionAsync(admin, leaving.OrganisationId, "Closing Church", Ct);
        await administration.SetBlockedAsync(admin, blocked.OrganisationId, true, Ct);

        // A blocked organisation still gets the portal's news; one that is leaving does not.
        Assert.Equal(["blocked@example.org", "olivia@example.org"], await administration.ListAddressesAsync(admin, ownersOnly: true, Ct));
        Assert.Equal(["blocked@example.org", "mark@example.org", "olivia@example.org"], await administration.ListAddressesAsync(admin, ownersOnly: false, Ct));
    }

    [Fact]
    public async Task Every_new_activity_has_a_description()
    {
        foreach (var action in Enum.GetValues<AuditAction>())
        {
            Assert.NotEqual(action.ToString(), AuditLog.Describe(action));
        }

        await Task.CompletedTask;
    }
}
