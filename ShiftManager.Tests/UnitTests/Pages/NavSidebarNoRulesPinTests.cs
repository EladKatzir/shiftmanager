using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-19 (R167, Q1 = A): sidebar hide rules are always on, so the contract is that with NO rule stored every user's sidebar
/// is exactly what it was before the feature existed. These pins were captured by rendering the real
/// <c>_NavSidebar.cshtml</c> at the BASE commit (<c>a95ecc1</c>, before any PT-19 change) for three personas (employee,
/// manager, owner; see <see cref="NavSidebarRenderKit.Personas"/>) and they still pass after it. A pin that fails here means
/// the zero-rule sidebar changed: that is a bug of the change, not a pin to refresh.
///
/// <para>The pinned value is the SHA-256 of the markup with CRLF folded to LF; nothing else is normalised.</para>
///
/// <para><b>The one intended difference.</b> PT-19 adds ONE link to the Access hub, "Sidebar rules" (the rules page lives
/// there, R167). Only a viewer who holds <c>Grant:AdminAccess</c> sees it, so the employee and manager pins are untouched
/// and byte-identical. The owner's markup differs from the base render by exactly that anchor (and the whitespace the
/// template writes before it); <see cref="WithoutTheSidebarRulesLink"/> removes just that anchor, and the owner pin is the
/// hash of what is left - the base render. A second test pins that the anchor is present for the owner and absent for the
/// others, so the removal cannot hide a missing link.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class NavSidebarNoRulesPinTests
{
    private const string EmployeeEn = "A7CE9BDD6BB4CAF0F5498876AFE662A5181FC5F49948E99B18FD2368A2CA8F05";
    private const string ManagerEn = "E9E7CBD61C390457C6523CCCD766FBEA596087FE752F1F4C07ED1CFF8433ADCA";
    private const string OwnerEn = "1554FAF58F39E22E12A469522718E6CBD746001BEAB66934011B45BEDD55AF1A";
    private const string ManagerHe = "F8EFCBB77CD18B4B62952D769D3099AB63A5E7727273CE12B308953D5A0C4745";

    private static readonly CultureInfo Hebrew = CultureInfo.GetCultureInfo("he-IL");

    private readonly RazorPartialRenderer _renderer;

    public NavSidebarNoRulesPinTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static string Sha(string html) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(html.Replace("\r\n", "\n", StringComparison.Ordinal))));

    /// <summary>The Access hub's new "Sidebar rules" anchor, with the whitespace the template writes before it.</summary>
    private static readonly Regex SidebarRulesLink =
        new(@"\s*<a href=""/Owner/Hub/SidebarRules""[^>]*>.*?</a>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>
    /// PT-27 adds a second owner-only anchor, "Housekeeping" (the System hub, next to Data Lifecycle; <c>Grant:AdminAccess</c> like the
    /// rules link). The pin keeps its meaning the same way: the anchor is cut out and the rest is still the base render.
    /// </summary>
    private static readonly Regex HousekeepingLink =
        new(@"\s*<a href=""/Owner/Housekeeping""[^>]*>.*?</a>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    private static string WithoutTheSidebarRulesLink(string html) => HousekeepingLink.Replace(SidebarRulesLink.Replace(html, string.Empty), string.Empty);

    private async Task<string> RenderAsync(string persona, CultureInfo? culture = null) =>
        await NavSidebarRenderKit.RenderSidebarAsync(_renderer, NavSidebarRenderKit.BuildNav(persona), culture);

    [Fact]
    public async Task Employee_ZeroRules_SidebarIsByteIdenticalToTheBaseRender()
    {
        var html = await RenderAsync("employee");

        Sha(WithoutTheSidebarRulesLink(html)).Should().Be(EmployeeEn, "the employee's zero-rule sidebar is the base render; markup:\n" + html);
        html.Should().Be(WithoutTheSidebarRulesLink(html), "an employee never sees the rules link");
    }

    [Fact]
    public async Task Manager_ZeroRules_SidebarIsByteIdenticalToTheBaseRender()
    {
        var html = await RenderAsync("manager");

        Sha(WithoutTheSidebarRulesLink(html)).Should().Be(ManagerEn, "the manager's zero-rule sidebar is the base render; markup:\n" + html);
        html.Should().Be(WithoutTheSidebarRulesLink(html), "a manager without AdminAccess never sees the rules link");
    }

    [Fact]
    public async Task Manager_ZeroRules_Hebrew_SidebarIsByteIdenticalToTheBaseRender()
    {
        var html = await RenderAsync("manager", Hebrew);

        Sha(WithoutTheSidebarRulesLink(html)).Should().Be(ManagerHe, "the Hebrew render is the base render; markup:\n" + html);
    }

    [Fact]
    public async Task Owner_ZeroRules_SidebarIsTheBaseRenderPlusTheOneRulesLink()
    {
        var html = await RenderAsync("owner");

        Sha(WithoutTheSidebarRulesLink(html)).Should().Be(OwnerEn, "minus the one new link the owner's sidebar is the base render; markup:\n" + html);
    }

    [Fact]
    public async Task TheRulesLink_IsInTheOwnersAccessHub_AfterTheRoleTemplates_AndNowhereElse()
    {
        var owner = await RenderAsync("owner");
        var manager = await RenderAsync("manager");
        var employee = await RenderAsync("employee");

        SidebarRulesLink.IsMatch(owner).Should().BeTrue("the owner holds AdminAccess, so the Access hub lists the rules page");
        SidebarRulesLink.Matches(owner).Count.Should().Be(1, "the owner delta is exactly one link: a second copy in another hub must fail here");
        var access = owner.IndexOf("data-nav-hub=\"Nav2_Access\"", StringComparison.Ordinal);
        var link = owner.IndexOf("href=\"/Owner/Hub/SidebarRules\"", StringComparison.Ordinal);
        var nextHub = owner.IndexOf("data-nav-hub=", access + 1, StringComparison.Ordinal);
        access.Should().BeGreaterThan(-1);
        link.Should().BeGreaterThan(access);
        link.Should().BeLessThan(nextHub, "the link sits inside the Access hub, not a later one");
        owner.IndexOf("href=\"/Owner/Hub/RoleTemplates\"", StringComparison.Ordinal).Should().BeLessThan(link);

        SidebarRulesLink.IsMatch(manager).Should().BeFalse();
        SidebarRulesLink.IsMatch(employee).Should().BeFalse();
    }

    [Fact]
    public async Task TheHousekeepingLink_IsInTheOwnersSystemHub_AfterDataLifecycle_AndNowhereElse()
    {
        var owner = await RenderAsync("owner");
        var manager = await RenderAsync("manager");
        var employee = await RenderAsync("employee");

        HousekeepingLink.Matches(owner).Count.Should().Be(1, "the owner delta of PT-27 is exactly one link");
        var system = owner.IndexOf("data-nav-hub=\"Nav2_System\"", StringComparison.Ordinal);
        var link = owner.IndexOf("href=\"/Owner/Housekeeping\"", StringComparison.Ordinal);
        system.Should().BeGreaterThan(-1);
        link.Should().BeGreaterThan(system);
        owner.IndexOf("href=\"/Owner/DataLifecycle\"", StringComparison.Ordinal).Should().BeLessThan(link);

        HousekeepingLink.IsMatch(manager).Should().BeFalse("only AdminAccess sees the page");
        HousekeepingLink.IsMatch(employee).Should().BeFalse();
    }

    [Fact]
    public async Task ARule_RemovesItsItemsFromTheMarkup_AndLeavesTheRestOfTheSidebarAlone()
    {
        var plain = await RenderAsync("manager");
        var html = await NavSidebarRenderKit.RenderSidebarAsync(
            _renderer, NavSidebarRenderKit.BuildNav("manager", hidden: new[] { "Nav2_Approvals", "Nav2_People" }));

        plain.Should().Contain("href=\"/Requests/Index\"").And.Contain("data-nav-hub=\"Nav2_People\"");
        html.Should().NotContain("href=\"/Requests/Index\"");
        html.Should().NotContain("data-nav-hub=\"Nav2_People\"");
        html.Should().Contain("href=\"/Home/Index\"").And.Contain("href=\"/Calendar/Shifts\"").And.Contain("data-nav-hub=\"Nav2_Scheduling\"");
        html.Length.Should().BeLessThan(plain.Length);
    }
}
