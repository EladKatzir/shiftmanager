using System.Globalization;
using System.Text;
using FluentAssertions;
using ShiftManager.Models.Navigation;
using ShiftManager.Services.Navigation;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-19 (R167, PD-2): <see cref="NavTreeFilter"/> is THE one filter step of the sidebar - flag, then hidden key, then
/// children, then the empty-hub drop, then the page's own policy. Pure functions over <see cref="NavNode"/> trees, no database.
///
/// <para>The contract these tests pin: a hidden leaf or group disappears (a hidden group takes its children); hiding every child
/// of a hub removes the hub; <c>Nav2_Home</c>, the rules page and every <c>Grant:AdminAccess</c> page can never be hidden (the
/// lockout guard), and a hub that holds one of them is never dropped by a hidden key (only its other children go); unknown keys
/// are ignored; and with an EMPTY hidden set the output equals the algorithm the sidebar used before this task (the baseline
/// copy below, ported from <c>NavigationService</c> at <c>a95ecc1</c>) on the real registry.</para>
/// </summary>
public class NavTreeFilterTests
{
    private const string AdminAccess = "Grant:AdminAccess";

    private static readonly IReadOnlySet<string> None = new HashSet<string>(StringComparer.Ordinal);

    private static IReadOnlySet<string> Hidden(params string[] keys) => new HashSet<string>(keys, StringComparer.Ordinal);

    private static NavNode Leaf(string key, string? policy = null, string? flag = null) =>
        new(key, Route: "/" + key, Policy: policy, Flag: flag);

    private static NavNode Group(string key, params NavNode[] children) => new(key, Children: children);

    /// <summary>Home, a hub with leaves and a subgroup, a hub with an AdminAccess leaf, a flag-gated hub.</summary>
    private static IReadOnlyList<NavNode> SmallTree() => new List<NavNode>
    {
        Leaf("Nav2_Home"),
        Group("HubA", Leaf("A1"), Leaf("A2"), Group("Sub", Leaf("S1"), Leaf("S2"))),
        Group("HubB", Leaf("B1", AdminAccess), Leaf("B2")),
        Group("HubC", Leaf("C1", flag: "FF_C")),
    };

    private static Task<IReadOnlyList<NavNode>> RunAsync(
        IReadOnlyList<NavNode> tree, IReadOnlySet<string> hidden,
        Func<NavNode, bool>? authorized = null, Func<string, bool>? flag = null) =>
        NavTreeFilter.FilterAsync(tree, n => Task.FromResult((authorized ?? (_ => true))(n)), flag ?? (_ => true), hidden);

