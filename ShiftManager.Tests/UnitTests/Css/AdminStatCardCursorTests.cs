using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// PT-32 (sweep N8, always on): a stat card that is not a link must not look like one.
///
/// Every <c>.stat-card</c> the pages render (Admin hub, Owner hub, Organization, Data lifecycle, Permissions, Grants, Role templates) is a
/// plain <c>div</c> that only shows a number; no page has an <c>a.stat-card</c>. The dashboard-v2 block of site.css nevertheless gave
/// EVERY <c>.stat-card</c> a pointer cursor and a hover lift (<c>translateY(-8px) scale(1.02)</c>, glow, border, shimmer): put such a div
/// inside a <c>data-ui-version="v2"</c> wrapper and it promises an action that never comes. The affordances now belong to
/// <c>a.stat-card</c> only; a plain card is still styled (surface, border, icon, entrance animation) but is not interactive.
///
/// (calendar.css and components.css are not touched; site.css itself carries these rules, and its css-bundle stamp covers only the
/// files it imports.) The computed cursor on the live Admin hub is a Phase B check.
/// </summary>
public sealed class AdminStatCardCursorTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string SiteCss => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css"), "");

    // A `.stat-card` class selector (not `.stat-card-1`, not `.stat-card__x`).
    private static readonly Regex StatCard = new(@"\.stat-card(?![A-Za-z0-9_-])", RegexOptions.Compiled);

    // The same, written as a link: `a.stat-card`.
    private static readonly Regex LinkStatCard = new(@"(?<![A-Za-z0-9_-])a\.stat-card(?![A-Za-z0-9_-])", RegexOptions.Compiled);

    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(','))
                yield return (Regex.Replace(selector.Trim(), @"\s+", " "), m.Groups["body"].Value);
        }
    }

    /// <summary>Rules whose selector reaches a stat card that is NOT written as a link.</summary>
    private static List<(string Selector, string Body)> PlainStatCardRules() =>
        Rules(SiteCss)
            .Where(r => StatCard.IsMatch(LinkStatCard.Replace(r.Selector, "LINK")))
            .ToList();

    private static List<(string Selector, string Body)> LinkStatCardRules() =>
        Rules(SiteCss).Where(r => LinkStatCard.IsMatch(r.Selector)).ToList();

    [Fact]
    public void ThePlainStatCardRules_AreFound()
    {
        // Guards the two tests below against passing on an empty set.
        PlainStatCardRules().Should().Contain(r => r.Selector.EndsWith(".stat-card", StringComparison.Ordinal),
            "the dashboard-v2 block styles the plain card");
    }

    [Fact]
    public void NoRuleOfAPlainStatCard_GivesItAPointerCursor()
    {
        var offenders = PlainStatCardRules()
            .Where(r => Regex.IsMatch(r.Body, @"cursor\s*:\s*pointer"))
            .Select(r => r.Selector)
            .ToList();

        offenders.Should().BeEmpty("a stat card that is not a link must not look clickable; the pointer belongs to a.stat-card");
    }

    [Fact]
    public void NoHoverRuleOfAPlainStatCard_LiftsGlowsOrSlidesAShimmer()
    {
        var offenders = PlainStatCardRules()
            .Where(r => r.Selector.Contains(":hover", StringComparison.Ordinal))
            .Where(r => Regex.IsMatch(r.Body, @"(?<![\w-])(transform|box-shadow|border-color)\s*:"))
            .Select(r => r.Selector)
            .ToList();

        offenders.Should().BeEmpty("the hover lift / glow / shimmer is the affordance of a link card; a plain card does not react to the pointer");
    }

    [Fact]
    public void ALinkStatCard_KeepsItsAffordance()
    {
        var link = LinkStatCardRules();

        link.Should().Contain(r => !r.Selector.Contains(":hover", StringComparison.Ordinal) && Regex.IsMatch(r.Body, @"cursor\s*:\s*pointer"),
            "a.stat-card is clickable and says so");
        link.Should().Contain(r => r.Selector.EndsWith(":hover", StringComparison.Ordinal) && Regex.IsMatch(r.Body, @"(?<![\w-])transform\s*:"),
            "a.stat-card keeps the hover lift");
        link.Should().Contain(r => r.Selector.EndsWith(":hover::before", StringComparison.Ordinal) && Regex.IsMatch(r.Body, @"(?<![\w-])transform\s*:"),
            "a.stat-card keeps the hover shimmer");
        link.Should().Contain(r => r.Selector == "a.stat-card" && r.Body.Contains("text-decoration: none", StringComparison.Ordinal),
            "the existing link reset stays");
    }
}
