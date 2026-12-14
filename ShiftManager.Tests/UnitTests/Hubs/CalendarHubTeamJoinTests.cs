using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Hubs;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Hubs;

/// <summary>
/// FX-2 round 3 (Team realtime): <c>team-{companyId}</c> is the group of the Team page (<c>/Calendar/Team</c>), which had no realtime channel.
/// A join is authorized by the Team page's own desk rule, evaluated server-side for the caller of THIS connection through the one
/// <see cref="ICalendarScopeResolver"/> (the Overview scope: the ACTIVE desk - switcher-aware, membership-validated - or a desk in
/// <c>GetShiftVisibleCompanyIdsAsync</c>, both inside the active desk's Project), with the Team projection's read-only state ALLOWED
/// (that is what Team shows) - unlike <c>overview-{c}</c>, which stays the active desk only. Switch OFF: refused (the Team page has no
/// live channel then). Real SQLite world, real tenant resolver, grants and scope resolver.
/// </summary>
public sealed class CalendarHubTeamJoinTests : IAsyncLifetime
{
    private W _world = null!;

    public async Task InitializeAsync()
    {
        _world = W.Create();
        await _world.SeedPersonasAsync();
        _world.AddMembership(W.PMil, W.Desk2);
    }

    public Task DisposeAsync()
    {
        _world.Dispose();
        return Task.CompletedTask;
    }

    private async Task<bool> JoinAsync(int userId, string group, bool switchOn, int? switchedDesk = null, int? forgedCookieDesk = null)
    {
        using var caller = _world.As(userId, switchedDesk);
        // A FORGED switcher cookie: the request names a desk the caller's MemberCompanyIds claim does not list.
        if (forgedCookieDesk is int forged)
            caller.Http.Request.Headers["Cookie"] = string.Create(CultureInfo.InvariantCulture, $"member_selected_company={forged}");
        var feature = new Mock<IAnnotationFeature>();
        feature.Setup(f => f.IsEnabledAsync()).ReturnsAsync(switchOn);
        var rateLimiter = new Mock<IRateLimitingService>();
        rateLimiter.Setup(r => r.IsAllowed(It.IsAny<string>(), It.IsAny<int>(), It.IsAny<int>())).Returns(true);
        var context = new Mock<HubCallerContext>();
        context.SetupGet(c => c.User).Returns(caller.Http.User);
        context.SetupGet(c => c.ConnectionId).Returns("conn-" + userId.ToString(CultureInfo.InvariantCulture));
        var joined = new List<string>();
        var groups = new Mock<IGroupManager>();
        groups.Setup(g => g.AddToGroupAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()))
            .Callback<string, string, CancellationToken>((_, name, _) => joined.Add(name))
            .Returns(Task.CompletedTask);

        using var hub = new CalendarHub(NullLogger<CalendarHub>.Instance, caller.Db, rateLimiter.Object, caller.Grants,
            feature.Object, W.Resolver(caller), caller.Tenant, new HttpContextAccessor { HttpContext = caller.Http })
        {
            Context = context.Object,
            Groups = groups.Object
        };

