using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// UI-02 fix round 1, review I-3. With annotations on, <c>calendar-annotations.css</c> moves the past-cell dimming from the
/// cell to its non-annotation children. That rule (specificity 0,4,0) used to override the <c>+</c> button's own opacity
/// rules from <c>calendar.css</c> (<c>0</c>, <c>.08</c> on a past cell, <c>.7</c> on hover), so every past cell of every
/// grid showed a permanent half-visible <c>+</c> to every writer. The <c>+</c> must keep today's look: its own opacity
/// declarations stay in force (nothing here may override them), and the share of the old whole-cell dimming it carried
/// (cell .5 x button .08 = .04, hover .5 x .7 = .35) is restored through <c>filter: opacity()</c>, which multiplies with
/// the button's own opacity instead of replacing it.
/// CSS text guards (no browser): the same technique as the earlier UI-02 CSS tests.
/// </summary>
public class CalendarAnnotationPastPlusTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Annotations => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"), "");

    private static string Calendar => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");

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

    private const string PastCell = ".excel-calendar[data-annotations-enabled] .excel-calendar__cell--past";

    [Fact]
    public void TheChildDimmingRule_ExcludesThePlusButton_AndTheFloatingPencil()
    {
        var dimming = Rules(Annotations)
            .Where(r => r.Selector.StartsWith(PastCell + " > ", StringComparison.Ordinal) && Declared(r.Body, "opacity") == "0.5")
            .ToList();

        dimming.Should().ContainSingle("one rule dims the past cell's children");
        var selector = dimming[0].Selector;
        selector.Should().Contain(":not(.cal-annot)", "the annotation layer keeps full contrast");
        selector.Should().Contain(":not(.excel-calendar__add-btn)", "the + button has its own opacity rules in calendar.css");
        selector.Should().Contain(":not(.cal-annot__edit)", "a pencil moved into a cell is not dimmed either");
    }

    [Fact]
    public void NoRuleOfTheAnnotationStylesheet_OverridesThePlusButtonsOpacity()
    {
        foreach (var (selector, body) in Rules(Annotations))
        {
            // a rule that EXCLUDES the button (":not(.excel-calendar__add-btn)") does not style it
            var targets = Regex.Replace(selector, @":not\([^)]*\)", "");
            if (!targets.Contains("excel-calendar__add-btn", StringComparison.Ordinal))
                continue;
            Declared(body, "opacity").Should().BeNull("calendar.css keeps the + button's opacity ({0})", selector);
        }
    }

    [Fact]
    public void ThePlusButtonsOwnPastOpacities_AreStillCalendarCssAsBefore()
    {
        var calendar = Calendar;
        Declared(Rules(calendar).Single(r => r.Selector == ".excel-calendar__cell--past .excel-calendar__add-btn").Body, "opacity")
            .Should().Be("0.08");
        Declared(Rules(calendar).Single(r => r.Selector == ".excel-calendar__cell--past:hover .excel-calendar__add-btn").Body, "opacity")
            .Should().Be("0.7");
    }

    [Fact]
    public void ThePlusOnAPastCell_KeepsTodaysEffectiveOpacity_ThroughAMultiplyingFilter()
    {
        var rule = Rules(Annotations).SingleOrDefault(r =>
            r.Selector == PastCell + " > .excel-calendar__add-btn");
        rule.Selector.Should().NotBeNull("the + button carries its share of the old whole-cell dimming");

        var filter = Declared(rule.Body, "filter");
        filter.Should().NotBeNull();
        var share = Regex.Match(filter!, @"opacity\(\s*(?<v>[\d.]+)(?<pct>%?)\s*\)");
        share.Success.Should().BeTrue("filter: opacity() multiplies with the element's own opacity; the opacity property would replace it");
        var factor = double.Parse(share.Groups["v"].Value, CultureInfo.InvariantCulture) / (share.Groups["pct"].Value == "%" ? 100.0 : 1.0);
        filter.Should().Contain("grayscale(40%)", "the old whole-cell filter also greyed the + button");

        // today's effective opacity of the + on a past cell: cell .5 x the button's own declared opacity (calendar.css)
        const double oldCell = 0.5;
        (oldCell * 0.08).Should().BeApproximately(factor * 0.08, 1e-9, "resting: .04 as before");
        (oldCell * 0.7).Should().BeApproximately(factor * 0.7, 1e-9, "hover: .35 as before");
    }

    [Fact]
    public void TheCellItself_StillSwitchesItsWholeCellDimmingOff_OnlyUnderTheSwitch()
    {
        var css = Annotations;
        var cell = Rules(css).Single(r => r.Selector == PastCell).Body;
        Declared(cell, "opacity").Should().Be("1");
        Declared(cell, "filter").Should().Be("none");
        // never a bare (switch-independent) rule on the + button or the past classes
        Rules(css).Where(r => r.Selector.Contains("excel-calendar__add-btn", StringComparison.Ordinal))
            .Should().OnlyContain(r => r.Selector.StartsWith(".excel-calendar[data-annotations-enabled]", StringComparison.Ordinal),
                "a rule without [data-annotations-enabled] would change the switch-off grid");
    }
}
