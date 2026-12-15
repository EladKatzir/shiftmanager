using FluentAssertions;
using Microsoft.AspNetCore.Authorization;
using ShiftManager.Models.Navigation;
using ShiftManager.Services.Navigation;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-19 (PD-2): the sidebar rules identify a navigation item by its <see cref="NavNode.LocKey"/>, and a stored rule keeps that
/// key for ever. So the key must be unique across the whole tree (hubs, subgroups and leaves), every key the lockout guard
/// names must exist, and the rules page itself must be in the Access hub behind the Owner-only policy.
/// </summary>
public class NavRegistryLocKeyTests
{
    private static IEnumerable<NavNode> Flatten(IEnumerable<NavNode> nodes)
    {
        foreach (var n in nodes)
        {
            yield return n;
            foreach (var c in Flatten(n.ChildNodes)) yield return c;
        }
    }

    [Fact]
    public void EveryLocKey_IsUniqueAcrossTheWholeTree()
    {
        var all = Flatten(NavRegistry.Root).ToList();

        var dupes = all.GroupBy(n => n.LocKey, StringComparer.Ordinal).Where(g => g.Count() > 1).Select(g => g.Key).ToList();

        dupes.Should().BeEmpty("a rule stores the LocKey; two nodes with one key would hide both");
        all.Should().OnlyContain(n => !string.IsNullOrWhiteSpace(n.LocKey));
    }

    [Fact]
    public void EveryLocKey_FitsTheRuleItemColumn()
    {
        Flatten(NavRegistry.Root).Should().OnlyContain(n => n.LocKey.Length <= 128, "SidebarHideRuleItem.NavKey is 128 characters");
    }

    [Fact]
    public void EveryNeverHideKey_ExistsInTheRegistry()
    {
        var keys = Flatten(NavRegistry.Root).Select(n => n.LocKey).ToHashSet(StringComparer.Ordinal);

        foreach (var k in NavTreeFilter.NeverHideKeys)
            keys.Should().Contain(k, $"the lockout guard names '{k}'");
        NavTreeFilter.NeverHideKeys.Should().Contain("Nav2_Home").And.Contain("Nav2_SidebarRules");
    }

    [Fact]
    public void EveryNode_ThatTheGuardProtects_IsClassifiedByIsNeverHide()
    {
        foreach (var n in Flatten(NavRegistry.Root))
            NavTreeFilter.IsNeverHide(n).Should().Be(NavTreeFilter.NeverHideKeys.Contains(n.LocKey), n.LocKey);
    }

    [Fact]
    public void TheRulesPage_IsALeafOfTheAccessHub_OwnerOnly()
    {
        var access = NavRegistry.Root.Single(n => n.LocKey == "Nav2_Access");

        var link = access.ChildNodes.Single(n => n.LocKey == "Nav2_SidebarRules");

        link.Route.Should().Be("/Owner/Hub/SidebarRules");
        link.Policy.Should().Be("Grant:AdminAccess");
        link.Icon.Should().NotBeNullOrEmpty();
        link.Flag.Should().BeNull("sidebar rules are always on (Q1 = A)");
        access.ChildNodes.Select(c => c.LocKey).Should().ContainInOrder("Access_Permissions", "Nav2_RoleTemplates", "Nav2_SidebarRules");
    }

    [Fact]
    public void TheRulesPageModel_IsAuthorizedWithTheSamePolicyAsItsNavLink()
    {
        var page = typeof(NavRegistry).Assembly.GetType("ShiftManager.Pages.Owner.Hub.SidebarRulesModel");

        page.Should().NotBeNull("the rules page must exist so the nav link never 404s");
        var policies = page!.GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true).Cast<AuthorizeAttribute>().Select(a => a.Policy).ToList();
        policies.Should().Contain("Grant:AdminAccess");
    }
}