    private static IEnumerable<string> Keys(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n.LocKey;
            foreach (var c in Keys(n.ChildNodes)) yield return c;
        }
    }

    // ---- hiding ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AHiddenLeaf_IsRemoved_AndItsSiblingsStay()
    {
        var result = await RunAsync(SmallTree(), Hidden("A1"));

        var keys = Keys(result).ToList();
        keys.Should().NotContain("A1");
        keys.Should().Contain(new[] { "HubA", "A2", "Sub", "S1", "S2" });
    }

    [Fact]
    public async Task HidingEveryChildOfAHub_RemovesTheHub()
    {
        var result = await RunAsync(SmallTree(), Hidden("A1", "A2", "S1", "S2"));

        Keys(result).Should().NotContain(new[] { "HubA", "Sub", "A1", "A2", "S1", "S2" },
            "a hub with no visible child is dropped, and so is a subgroup whose children are all hidden");
    }

    [Fact]
    public async Task AHiddenHub_RemovesItsWholeSubtree()
    {
        var result = await RunAsync(SmallTree(), Hidden("HubA"));

        Keys(result).Should().NotContain(new[] { "HubA", "A1", "A2", "Sub", "S1", "S2" });
        Keys(result).Should().Contain(new[] { "Nav2_Home", "HubB", "HubC" });
    }

    [Fact]
    public async Task AHiddenSubgroup_RemovesItsChildren_AndKeepsTheHub()
    {
        var result = await RunAsync(SmallTree(), Hidden("Sub"));

        var keys = Keys(result).ToList();
        keys.Should().NotContain(new[] { "Sub", "S1", "S2" });
        keys.Should().Contain(new[] { "HubA", "A1", "A2" });
    }

    [Fact]
    public async Task UnknownKeys_AreIgnored()
    {
        var withUnknown = await RunAsync(SmallTree(), Hidden("Nav2_DoesNotExist", "", "a1"));
        var baseline = await RunAsync(SmallTree(), None);

        Describe(withUnknown).Should().Be(Describe(baseline), "keys are exact (ordinal) and an unknown one hides nothing");
    }

    // ---- the lockout guard (PD-2) ----------------------------------------------------------------------------------

    [Fact]
    public async Task Home_TheRulesPage_AndEveryAdminAccessPage_SurviveAnyHiddenSet()
    {
        var tree = new List<NavNode>
        {
            Leaf("Nav2_Home"),
            Group("Nav2_Access", Leaf("Access_Permissions", "Grant:ViewGrants"), Leaf("Nav2_SidebarRules", AdminAccess), Leaf("Nav2_RoleTemplates", AdminAccess)),
        };

        var result = await RunAsync(tree, Hidden("Nav2_Home", "Nav2_Access", "Access_Permissions", "Nav2_SidebarRules", "Nav2_RoleTemplates"));

        var keys = Keys(result).ToList();
        keys.Should().Contain(new[] { "Nav2_Home", "Nav2_Access", "Nav2_SidebarRules", "Nav2_RoleTemplates" });
        keys.Should().NotContain("Access_Permissions", "the only hideable page of the hub is hidden");
    }

    [Fact]
    public async Task TheRulesPage_IsNeverHidden_EvenWithoutAnAdminAccessPolicy()
    {
        var tree = new List<NavNode> { Group("Hub", Leaf("Nav2_SidebarRules"), Leaf("Other")) };

        var result = await RunAsync(tree, Hidden("Hub", "Nav2_SidebarRules", "Other"));

        Keys(result).Should().BeEquivalentTo(new[] { "Hub", "Nav2_SidebarRules" });
    }

    [Fact]
    public async Task AHubHoldingANeverHidePage_IsNotDroppedByAHiddenKey_ButItsOtherChildrenAre()
    {
        var result = await RunAsync(SmallTree(), Hidden("HubB"));

        var hubB = result.Single(n => n.LocKey == "HubB");
        hubB.ChildNodes.Select(c => c.LocKey).Should().Equal(new[] { "B1" }, "B1 is AdminAccess; B2 follows the hidden hub");
    }

    [Fact]
    public async Task AHubWhoseNeverHidePageIsNotAuthorizedForTheViewer_IsDropped_WhenHidden()
    {
        // The guard protects what the viewer can see. A viewer without AdminAccess has no B1, so hiding HubB removes it.
        var result = await RunAsync(SmallTree(), Hidden("HubB"), authorized: n => n.Policy != AdminAccess);

        Keys(result).Should().NotContain(new[] { "HubB", "B1", "B2" });
    }

    [Fact]
    public async Task ASubgroupHoldingANeverHidePage_KeepsIt_WhenTheSubgroupIsHidden()
    {
        var tree = new List<NavNode>
        {
            Group("Sys", Group("Integrations", Leaf("Mail", "Grant:ConfigureEmailSettings"), Leaf("Sso", AdminAccess)), Leaf("Flags", "Grant:SystemConfiguration")),
        };

        var result = await RunAsync(tree, Hidden("Integrations"));

        Keys(result).Should().Equal("Sys", "Integrations", "Sso", "Flags");
    }

    [Theory]
    [InlineData("Nav2_Home", null, true)]
    [InlineData("Nav2_SidebarRules", null, true)]
    [InlineData("Nav2_SidebarRules", AdminAccess, true)]
    [InlineData("Anything", AdminAccess, true)]
    [InlineData("Anything", "Grant:ViewGrants", false)]
    [InlineData("Anything", "Grant:SystemConfiguration", false)]
    [InlineData("Anything", null, false)]
    public void IsNeverHide_IsHomeTheRulesPageOrAnAdminAccessPage(string locKey, string? policy, bool expected)
    {
        NavTreeFilter.IsNeverHide(Leaf(locKey, policy)).Should().Be(expected);
    }

    [Fact]
    public void NeverHideKeys_OfTheRealRegistry_AreHomeTheRulesPageAndEveryAdminAccessLeaf()
    {
        var expected = new HashSet<string>(StringComparer.Ordinal) { "Nav2_Home", "Nav2_SidebarRules" };
        foreach (var n in AllNodes(NavRegistry.Root))
            if (n.Policy == AdminAccess) expected.Add(n.LocKey);

        NavTreeFilter.NeverHideKeys.Should().BeEquivalentTo(expected);
        NavTreeFilter.NeverHideKeys.Should().Contain(new[] { "Nav2_Home", "Nav2_SidebarRules", "Nav2_RoleTemplates", "Nav2_LockedUsers", "SystemHealth", "Nav2_Backup" });
    }

    // ---- flags and policy are untouched -----------------------------------------------------------------------------

    [Fact]
    public async Task AFlagOffNode_StaysOut_AndTheFlagCheckComesFromTheCaller()
    {
        var asked = new List<string>();
        var result = await RunAsync(SmallTree(), None, flag: f => { asked.Add(f); return false; });

        Keys(result).Should().NotContain(new[] { "C1", "HubC" });
        asked.Should().Equal("FF_C");
    }

    [Fact]
    public async Task AHiddenNode_IsNeverAskedForAuthorization()
    {
        var asked = new List<string>();
        await NavTreeFilter.FilterAsync(SmallTree(), n => { asked.Add(n.LocKey); return Task.FromResult(true); }, _ => true, Hidden("A1", "Sub", "B2"));

        asked.Should().NotContain(new[] { "A1", "S1", "S2", "B2" }, "a hidden node costs no authorization call");
        asked.Should().Contain(new[] { "A2", "B1", "C1", "Nav2_Home" });
    }

    [Fact]
    public async Task AGroupWithItsOwnRoute_SurvivesWhenAuthorized_UnlessItIsHidden()
    {
        var tree = new List<NavNode>
        {
            new("Hub", Route: "/hub", Children: new[] { Leaf("Child") }),
        };

        var shown = await RunAsync(tree, Hidden("Child"));
        var hidden = await RunAsync(tree, Hidden("Child", "Hub"));

        Keys(shown).Should().Equal("Hub");
        shown.Single().ChildNodes.Should().BeEmpty("the route of a clickable hub survives, its hidden child does not");
        hidden.Should().BeEmpty("a hidden clickable hub is gone with its children");
    }

    // ---- an empty hidden set changes nothing ------------------------------------------------------------------------

    public static IEnumerable<object[]> Personas()
    {
        yield return new object[] { "owner", true, true, Array.Empty<string>() };
        yield return new object[] { "employee", false, false, Array.Empty<string>() };
        yield return new object[] { "employee-flags-on", false, true, Array.Empty<string>() };
        yield return new object[] { "manager", false, true, new[] { "Grant:ManagerHomeAccess", "Grant:ViewChores", "Grant:EditChoreTypes", "Grant:ViewJusticeTable" } };
        yield return new object[] { "director", false, true, new[] { "Grant:DirectorHubAccess", "Grant:ViewGrants" } };
    }

    [Theory]
    [MemberData(nameof(Personas))]
    public async Task WithAnEmptyHiddenSet_TheOutputEqualsTheAlgorithmOfA95ecc1_OnTheRealRegistry(
        string persona, bool authorizeAll, bool flagsOn, string[] grants)
    {
        var granted = new HashSet<string>(grants, StringComparer.Ordinal);
        bool Authorized(NavNode n) => n.Policy is null || authorizeAll || granted.Contains(n.Policy);

        var actual = await RunAsync(NavRegistry.Root, None, Authorized, _ => flagsOn);
        var baseline = new List<NavNode>();
        foreach (var root in NavRegistry.Root)
        {
            var f = await BaselineFilterAsync(root, Authorized, _ => flagsOn);
            if (f is not null) baseline.Add(f);
        }

        Describe(actual).Should().Be(Describe(baseline), persona);
        Describe(actual).Should().NotBeEmpty();
    }

    [Fact]
    public async Task OnTheRealRegistry_HidingTheSystemHubForTheOwner_LeavesOnlyTheNeverHidePages()
    {
        var result = await RunAsync(NavRegistry.Root, Hidden("Nav2_System"));

        var system = result.Single(n => n.LocKey == "Nav2_System");
        var leaves = Keys(system.ChildNodes).Where(k => AllNodes(NavRegistry.Root).First(n => n.LocKey == k).Route is not null).ToList();
        leaves.Should().OnlyContain(k => NavTreeFilter.NeverHideKeys.Contains(k), "everything the owner could hide in System is hidden; the AdminAccess pages remain");
        leaves.Should().NotBeEmpty();
        Keys(result).Should().NotContain(new[] { "Nav_FeatureFlags", "Nav2_DatabaseConsole", "Nav2_DataLifecycle" });
    }

    // ---- helpers ---------------------------------------------------------------------------------------------------

    private static IEnumerable<NavNode> AllNodes(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in AllNodes(n.ChildNodes)) yield return c;
        }
    }

    private static string Describe(IEnumerable<NavNode> nodes)
    {
        var sb = new StringBuilder();
        void Walk(IEnumerable<NavNode> list, int depth)
        {
            foreach (var n in list)
            {
                sb.Append(CultureInfo.InvariantCulture, $"{new string(' ', depth)}{n.LocKey}|{n.Route}|{n.Policy}|{n.Icon}|{n.Flag}|{n.ActiveMatch}\n");
                Walk(n.ChildNodes, depth + 1);
            }
        }
        Walk(nodes, 0);
        return sb.ToString();
    }

    /// <summary>The sidebar's filter exactly as <c>NavigationService</c> had it at a95ecc1 (before PT-19): the oracle.</summary>
    private static async Task<NavNode?> BaselineFilterAsync(NavNode node, Func<NavNode, bool> authorized, Func<string, bool> flagOn)
    {
        if (node.Flag is not null && !flagOn(node.Flag))
            return null;

        if (node.IsGroup)
        {
            var visibleChildren = new List<NavNode>();
            foreach (var child in node.ChildNodes)
            {
                var fc = await BaselineFilterAsync(child, authorized, flagOn);
                if (fc is not null) visibleChildren.Add(fc);
            }

            if (visibleChildren.Count > 0)
                return node with { Children = visibleChildren };

            if (node.Route is not null && authorized(node))
                return node with { Children = Array.Empty<NavNode>() };

            return null;
        }

        return authorized(node) ? node : null;
    }
}
