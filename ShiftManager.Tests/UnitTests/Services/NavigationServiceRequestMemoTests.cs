using System.Security.Claims;
using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using Moq;
using ShiftManager.Models.Navigation;
using ShiftManager.Services;
using ShiftManager.Services.Navigation;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-21: the layout now asks for the visible navigation twice in one request - the sidebar (<c>GetVisibleNavAsync</c>) and the
/// command palette's data block (<c>GetVisibleLeavesAsync</c>). Every policy node costs a grant evaluation (queries), so the
/// scoped <see cref="NavigationService"/> serves the second ask for the SAME caller and the SAME rules setting from the first
/// instead of evaluating the whole registry again. Nothing is shared between requests (the service is scoped), a different
/// principal object or the other <c>applyHideRules</c> value is evaluated afresh, and the result never differs from a fresh
/// evaluation.
/// </summary>
public class NavigationServiceRequestMemoTests
{
    private static ClaimsPrincipal AuthedUser() =>
        new(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "TestAuth"));

    private sealed class Rig
    {
        public required NavigationService Nav { get; init; }
        public required Mock<IAuthorizationService> Authz { get; init; }
        public required Mock<ISidebarRuleService> Rules { get; init; }
        public int AuthzCalls => Authz.Invocations.Count;
    }

    private static Rig Build(params string[] hidden)
    {
        var authz = new Mock<IAuthorizationService>();
        authz.Setup(a => a.AuthorizeAsync(It.IsAny<ClaimsPrincipal>(), It.IsAny<object?>(), It.IsAny<string>()))
            .ReturnsAsync(AuthorizationResult.Success());
        var flags = new Mock<IFeatureFlagService>();
        flags.Setup(f => f.IsEnabled(It.IsAny<string>(), It.IsAny<int?>(), It.IsAny<int?>())).Returns(true);
        var current = new Mock<ICurrentUserService>();
        current.SetupGet(c => c.IsAuthenticated).Returns(true);
        current.SetupGet(c => c.UserId).Returns(7);
        current.SetupGet(c => c.CompanyId).Returns(1);
        var rules = new Mock<ISidebarRuleService>(MockBehavior.Strict);
        rules.Setup(r => r.GetHiddenKeysForUserAsync(It.IsAny<int>()))
            .ReturnsAsync(new HashSet<string>(hidden, StringComparer.Ordinal));
        return new Rig
        {
            Nav = new NavigationService(authz.Object, flags.Object, current.Object, rules.Object),
            Authz = authz,
            Rules = rules,
        };
    }

    private static IEnumerable<string> Keys(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n.LocKey;
            foreach (var c in Keys(n.ChildNodes)) yield return c;
        }
    }

    [Fact]
    public async Task TheSidebarThenThePalette_ForTheSameCaller_EvaluateTheRegistryOnce()
    {
        var rig = Build();
        var user = AuthedUser();

        var tree = await rig.Nav.GetVisibleNavAsync(user);
        var afterSidebar = rig.AuthzCalls;
        afterSidebar.Should().BeGreaterThan(0, "the registry has policy nodes");

        var leaves = await rig.Nav.GetVisibleLeavesAsync(user);

        rig.AuthzCalls.Should().Be(afterSidebar, "the palette's ask is served from the sidebar's evaluation");
        rig.Rules.Verify(r => r.GetHiddenKeysForUserAsync(7), Times.Once);
        leaves.Select(l => l.LocKey).Should().Equal(Leaves(tree).Select(l => l.LocKey), "the palette holds exactly the sidebar's leaves");
    }

    [Fact]
    public async Task TheMemoisedAnswer_IsTheSameAsAFreshEvaluation_RulesIncluded()
    {
        var hidden = new[] { "Nav2_Approvals", "Section_DirectorTools" };
        var rig = Build(hidden);
        var user = AuthedUser();
        await rig.Nav.GetVisibleNavAsync(user);

        var memoised = Keys(await rig.Nav.GetVisibleNavAsync(user)).ToList();
        var fresh = Keys(await Build(hidden).Nav.GetVisibleNavAsync(AuthedUser())).ToList();

        memoised.Should().Equal(fresh);
        memoised.Should().NotContain(hidden);
    }

    [Fact]
    public async Task ADifferentPrincipalObject_IsEvaluatedAgain()
    {
        var rig = Build();
        await rig.Nav.GetVisibleNavAsync(AuthedUser());
        var afterFirst = rig.AuthzCalls;

        await rig.Nav.GetVisibleNavAsync(AuthedUser());

        rig.AuthzCalls.Should().Be(afterFirst * 2, "another principal object is another caller");
        rig.Rules.Verify(r => r.GetHiddenKeysForUserAsync(7), Times.Exactly(2));
    }

    [Fact]
    public async Task TheOtherRulesSetting_IsNeverServedFromTheMemo_InEitherOrder()
    {
        var rules = new[] { "Nav2_Approvals" };

        // rules applied first, then Help -> Navigation (no rules)
        var rig = Build(rules);
        var user = AuthedUser();
        var applied = Keys(await rig.Nav.GetVisibleNavAsync(user)).ToList();
        var everything = Keys(await rig.Nav.GetVisibleNavAsync(user, applyHideRules: false)).ToList();
        applied.Should().NotContain("Nav2_Approvals");
        everything.Should().Contain("Nav2_Approvals", "the unfiltered map is not the memoised filtered tree");

        // and the other way round
        var rig2 = Build(rules);
        var user2 = AuthedUser();
        var first = Keys(await rig2.Nav.GetVisibleNavAsync(user2, applyHideRules: false)).ToList();
        var second = Keys(await rig2.Nav.GetVisibleNavAsync(user2)).ToList();
        first.Should().Contain("Nav2_Approvals");
        second.Should().NotContain("Nav2_Approvals", "the filtered tree is not the memoised unfiltered one");
    }

    [Fact]
    public async Task APalette_AskedAloneForTheNoRulesSetting_StillHonoursTheRules()
    {
        var rig = Build("Nav2_Approvals");

        var leaves = await rig.Nav.GetVisibleLeavesAsync(AuthedUser());

        leaves.Select(l => l.LocKey).Should().NotContain("Nav2_Approvals");
    }

    private static IEnumerable<NavNode> Leaves(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            if (n.Route is not null) yield return n;
            foreach (var c in Leaves(n.ChildNodes)) yield return c;
        }
    }
}
