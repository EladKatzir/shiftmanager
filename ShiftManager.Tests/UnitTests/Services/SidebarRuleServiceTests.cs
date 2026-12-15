using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Models.Navigation;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;
using ShiftManager.Tests.Helpers;
using Xunit;
using W = ShiftManager.Tests.Helpers.SidebarRuleWorld;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-19 (R167, Q4 = A): <see cref="SidebarRuleService"/> on real SQLite with the tenant filters on. What it pins:
/// the rule tuple is the person's HOME desk and molecule (never the desk the switcher shows, which hides the person's own row
/// from the tenant filter); a rule is a global row (no tenant filter); the hidden keys are the union of every matching rule minus
/// the never-hide set; a dangling filter id matches nobody; and a request costs ONE SQL command however many policy nodes the
/// sidebar walks (cached for the rest of the request), none when the rules are not applied.
/// </summary>
public sealed class SidebarRuleServiceTests : IAsyncLifetime
{
    private W _w = null!;

    public async Task InitializeAsync() => _w = await W.CreateAsync();

    public async Task DisposeAsync() => await _w.DisposeAsync();

    // ---- who matches ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithNoRules_NothingIsHidden()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);

        var keys = await _w.NewService().GetHiddenKeysForUserAsync(u.Id);

        keys.Should().BeEmpty();
    }

    [Fact]
    public async Task ARuleWithNoFilters_HidesItsItemsForEveryone_AlsoAPersonWithNoTemplateOrJobType()
    {
        var a = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        var b = await _w.AddUserAsync(W.DeskDror, null, null);
        await _w.AddRuleAsync("all", null, null, null, null, "Nav2_People", "Requests");

        (await _w.NewService().GetHiddenKeysForUserAsync(a.Id)).Should().BeEquivalentTo("Nav2_People", "Requests");
        (await _w.NewService().GetHiddenKeysForUserAsync(b.Id)).Should().BeEquivalentTo("Nav2_People", "Requests");
    }

    [Fact]
    public async Task TheRoleTemplateFilter_MatchesOnlyPeopleWithThatTemplate()
    {
        var soldier = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        var lead = await _w.AddUserAsync(W.DeskAlhut, 101, 7);
        var none = await _w.AddUserAsync(W.DeskAlhut, null, 7);
        await _w.AddRuleAsync("soldiers", 100, null, null, null, "Nav2_Approvals");

        (await _w.NewService().GetHiddenKeysForUserAsync(soldier.Id)).Should().BeEquivalentTo("Nav2_Approvals");
        (await _w.NewService().GetHiddenKeysForUserAsync(lead.Id)).Should().BeEmpty();
        (await _w.NewService().GetHiddenKeysForUserAsync(none.Id)).Should().BeEmpty("a person with no template never equals a template filter");
    }

    [Fact]
    public async Task AJobTypeRule_NeverMatchesAPersonWithoutAJobType()
    {
        var withJob = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        var noJob = await _w.AddUserAsync(W.DeskAlhut, 100, null);
        await _w.AddRuleAsync("job 7", null, 7, null, null, "Nav2_People");

        (await _w.NewService().GetHiddenKeysForUserAsync(withJob.Id)).Should().BeEquivalentTo("Nav2_People");
        (await _w.NewService().GetHiddenKeysForUserAsync(noJob.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task TheMoleculeFilter_UsesTheMoleculeOfThePersonsHomeDesk()
    {
        var north = await _w.AddUserAsync(W.DeskTzafona, 100, 7);
        var south = await _w.AddUserAsync(W.DeskDror, 100, 7);
        await _w.AddRuleAsync("north", null, null, W.MoleculeNorth, null, "Nav2_People");

        (await _w.NewService().GetHiddenKeysForUserAsync(north.Id)).Should().BeEquivalentTo("Nav2_People");
        (await _w.NewService().GetHiddenKeysForUserAsync(south.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task APersonWhoseHomeDeskRowIsMissing_MatchesOnlyRulesWithoutAMoleculeFilter()
    {
        var orphan = await _w.AddUserAsync(99, 100, 7); // no Company 99 (foreign keys are off in this world)
        await _w.AddRuleAsync("north", null, null, W.MoleculeNorth, null, "Nav2_People");
        await _w.AddRuleAsync("everyone", null, null, null, null, "Requests");

        (await _w.NewService().GetHiddenKeysForUserAsync(orphan.Id)).Should().BeEquivalentTo("Requests");
    }

    [Fact]
    public async Task TheDeskFilter_UsesTheHomeDesk_NotTheDeskTheSwitcherShows()
    {
        var traveller = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("home desk", null, null, null, W.DeskAlhut, "Nav2_People");
        await _w.AddRuleAsync("viewed desk", null, null, null, W.DeskDror, "Requests");

        _w.ViewedDesk = W.DeskDror; // the user's own row now sits OUTSIDE the tenant filter
        _w.Db.Users.Any(u => u.Id == traveller.Id).Should().BeFalse("precondition: the tenant filter hides the home-desk row while another desk is viewed");

        var keys = await _w.NewService().GetHiddenKeysForUserAsync(traveller.Id);

        keys.Should().BeEquivalentTo("Nav2_People");
    }

    [Fact]
    public async Task Rules_AreGlobalRows_VisibleWhicheverDeskIsViewed()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("made while desk 1 was viewed", null, null, null, null, "Nav2_People");

        foreach (var viewed in new[] { W.DeskAlhut, W.DeskTzafona, W.DeskDror, 12345 })
        {
            _w.ViewedDesk = viewed;
            (await _w.NewService().GetHiddenKeysForUserAsync(u.Id)).Should().BeEquivalentTo(new[] { "Nav2_People" }, $"viewed desk {viewed}");
        }
    }

    [Fact]
    public async Task TwoMatchingRules_UnionTheirItems_AndAnOverlappingKeyAppearsOnce()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("a", 100, null, null, null, "Nav2_People", "Requests");
        await _w.AddRuleAsync("b", null, null, W.MoleculeNorth, null, "Requests", "Organization");
        await _w.AddRuleAsync("c (does not match)", 101, null, null, null, "Nav2_Insights");

        var keys = await _w.NewService().GetHiddenKeysForUserAsync(u.Id);

        keys.Should().BeEquivalentTo("Nav2_People", "Requests", "Organization");
    }

    [Fact]
    public async Task ARuleWhoseFilterTargetWasDeleted_MatchesNobody_AndStaysAsARow()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("role 555 (no such template)", 555, null, null, null, "Nav2_People");
        await _w.AddRuleAsync("desk 555 (no such desk)", null, null, null, 555, "Requests");

        (await _w.NewService().GetHiddenKeysForUserAsync(u.Id)).Should().BeEmpty();
        (await _w.Db.SidebarHideRules.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task TheNeverHidePages_AreRemovedFromTheResult_AndUnknownKeysAreKept()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("greedy", null, null, null, null,
            "Nav2_Home", "Nav2_SidebarRules", "Nav2_LockedUsers", "Nav2_RoleTemplates", "Nav2_People", "Nav2_NoSuchItem");

        var keys = await _w.NewService().GetHiddenKeysForUserAsync(u.Id);

        keys.Should().BeEquivalentTo("Nav2_People", "Nav2_NoSuchItem");
    }

    [Fact]
    public async Task AnUnknownUser_HasNothingHidden()
    {
        await _w.AddRuleAsync("all", null, null, null, null, "Nav2_People");

        (await _w.NewService().GetHiddenKeysForUserAsync(424242)).Should().BeEmpty();
    }

    // ---- the tuple form (the preview of PT-20) ----------------------------------------------------------------------

    [Fact]
    public async Task TheTupleForm_GivesTheSameKeysAsTheUserForm_ForEveryRuleAndPersonOfAMatrix()
    {
        // Every combination of "all / the person's value / a different value" over the four filters.
        var people = new[]
        {
            await _w.AddUserAsync(W.DeskAlhut, 100, 7),
            await _w.AddUserAsync(W.DeskTzafona, 101, 7),
            await _w.AddUserAsync(W.DeskDror, 100, null),
            await _w.AddUserAsync(W.DeskDror, null, 8),
        };
        var i = 0;
        foreach (var role in new int?[] { null, 100, 101 })
        foreach (var job in new int?[] { null, 7, 8 })
        foreach (var molecule in new int?[] { null, W.MoleculeNorth, W.MoleculeSouth })
        foreach (var desk in new int?[] { null, W.DeskAlhut, W.DeskDror })
            await _w.AddRuleAsync($"r{i}", role, job, molecule, desk, $"K{i++:000}");
        var rules = await _w.Db.SidebarHideRules.AsNoTracking().Include(r => r.Items).ToListAsync();
        rules.Should().HaveCount(81);

        foreach (var p in people)
        {
            var home = await _w.Db.Companies.AsNoTracking().SingleAsync(c => c.Id == p.CompanyId);
            var tuple = new SidebarTuple(p.RoleTemplateId, p.JobTypeId, home.MoleculeId, p.CompanyId);
            var oracle = rules.Where(r => SidebarRuleMatcher.Matches(r, tuple)).SelectMany(r => r.Items.Select(x => x.NavKey)).ToHashSet();

            var viaUser = await _w.NewService().GetHiddenKeysForUserAsync(p.Id);
            var viaTuple = await _w.NewService().GetHiddenKeysForTupleAsync(p.RoleTemplateId, p.JobTypeId, home.MoleculeId, p.CompanyId);

            viaUser.Should().BeEquivalentTo(oracle, $"user {p.Id}: the SQL match and the in-memory matcher agree");
            viaTuple.Should().BeEquivalentTo(oracle, $"tuple of user {p.Id}");
            oracle.Should().NotBeEmpty();
        }
    }

    [Fact]
    public async Task TheTupleForm_StripsTheNeverHidePages_AndUsesTheGivenValuesOnly()
    {
        await _w.AddRuleAsync("a", 100, null, null, null, "Nav2_Home", "Nav2_People");
        await _w.AddRuleAsync("b", 101, null, null, null, "Requests");

        var keys = await _w.NewService().GetHiddenKeysForTupleAsync(100, null, null, null);

        keys.Should().BeEquivalentTo("Nav2_People");
    }

    // ---- cost: one command per request -----------------------------------------------------------------------------

    [Fact]
    public async Task ARequest_SendsOneSqlCommand_HoweverManyTimesTheSidebarAsksAndHoweverManyPolicyNodesItWalks()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("a", 100, null, null, null, "Nav2_Approvals");
        var svc = _w.NewService();
        _w.Counter.Reset();

        // The real NavRegistry has ~50 policy nodes; the sidebar walk, a second nav call (the palette) and the service are one scope.
        var nav = BuildNav(svc, u.Id, authorizeAll: true);
        var tree = await nav.GetVisibleNavAsync(SignedIn(u.Id));
        var leaves = await nav.GetVisibleLeavesAsync(SignedIn(u.Id));
        for (var n = 0; n < 50; n++) await svc.GetHiddenKeysForUserAsync(u.Id);

        _w.Counter.Commands.Should().HaveCount(1, "one query for the whole request; the rest is served from the request cache");
        tree.Select(t => t.LocKey).Should().NotContain("Nav2_Approvals");
        leaves.Select(l => l.Route).Should().NotContain("/Requests/Index");
    }

    [Fact]
    public async Task AnotherUser_IsAnotherCommand_ButTheSameUserIsCached()
    {
        var a = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        var b = await _w.AddUserAsync(W.DeskAlhut, 101, 7);
        await _w.AddRuleAsync("a", 100, null, null, null, "Nav2_People");
        var svc = _w.NewService();
        _w.Counter.Reset();

        var first = await svc.GetHiddenKeysForUserAsync(a.Id);
        var again = await svc.GetHiddenKeysForUserAsync(a.Id);
        var other = await svc.GetHiddenKeysForUserAsync(b.Id);

        again.Should().BeSameAs(first);
        other.Should().BeEmpty();
        _w.Counter.Commands.Should().HaveCount(2);
    }

    [Fact]
    public async Task WhenTheRulesAreNotApplied_NoSqlCommandIsSent()
    {
        var u = await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddRuleAsync("a", 100, null, null, null, "Nav2_Approvals");
        _w.Counter.Reset();

        var nav = BuildNav(_w.NewService(), u.Id, authorizeAll: true);
        var tree = await nav.GetVisibleNavAsync(SignedIn(u.Id), applyHideRules: false);

        _w.Counter.Commands.Should().BeEmpty();
        tree.Select(t => t.LocKey).Should().Contain("Nav2_Approvals");
    }

    [Fact]
    public async Task TheTupleForm_SendsOneCommand()
    {
        await _w.AddRuleAsync("a", 100, null, null, null, "Nav2_People");
        _w.Counter.Reset();

        await _w.NewService().GetHiddenKeysForTupleAsync(100, 7, 10, 1);

        _w.Counter.Commands.Should().HaveCount(1);
    }

    // ---- failure: cosmetic, so it fails open and says so ------------------------------------------------------------

    [Fact]
    public async Task WhenTheQueryFails_TheSidebarIsNotHidden_AndAnErrorIsLogged()
    {
        var logger = new Mock<ILogger<SidebarRuleService>>();
        var svc = _w.NewService(logger.Object);
        await _w.Db.DisposeAsync(); // every query on a disposed context throws

        var keys = await svc.GetHiddenKeysForUserAsync(100);

        keys.Should().BeEmpty("hiding is cosmetic: a failure shows the full sidebar rather than a 500 on every page");
        logger.Verify(l => l.Log(LogLevel.Error, It.IsAny<EventId>(), It.IsAny<It.IsAnyType>(), It.IsAny<Exception?>(),
            It.IsAny<Func<It.IsAnyType, Exception?, string>>()), Times.Once);
    }

    // ---- "covers N people" ------------------------------------------------------------------------------------------

    [Fact]
    public async Task CountCoveredUsers_CountsActivePeopleOfEveryDesk_WhateverDeskIsViewed()
    {
        await _w.AddUserAsync(W.DeskAlhut, 100, 7);
        await _w.AddUserAsync(W.DeskTzafona, 100, 7);
        await _w.AddUserAsync(W.DeskDror, 100, 7);
        await _w.AddUserAsync(W.DeskAlhut, 101, 7);
        await _w.AddUserAsync(W.DeskAlhut, 100, 7, active: false);
        await _w.AddUserAsync(W.DeskAlhut, null, null);
        _w.ViewedDesk = W.DeskAlhut;
        var svc = _w.NewService();

        (await svc.CountCoveredUsersAsync(new SidebarHideRule())).Should().Be(5, "all active people, across desks, not only the viewed desk");
        (await svc.CountCoveredUsersAsync(new SidebarHideRule { RoleTemplateId = 100 })).Should().Be(3);
        (await svc.CountCoveredUsersAsync(new SidebarHideRule { RoleTemplateId = 100, MoleculeId = W.MoleculeNorth })).Should().Be(2);
        (await svc.CountCoveredUsersAsync(new SidebarHideRule { DeskCompanyId = W.DeskDror })).Should().Be(1);
        (await svc.CountCoveredUsersAsync(new SidebarHideRule { JobTypeId = 7 })).Should().Be(4, "a person with no job type is not covered by a job-type rule");
        (await svc.CountCoveredUsersAsync(new SidebarHideRule { RoleTemplateId = 777 })).Should().Be(0);
    }

    [Fact]
    public async Task CountCoveredUsers_AgreesWithTheMatcher_ForEveryFilterCombination()
    {
        var people = new[]
        {
            await _w.AddUserAsync(W.DeskAlhut, 100, 7),
            await _w.AddUserAsync(W.DeskTzafona, 101, 7),
            await _w.AddUserAsync(W.DeskDror, 100, null),
            await _w.AddUserAsync(W.DeskDror, null, 8),
            await _w.AddUserAsync(W.DeskAlhut, 100, 7, active: false),
        };
        var tuples = people.Where(p => p.IsActive)
            .Select(p => new SidebarTuple(p.RoleTemplateId, p.JobTypeId,
                p.CompanyId == W.DeskDror ? W.MoleculeSouth : W.MoleculeNorth, p.CompanyId)).ToList();
        var svc = _w.NewService();

        foreach (var role in new int?[] { null, 100, 101 })
        foreach (var job in new int?[] { null, 7, 8 })
        foreach (var molecule in new int?[] { null, W.MoleculeNorth, W.MoleculeSouth })
        foreach (var desk in new int?[] { null, W.DeskAlhut, W.DeskDror })
        {
            var rule = new SidebarHideRule { RoleTemplateId = role, JobTypeId = job, MoleculeId = molecule, DeskCompanyId = desk };
            (await svc.CountCoveredUsersAsync(rule)).Should().Be(tuples.Count(t => SidebarRuleMatcher.Matches(rule, t)),
                $"role {role} job {job} molecule {molecule} desk {desk}");
        }
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static ClaimsPrincipal SignedIn(int userId) => NavSidebarRenderKit.SignedIn(userId);

    private static NavigationService BuildNav(ISidebarRuleService rules, int userId, bool authorizeAll)
    {
        var authz = new Mock<IAuthorizationService>();
        authz.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync(authorizeAll ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabled(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).Returns(true);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.IsAuthenticated).Returns(true);
        current.SetupGet(c => c.UserId).Returns(userId);
        current.SetupGet(c => c.CompanyId).Returns(1);
        return new NavigationService(authz.Object, flags.Object, current.Object, rules);
    }
}
