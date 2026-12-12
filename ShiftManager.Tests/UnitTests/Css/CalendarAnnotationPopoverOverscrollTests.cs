using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// UI-02 fix round 2, review N2. The expand popover scrolls on its own (<c>overflow-y: auto</c>, capped height) and
/// <c>calendar-annotation-expand.js</c> closes it when ANYTHING else scrolls (round 1, I-5, ignores only a scroll whose target
/// is inside the popover). Without <c>overscroll-behavior: contain</c> a wheel / touch scroll that reaches the end of the
/// popover chains to the grid or the page, and that scroll then closes the popover the reader was reading. CSS text guards
/// (no browser): the same technique as the earlier UI-02 CSS tests.
/// </summary>
public class CalendarAnnotationPopoverOverscrollTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Annotations => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"), "");

    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(','))
                yield return (Regex.Replace(selector.Trim(), @"\s+", " "), m.Groups["body"].Value);
        }
    }

    private static string? Declared(string body, string property)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        return m.Success ? m.Groups["v"].Value.Trim() : null;
    }

    [Fact]
    public void ThePopoverScroller_ContainsItsOverscroll()
    {
        var popover = Rules(Annotations).Single(r => r.Selector == ".cal-annot-popover");

        Declared(popover.Body, "overflow-y").Should().Be("auto", "the popover is the scroller this guard is about");
        Declared(popover.Body, "overscroll-behavior").Should().Be("contain",
            "a scroll past its end must not chain to the grid or the page, which would close the popover");
    }

    [Fact]
    public void NoOtherRuleOfTheStylesheet_WeakensTheContainment()
    {
        Rules(Annotations)
            .Where(r => r.Selector.Contains("cal-annot-popover", StringComparison.Ordinal) && r.Selector != ".cal-annot-popover")
            .Should().OnlyContain(r => Declared(r.Body, "overscroll-behavior") == null, "one rule owns the containment");
    }
}
