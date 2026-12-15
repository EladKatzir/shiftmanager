using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Moq;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-19: <see cref="NavigationService"/> with sidebar hide rules, against a mocked <see cref="ISidebarRuleService"/>
/// (the database half is <see cref="SidebarRuleServiceTests"/>). The service passes the CURRENT user's hidden keys to the one
/// filter step; hiding never changes who is authorized (a hidden page is just not listed - the direct URL still opens, which is
/// the page's own policy and is not touched here); Help -> Navigation passes <c>applyHideRules: false</c> (Q3 = A) and so shows
/// everything the user may reach.
/// </summary>
public class NavigationServiceHideRulesTests
{
    private static ClaimsPrincipal AuthedUser() =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "TestAuth"));

    private static (NavigationService Nav, Mock<ISidebarRuleService> Rules) Build(
        bool authorizeAll, string[]? hidden = null, bool authenticated = true)
    {
        var authz = new Mock<IAuthorizationService>();
        authz.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync(authorizeAll ? AuthorizationResult.Success() : AuthorizationResult.Failed());
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabled(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).Returns(true);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.IsAuthenticated).Returns(authenticated);
        current.SetupGet(c => c.UserId).Returns(7);
        current.SetupGet(c => c.CompanyId).Returns(1);

        var rules = new Mock<ISidebarRuleService>(MockBehavior.Strict);
        rules.Setup(r => r.GetHiddenKeysForUserAsync(It.IsAny<int>()))
            .ReturnsAsync(new HashSet<string>(hidden ?? Array.Empty<string>(), StringComparer.Ordinal));

        return (new NavigationService(authz.Object, flags.Object, current.Object, rules.Object), rules);
    }

    private static IEnumerable<string> Keys(IEnumerable<ShiftManager.Models.Navigation.NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n.LocKey;
            foreach (var c in Keys(n.ChildNodes)) yield return c;
        }
    }

    [Fact]
    public async Task TheRulesOfTheCurrentUser_AreAppliedToTheSidebar()
    {
        var (nav, rules) = Build(authorizeAll: true, hidden: new[] { "Nav2_Approvals", "Section_DirectorTools", "MyFriends" });

        var keys = Keys(await nav.GetVisibleNavAsync(AuthedUser())).ToList();

        keys.Should().NotContain(new[] { "Nav2_Approvals", "Section_DirectorTools", "CompanyFilter", "MyFriends" });
        keys.Should().Contain(new[] { "Nav2_Home", "Nav2_Scheduling", "Requests", "Nav2_People", "Nav_Personal" });
        rules.Verify(r => r.GetHiddenKeysForUserAsync(7), Times.Once);
    }

    [Fact]
    public async Task WithNoRules_TheSidebarIsTheSameAsWhenRulesAreNotApplied()
    {
        var (nav, _) = Build(authorizeAll: true);

        var applied = Keys(await nav.GetVisibleNavAsync(AuthedUser())).ToList();
        var notApplied = Keys(await nav.GetVisibleNavAsync(AuthedUser(), applyHideRules: false)).ToList();

        applied.Should().Equal(notApplied);
    }

    [Fact]
    public async Task HelpNavigation_PassesApplyHideRulesFalse_AndSeesTheHiddenItems_WithoutAskingForRules()
    {
        var (nav, rules) = Build(authorizeAll: true, hidden: new[] { "Nav2_Approvals", "Nav2_People" });

        var keys = Keys(await nav.GetVisibleNavAsync(AuthedUser(), applyHideRules: false)).ToList();

        keys.Should().Contain(new[] { "Nav2_Approvals", "Nav2_People", "People" });
        rules.Verify(r => r.GetHiddenKeysForUserAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task AnUnauthenticatedViewer_NeverTriggersTheRuleQuery()
    {
        var (nav, rules) = Build(authorizeAll: false, authenticated: false);

        await nav.GetVisibleNavAsync(new ClaimsPrincipal(new ClaimsIdentity()));

        rules.Verify(r => r.GetHiddenKeysForUserAsync(It.IsAny<int>()), Times.Never);
    }

    [Fact]
    public async Task HomeTheRulesPageAndTheAdminAccessPages_CannotBeHidden_EvenIfTheServiceReturnsThem()
    {
        // Defence in depth: the service strips the never-hide keys, and the filter ignores them again.
        var (nav, _) = Build(authorizeAll: true, hidden: new[] { "Nav2_Home", "Nav2_Access", "Nav2_SidebarRules", "Nav2_RoleTemplates", "Nav2_LockedUsers" });

        var keys = Keys(await nav.GetVisibleNavAsync(AuthedUser())).ToList();

        keys.Should().Contain(new[] { "Nav2_Home", "Nav2_Access", "Nav2_SidebarRules", "Nav2_RoleTemplates", "Nav2_LockedUsers" });
        keys.Should().NotContain("Access_Permissions", "the one hideable page of the hub follows the hidden hub");
    }

    [Fact]
    public async Task APageThatAHiddenKeyNamesButTheUserMayNotOpenAnyway_StaysOut()
    {
        // Hiding only subtracts: a viewer without the grant never sees the page, rule or no rule.
        var (nav, _) = Build(authorizeAll: false, hidden: Array.Empty<string>());

        var keys = Keys(await nav.GetVisibleNavAsync(AuthedUser())).ToList();

        keys.Should().NotContain("Nav2_Approvals");
    }

    [Fact]
    public async Task TheLeafList_HonoursTheRules_ForTheCommandPalette()
    {
        var (nav, _) = Build(authorizeAll: true, hidden: new[] { "Nav2_Approvals", "Chores" });

        var routes = (await nav.GetVisibleLeavesAsync(AuthedUser())).Select(l => l.Route).ToList();

        routes.Should().NotContain(new[] { "/Requests/Index", "/Calendar/Chores" });
        routes.Should().Contain(new[] { "/Home/Index", "/Calendar/Shifts", "/Calendar/Team", "/Calendar/Overview" });
    }

    [Fact]
    public async Task HidingASubgroup_HidesItsLeaves_AndKeepsTheRestOfTheHub()
    {
        var (nav, _) = Build(authorizeAll: true, hidden: new[] { "Nav2_Sched_Planning" });

        var keys = Keys(await nav.GetVisibleNavAsync(AuthedUser())).ToList();

        keys.Should().NotContain(new[] { "Nav2_Sched_Planning", "Nav2_ShiftPlans", "Nav2_MasterPlans", "Nav2_ChoreTemplates", "DutyRotations" });
        keys.Should().Contain(new[] { "Nav2_Sched_Calendars", "Schedule", "Nav2_Sched_Definitions", "Nav2_Blueprints" });
    }
}