        await hub.JoinCalendarGroup(group);
        joined.Should().BeSubsetOf(new[] { group }, "the hub joins exactly the requested group or nothing");
        return joined.Count == 1;
    }

    // ---- the matrix of literal cases -------------------------------------------------------------------------------

    [Fact]
    public async Task AnEmployee_JoinsTheirOwnDesksTeam()
    {
        (await JoinAsync(W.PEmployee, "team-1", switchOn: true)).Should().BeTrue();
    }

    [Fact]
    public async Task ADirectorOfAnotherDesk_JoinsTheTeamOfADeskTheyCanOpenOnTeam_AndTheirOwn()
    {
        // POtherDeskDirector (active Desk2) can open Desk1 on Team: it is a Team join, not an Overview join.
        (await JoinAsync(W.POtherDeskDirector, "team-1", switchOn: true)).Should().BeTrue();
        (await JoinAsync(W.POtherDeskDirector, "team-2", switchOn: true)).Should().BeTrue();
        (await JoinAsync(W.POtherDeskDirector, "overview-1", switchOn: true)).Should().BeFalse("the Overview group is still the active desk only");
    }

    [Fact]
    public async Task AMemberSwitchedToAnotherDesk_JoinsThatDesksTeam()
    {
        (await JoinAsync(W.PMil, "team-2", switchOn: true, switchedDesk: W.Desk2)).Should().BeTrue();
        (await JoinAsync(W.PMil, "team-3", switchOn: true, switchedDesk: W.Desk3)).Should().BeTrue();
    }

    [Theory]
    [InlineData("team-1")]
    [InlineData("team-2")]
    [InlineData("team-4")]
    public async Task AProject2Listener_JoinsNoProject1Team_AndAProject1ListenerNoProject2Team(string group)
    {
        var project2Desk = group == "team-4";
        (await JoinAsync(W.PP2Manager, group, switchOn: true)).Should().Be(project2Desk);
        (await JoinAsync(W.P2User, group, switchOn: true)).Should().Be(project2Desk);
        (await JoinAsync(W.PEmployee, group, switchOn: true)).Should().Be(group == "team-1");
    }

    [Fact]
    public async Task AnOwnerWithGrantsInBothProjects_JoinsNoOtherProjectsTeam()
    {
        (await JoinAsync(W.Owner, "team-4", switchOn: true)).Should().BeFalse("bounded by the active desk's Project (PDR-09)");
    }

    [Theory]
    [InlineData(W.PEmployee, W.Desk3)]
    [InlineData(W.PEmployee, W.Desk4)]
    [InlineData(W.PGroupUser, W.Desk2)]
    [InlineData(W.PGroupUser, W.Desk4)]
    [InlineData(W.P2User, W.Desk1)]
    public async Task AForgedSwitcherCookie_ChangesNothing_ItIsIgnoredWithoutAMembership(int persona, int forgedDesk)
    {
        // The cookie names a desk the caller has no membership of: the tenant resolver ignores it, so every Team join gives exactly
        // the result it gives without the cookie.
        foreach (var desk in new[] { W.Desk1, W.Desk2, W.Desk3, W.Desk4 })
        {
            var group = "team-" + desk.ToString(CultureInfo.InvariantCulture);
            (await JoinAsync(persona, group, switchOn: true, forgedCookieDesk: forgedDesk))
                .Should().Be(await JoinAsync(persona, group, switchOn: true), $"persona {persona}, forged {forgedDesk}, {group}");
        }

        // And the literal outcome that matters: a Project 1 employee never gets a Project 2 desk's Team, cookie or not.
        (await JoinAsync(W.PEmployee, "team-4", switchOn: true, forgedCookieDesk: W.Desk4)).Should().BeFalse();
        (await JoinAsync(W.PEmployee, "team-1", switchOn: true, forgedCookieDesk: W.Desk4)).Should().BeTrue("the caller's real active desk");
    }

    [Fact]
    public async Task SwitchOff_NoTeamJoinIsAllowed()
    {
        (await JoinAsync(W.PEmployee, "team-1", switchOn: false)).Should().BeFalse();
        (await JoinAsync(W.POtherDeskDirector, "team-1", switchOn: false)).Should().BeFalse();
        (await JoinAsync(W.PMil, "team-2", switchOn: false, switchedDesk: W.Desk2)).Should().BeFalse();
    }

    [Theory]
    [InlineData("team-01")]
    [InlineData("team-0")]
    [InlineData("team-")]
    [InlineData("team")]
    [InlineData("team-1-")]
    [InlineData("team-1-1")]
    [InlineData("Team-1")]
    [InlineData("team-1 ")]
    [InlineData(" team-1")]
    [InlineData("team--1")]
    [InlineData("team-x")]
    [InlineData("team-99999999999")]
    [InlineData("teams-1")]
    public async Task ANonCanonicalTeamName_IsRefused(string group)
    {
        (await JoinAsync(W.PEmployee, group, switchOn: true)).Should().BeFalse();
    }

    // ---- parity with the Team page's own rule ------------------------------------------------------------------------

    /// <summary>
    /// The Team page's picker rule (Team.cshtml.cs): the desks of <c>GetShiftVisibleCompanyIdsAsync</c> plus the active desk, here also
    /// bounded by the active desk's Project (as every annotation read). The hub must agree with it for every persona and desk.
    /// </summary>
    [Theory]
    [InlineData(W.PEmployee)]
    [InlineData(W.PLead)]
    [InlineData(W.PBRDirector)]
    [InlineData(W.PMoleculeAdmin)]
    [InlineData(W.PAssigner)]
    [InlineData(W.PMil)]
    [InlineData(W.PGroupUser)]
    [InlineData(W.POtherMoleculeAdmin)]
    [InlineData(W.POtherDeskDirector)]
    [InlineData(W.POwner)]
    [InlineData(W.PP2Manager)]
    [InlineData(W.P2User)]
    [InlineData(W.Owner)]
    public async Task TheHubJoin_AgreesWithTheTeamPagesDeskRule_ForEveryDesk(int persona)
    {
        var desks = await _world.Db.Companies.IgnoreQueryFilters().AsNoTracking().Select(c => c.Id).ToListAsync();
        desks.Should().NotBeEmpty();
        foreach (var desk in desks)
        {
            bool expected;
            using (var caller = _world.As(persona, null))
            {
                var visible = await caller.Grants.GetShiftVisibleCompanyIdsAsync(persona);
                var active = caller.Tenant.GetCurrentTenantId();
                var projectOf = async (int company) => await _world.Db.Companies.IgnoreQueryFilters().AsNoTracking()
                    .Where(c => c.Id == company).Select(c => (int?)c.Molecule!.Area.ProjectId).FirstOrDefaultAsync();
                expected = (desk == active || visible.Contains(desk)) && await projectOf(desk) is { } project && project == await projectOf(active);
            }

            (await JoinAsync(persona, "team-" + desk.ToString(CultureInfo.InvariantCulture), switchOn: true))
                .Should().Be(expected, $"persona {persona}, desk {desk}");
        }
    }
}
