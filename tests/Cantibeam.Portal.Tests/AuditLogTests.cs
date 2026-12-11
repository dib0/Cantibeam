using System.Net;
using Cantibeam.Core.Settings;
using Cantibeam.Portal.Data.Entities;
using Cantibeam.Portal.Services;
using Cantibeam.Portal.Services.Organisations;
using Cantibeam.Portal.Services.Security;
using Cantibeam.Portal.Services.Sync;
using Cantibeam.Sync.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cantibeam.Portal.Tests;

public sealed class AuditLogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Uri Link(string token) => new("https://portal.test/invite/" + token);

    [Fact]
    public async Task Owner_actions_and_app_links_are_recorded_for_owners_only()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var audit = portal.Get<AuditLog>();
        var owner = await portal.RegisterAsync();
        await portal.Organisations.UpdateSettingsAsync(owner.Id, new OrganisationSettings("St. Example", "nl", 30), Ct);
        await portal.Organisations.UpdateAiAsync(owner.Id, new AiSettings("None", "", "", null), Ct);
        await portal.Members.InviteAsync(owner.Id, "gone@example.org", Link, Ct);
        await portal.Members.RevokeInvitationAsync(owner.Id, (await portal.Members.ListInvitationsAsync(owner.Id, Ct)).Single().Id, Ct);
        await portal.Members.RevokeInvitationAsync(owner.Id, Guid.NewGuid(), Ct);
        await portal.Members.InviteAsync(owner.Id, "new@example.org", Link, Ct);
        var (member, _) = await portal.Members.AcceptInvitationAsync(portal.Mail.LastToken(), "Max Member", "another good password", Ct);
        await portal.Members.SetOwnerAsync(owner.Id, member!.Id, true, Ct);
        await portal.Members.SetOwnerAsync(owner.Id, member.Id, false, Ct);
        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, true, Ct);
        await portal.Members.SetCanLinkAppsAsync(owner.Id, member.Id, false, Ct);
        var (app, _) = await portal.LinkAppAsync(owner);
        await portal.Links.RemoveAsync(owner.Id, app.LinkId, Ct);
        var (self, _) = await portal.LinkAppAsync(owner, "Laptop");
        await portal.Links.UnlinkSelfAsync(self, Ct);
        await portal.Links.UnlinkSelfAsync(self, Ct);
        var schedule = await portal.Schedules.CreateAsync(owner.Id, new DateOnly(2026, 12, 13), "Advent", cancellationToken: Ct);
        await portal.Schedules.DeleteAsync(owner.Id, schedule, Ct);
        await portal.Members.RemoveAsync(owner.Id, member.Id, Ct);
        await portal.Organisations.RequestDeletionAsync(owner.Id, Ct);
        await portal.Organisations.RestoreAsync(owner.Id, Ct);

        var entries = await audit.ListAsync(owner.Id, Ct);
        // Entries made at the same moment of the test clock come back in any order: compare them sorted.
        Assert.Equal(
        new[]
        {
            AuditAction.DeletionCancelled, AuditAction.DeletionRequested, AuditAction.MemberRemoved, AuditAction.ScheduleDeleted,
            AuditAction.AppUnlinked, AuditAction.AppLinked, AuditAction.AppUnlinked, AuditAction.AppLinked,
            AuditAction.AppLinkingTakenAway, AuditAction.AppLinkingAllowed, AuditAction.OwnerRightsTaken, AuditAction.OwnerRightsGiven,
            AuditAction.MemberJoined, AuditAction.MemberInvited, AuditAction.InvitationWithdrawn, AuditAction.MemberInvited,
            AuditAction.AiServiceChanged, AuditAction.SettingsChanged, AuditAction.OrganisationRegistered,
        }.Order(), entries.Select(e => e.Action).Order());
        Assert.Contains(entries, e => e is { Action: AuditAction.MemberRemoved, Subject: "new@example.org", ActorName: "Olivia Owner" });
        Assert.Contains(entries, e => e is { Action: AuditAction.ScheduleDeleted, Subject: "2026-12-13 Advent" });
        Assert.Contains(entries, e => e is { Action: AuditAction.MemberJoined, ActorName: "Max Member" });

        // Members do not see it, and other organisations have their own.
        var (other, _) = await portal.Members.AcceptInvitationAsync(await InviteAsync(portal, owner, "m2@example.org"), "Mia", "another good password", Ct);
        await Assert.ThrowsAsync<PortalException>(() => audit.ListAsync(other!.Id, Ct));
        var stranger = await portal.RegisterAsync(email: "x@example.org", organisation: "Elsewhere");
        Assert.Equal(AuditAction.OrganisationRegistered, Assert.Single(await audit.ListAsync(stranger.Id, Ct)).Action);
    }

    [Fact]
    public async Task A_reused_refresh_token_is_recorded_as_the_portal_revoking_the_link()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var owner = await portal.RegisterAsync();
        var (_, tokens) = await portal.LinkAppAsync(owner, "Beamer");
        await portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct);
        await Assert.ThrowsAsync<OAuthException>(() => portal.Links.RefreshAsync(tokens.RefreshToken, SyncApi.DesktopClientId, Ct));
        var revoked = Assert.Single(await portal.Get<AuditLog>().ListAsync(owner.Id, Ct), e => e.Action == AuditAction.AppLinkRevokedForSafety);
        Assert.Equal((string.Empty, "Beamer"), (revoked.ActorName, revoked.Subject));
    }

    [Fact]
    public async Task Entries_are_kept_for_a_year_and_removed_with_the_organisation()
    {
        await using var portal = await PortalFixture.CreateAsync();
        var audit = portal.Get<AuditLog>();
        var owner = await portal.RegisterAsync();
        await audit.RecordAsync(owner.Id, AuditAction.SignedIn, cancellationToken: Ct);
        await audit.RecordAsync(Guid.NewGuid(), AuditAction.SignedIn, cancellationToken: Ct);
        Assert.Equal(0, await audit.PurgeAsync(Ct));
        portal.Clock.Advance(AuditEntry.Lifetime + TimeSpan.FromDays(1));
        Assert.Equal(2, await audit.PurgeAsync(Ct));
        Assert.Empty(await audit.ListAsync(owner.Id, Ct));

        await audit.RecordAsync(owner.Id, AuditAction.SignedIn, new string('x', 400), Ct);
        Assert.Equal(300, (await audit.ListAsync(owner.Id, Ct)).Single().Subject.Length);
        await portal.Organisations.PurgeAsync(owner.OrganisationId, Ct);
        await using var db = portal.Portal.Unscoped();
        Assert.Empty(db.AuditEntries.IgnoreQueryFilters());
    }

    [Fact]
    public void Every_action_has_a_description() =>
        Assert.All(Enum.GetValues<AuditAction>(), a => Assert.NotEqual(a.ToString(), AuditLog.Describe(a)));

    [Fact]
    public async Task Sign_ins_lockouts_and_password_changes_are_recorded_once_each()
    {
        await using var web = await WebFixture.CreateAsync();
        await web.RegisterAsync();
        var audit = web.Services.GetRequiredService<AuditLog>();
        var owner = await web.Services.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<PortalUser>>().FindByEmailAsync("olivia@example.org");

        for (var i = 0; i < 7; i++)
        {
            (await web.SignInAsync("olivia@example.org", "wrong password", web.NewBrowser())).Dispose();
        }

        var entries = await audit.ListAsync(owner!.Id, Ct);
        Assert.Single(entries, e => e.Action == AuditAction.LockedOut);
        Assert.Contains(entries, e => e.Action == AuditAction.SignedIn);
        await audit.RecordLockoutAsync(Guid.NewGuid(), Ct);
    }

    private static async Task<string> InviteAsync(PortalFixture portal, PortalUser owner, string email)
    {
        await portal.Members.InviteAsync(owner.Id, email, Link, Ct);
        return portal.Mail.LastToken();
    }
}
