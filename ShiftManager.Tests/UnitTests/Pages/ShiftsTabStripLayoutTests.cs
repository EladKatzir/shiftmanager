using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-02 (playtest O2, "the calendar tabs are covered"): the tab strip above the Shifts grid keeps its height.
///
/// Cause: <c>.cal-tabs { display:flex; flex-wrap:wrap; overflow-x:auto }</c> is a flex item of <c>.cal-page</c>, a height-limited
/// flex COLUMN. <c>overflow-x:auto</c> turns the item's automatic minimum height into 0, so when the grid underneath is taller than
/// the space left, the strip is the item that gives way and shrinks (measured 13.7 px instead of 42.4 px, the pills cut off).
/// <c>flex: 0 0 auto</c> (no shrinking) keeps it at its content height. The rule lives in the page's own style block
/// (<c>@section Styles</c> of Shifts.cshtml), not in the protected calendar.css.
///
/// The rendered height is proven in the browser (Phase B plan of the report); this pins the declaration.
/// </summary>
public sealed class ShiftsTabStripLayoutTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>The body of the page's <c>.cal-tabs { ... }</c> rule (comments stripped), from the <c>@section Styles</c> block.</summary>
    private static string CalTabsRuleBody()
    {
        var page = CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Shifts.cshtml");
        var stylesStart = page.IndexOf("@section Styles", StringComparison.Ordinal);
        stylesStart.Should().BeGreaterThan(0, "Shifts.cshtml has a Styles section");
        var stylesEnd = page.IndexOf("@section Scripts", stylesStart, StringComparison.Ordinal);
        stylesEnd.Should().BeGreaterThan(stylesStart, "the Styles section ends before the Scripts section");
        var styles = CommentRegex.Replace(page[stylesStart..stylesEnd], "");

        var match = Regex.Match(styles, @"(?<![\w-])\.cal-tabs\s*\{(?<body>[^{}]*)\}");
        match.Success.Should().BeTrue("the page's Styles section declares a .cal-tabs rule");
        return match.Groups["body"].Value;
    }

    [Fact]
    public void CalTabsRule_DoesNotShrink()
    {
        var body = CalTabsRuleBody();

        var doesNotShrink = Regex.IsMatch(body, @"(?<![\w-])flex\s*:\s*0\s+0\s+auto\s*;")
                            || Regex.IsMatch(body, @"(?<![\w-])flex-shrink\s*:\s*0\s*;");
        doesNotShrink.Should().BeTrue(
            "the strip is a flex item of the height-limited .cal-page column and overflow-x:auto lets it shrink to 0 under a tall grid; " +
            "it must declare 'flex: 0 0 auto' (or flex-shrink: 0). Rule body: " + body.Trim());
    }

    [Fact]
    public void CalTabsRule_KeepsTheLayoutItAlreadyHad()
    {
        // The fix adds one declaration; it must not trade the wrapping strip for a different one.
        var body = CalTabsRuleBody();

        Regex.IsMatch(body, @"display\s*:\s*flex\s*;").Should().BeTrue("the strip is still a flex row");
        Regex.IsMatch(body, @"flex-wrap\s*:\s*wrap\s*;").Should().BeTrue("the pills still wrap");
        Regex.IsMatch(body, @"overflow-x\s*:\s*auto\s*;").Should().BeTrue("a strip wider than the viewport still scrolls sideways");
    }
}
