using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// F-1 (lane-2 browser check of PT-02, always-on): in the dark theme the calendar tab pills (<c>.cal-tab</c>, the strip above the Shifts
/// grid) were unreadable. Measured: the ACTIVE pill's label rgb(91,155,213) on rgb(91,155,213) = 1.00:1 (a blank capsule), the inactive
/// pills 4.28:1.
///
/// Cause: the pills are anchors, and <c>site.css</c> has <c>:root[data-theme="dark"] a { color: var(--primary) }</c> (0,2,1), which
/// out-ranks the page's own <c>.cal-tab</c> / <c>.cal-tab--active</c> (0,1,0). The same family wins harder on the states:
/// <c>components.css</c> has <c>a:not(.btn):not(.card):not([aria-disabled="true"]):not(.link--disabled):hover</c> (0,5,1) and its
/// <c>:active</c> twin (0,4,1), both <c>color: var(--primary)</c> - in EVERY theme, so a hovered active pill (white on --primary)
/// also turned its text --primary on --primary, and in the dark theme a hovered inactive pill shows --primary on --surface-soft (4.3:1).
///
/// Fix (site.css, next to the dark link rules; calendar.css and components.css stay untouched): a dark rule per state, with the
/// colour <c>!important</c> (the only way past a (0,5,1) rule that lives in a file this change may not edit), and for the active pill
/// the background and the colour in ONE rule. The active pill's background in the dark theme is <c>--primary-strong</c>, not
/// <c>--primary</c>: white on the dark theme's own --primary (#5B9BD5) is only 3.0:1, while --primary-strong (#2A5A8F) with white is
/// the pair the calendar annotation styles already use (about 6.9:1 in both themes). Light theme: only the hovered / pressed ACTIVE
/// pill needs a guard (its base colours are fine, 11.5:1 measured).
///
/// The Admin Tabs preview copies the markup with <c>&lt;span&gt;</c> pills (never an anchor, so the link rules never touched them) and
/// its own <c>.cal-tab--active { background: var(--primary) }</c> (0,1,0): the global dark rule out-ranks that background too, so the
/// preview matches the calendar it previews.
///
/// CSS text pinned here (no browser); the computed colours are the Phase B plan of the report.
/// </summary>
public class CalTabDarkThemeTests
{
    private const string Dark = ":root[data-theme=\"dark\"]";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string SiteCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css"));

    private static string ComponentsCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "components.css"));

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    private static string ShiftsPage => CssTestHelpers.ReadRepoFile("Pages", "Calendar", "Shifts.cshtml");

    private static string AdminTabsPage => CssTestHelpers.ReadRepoFile("Pages", "Admin", "Organization", "Tabs", "Index.cshtml");

    private static string Normalise(string selector) => Regex.Replace(selector.Trim(), @"\s+", " ");

    /// <summary>The rules whose selector list contains <paramref name="selector"/> exactly: (position in the text, declarations).</summary>
    private static List<(int At, string Body)> Rules(string css, string selector)
    {
        var found = new List<(int, string)>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            if (m.Groups["sel"].Value.Split(',').Select(Normalise).Contains(selector))
                found.Add((m.Index, m.Groups["body"].Value));
        }
        return found;
    }

    private static (int At, string Body) Rule(string css, string selector)
    {
        var rules = Rules(css, selector);
        rules.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        return rules[^1];
    }

    private static string? Declaration(string body, string property)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        return m.Success ? Regex.Replace(m.Groups["v"].Value.Trim(), @"\s+", " ") : null;
    }

    private static string Block(string selectorStart)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(selectorStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, selectorStart);
        var open = tokens.IndexOf('{', start);
        return tokens[open..tokens.IndexOf("\n}", open, StringComparison.Ordinal)];
    }

    private static string TokenValue(string block, string name)
    {
        var m = Regex.Match(block, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(#[0-9A-Fa-f]{6})\s*;");
        m.Success.Should().BeTrue($"{name} must be a #RRGGBB in the theme block");
        return m.Groups[1].Value;
    }

    private static string TokenName(string value)
    {
        var m = Regex.Match(value, @"^var\((--[a-z0-9-]+)\)\s*(?:!important)?$");
        m.Success.Should().BeTrue($"'{value}' must be a bare theme token, so it follows the theme");
        return m.Groups[1].Value;
    }

    private static double Luminance(string hex)
    {
        double Channel(int shift)
        {
            var c = int.Parse(hex.AsSpan(1 + shift, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(2) + 0.0722 * Channel(4);
    }

    private static double Contrast(string a, string b)
    {
        var (hi, lo) = (Math.Max(Luminance(a), Luminance(b)), Math.Min(Luminance(a), Luminance(b)));
        return (hi + 0.05) / (lo + 0.05);
    }

    /// <summary>CSS specificity (ids, classes + attributes + pseudo-classes, types) of one simple selector; :not(x) counts as x.</summary>
    private static (int A, int B, int C) Specificity(string selector)
    {
        var s = Regex.Replace(selector, @":not\(([^()]*)\)", "$1");
        var b = 0;
        b += Regex.Matches(s, @"\[[^\]]*\]").Count;
        s = Regex.Replace(s, @"\[[^\]]*\]", "");
        var a = Regex.Matches(s, @"#[\w-]+").Count;
        s = Regex.Replace(s, @"#[\w-]+", "");
        b += Regex.Matches(s, @"\.[\w-]+").Count;
        s = Regex.Replace(s, @"\.[\w-]+", "");
        var c = Regex.Matches(s, @"::[\w-]+").Count;
        s = Regex.Replace(s, @"::[\w-]+", "");
        b += Regex.Matches(s, @":[\w-]+").Count;
        s = Regex.Replace(s, @":[\w-]+", "");
        c += Regex.Matches(s, @"(?<![\w-])[a-zA-Z][\w-]*").Count;
        return (a, b, c);
    }

    private static bool Beats((int A, int B, int C) x, (int A, int B, int C) y) =>
        (x.A, x.B, x.C).CompareTo((y.A, y.B, y.C)) > 0;

    // ---- the rules ----------------------------------------------------------------------------------------------------------

    public static IEnumerable<object[]> InactiveStates() =>
        new[] { "", ":hover", ":active" }.Select(state => new object[] { Dark + " .cal-tab" + state });

    public static IEnumerable<object[]> ActiveStates() =>
        new[] { "", ":hover", ":active" }.Select(state => new object[] { Dark + " .cal-tab--active" + state });

    [Theory]
    [MemberData(nameof(InactiveStates))]
    public void InactivePill_InTheDarkTheme_HasItsOwnTextColour_InEveryState(string selector)
    {
        var body = Rule(SiteCss, selector).Body;

        Declaration(body, "color").Should().Be("var(--text) !important",
            "the pill is an anchor: the dark link rules (0,2,1) and components.css's :hover (0,5,1) / :active (0,4,1) would win over a plain colour");
    }

    [Theory]
    [MemberData(nameof(ActiveStates))]
    public void ActivePill_InTheDarkTheme_PairsItsBackgroundWithItsColour_InEveryState(string selector)
    {
        var body = Rule(SiteCss, selector).Body;

        Declaration(body, "background").Should().Be("var(--primary-strong)",
            "white on the dark theme's own --primary is only 3:1; --primary-strong is the dark-mode surface that carries white text");
        Declaration(body, "color").Should().Be("var(--primary-contrast) !important", "the pair lives in ONE rule, and the colour must win over the link rules");
    }

    [Fact]
    public void ActiveRules_ComeAfterTheInactiveOnes_SoTheirTieOnSpecificityGoesToThePillThatIsActive()
    {
        var css = SiteCss;
        foreach (var state in new[] { "", ":hover", ":active" })
        {
            var inactive = Rule(css, Dark + " .cal-tab" + state).At;
            var active = Rule(css, Dark + " .cal-tab--active" + state).At;
            active.Should().BeGreaterThan(inactive,
                $"'.cal-tab--active{state}' and '.cal-tab{state}' have the same specificity and both colours are !important: the later one wins");
        }
    }

    [Fact]
    public void TheThreeInactiveStates_AndTheThreeActiveStates_AreOneRuleEach_OfEqualSpecificityPerState()
    {
        // The tie above is only a tie if the rest, hover and active selectors of the two families have the same weight.
        foreach (var state in new[] { "", ":hover", ":active" })
            Specificity(Dark + " .cal-tab" + state).Should().Be(Specificity(Dark + " .cal-tab--active" + state));
    }

    [Fact]
    public void AtRest_TheDarkPillRules_OutRankTheDarkAnchorRule_BySpecificityAlone()
    {
        Specificity(Dark + " a").Should().Be((0, 2, 1), "the rule that caused F-1");
        Beats(Specificity(Dark + " .cal-tab"), Specificity(Dark + " a")).Should().BeTrue();
        Beats(Specificity(Dark + " .cal-tab--active"), Specificity(Dark + " a")).Should().BeTrue();
        // hover / pressed states do not rely on specificity (components.css out-ranks them): they carry !important, asserted above
    }

    [Fact]
    public void TheRulesThatForceTheImportantColour_AreReal_ComponentsCssHasThemOnTheAnchorStates()
    {
        // The reason for !important: these exist, set the colour, and out-rank any plain declaration of a (0,3,0) rule.
        var hover = Rule(ComponentsCss, "a:not(.btn):not(.card):not([aria-disabled=\"true\"]):not(.link--disabled):hover").Body;
        var active = Rule(ComponentsCss, "a:not(.btn):not(.card):not([aria-disabled=\"true\"]):active").Body;

        Declaration(hover, "color").Should().NotBeNull();
        Declaration(active, "color").Should().NotBeNull();
        Specificity("a:not(.btn):not(.card):not([aria-disabled=\"true\"]):not(.link--disabled):hover").Should().Be((0, 5, 1));
        Beats(Specificity("a:not(.btn):not(.card):not([aria-disabled=\"true\"]):not(.link--disabled):hover"), Specificity(Dark + " .cal-tab--active:hover"))
            .Should().BeTrue("so a plain colour in the dark rule could never win on hover");
    }

    // ---- contrast -----------------------------------------------------------------------------------------------------------

    private static string RuleBody(string css, string selector)
    {
        var m = Regex.Match(css, @"(?<![\w-])" + Regex.Escape(selector) + @"\s*\{(?<body>[^{}]*)\}");
        m.Success.Should().BeTrue($"'{selector}' must be styled");
        return m.Groups["body"].Value;
    }

    [Theory]
    [InlineData("shifts")]
    [InlineData("admin")]
    public void InactivePill_DarkTextOnItsOwnSurface_PassesAa(string surface)
    {
        // The surface the pill is painted with: read from the page that draws it (the Admin preview copies it).
        var page = surface == "shifts" ? ShiftsPage : AdminTabsPage;
        var background = TokenName(Declaration(RuleBody(page, ".cal-tab"), "background")!);
        var foreground = TokenName(Declaration(Rule(SiteCss, Dark + " .cal-tab").Body, "color")!);
        var dark = Block(Dark + " {");

        Contrast(TokenValue(dark, foreground), TokenValue(dark, background)).Should().BeGreaterThanOrEqualTo(4.5,
            $"the inactive pill's text ({foreground}) on {background} in the dark theme (measured before the fix: 4.28:1)");
    }

    [Fact]
    public void ActivePill_DarkPair_PassesAa()
    {
        var body = Rule(SiteCss, Dark + " .cal-tab--active").Body;
        var background = TokenName(Declaration(body, "background")!);
        var foreground = TokenName(Declaration(body, "color")!);
        var dark = Block(Dark + " {");

        Contrast(TokenValue(dark, foreground), TokenValue(dark, background)).Should().BeGreaterThanOrEqualTo(4.5,
            $"the active pill's text ({foreground}) on {background} in the dark theme (measured before the fix: 1.00:1)");

        // and the pair the pages declare for the active pill (background var(--primary)) is exactly the one that fails in the dark theme
        var pagePair = Declaration(RuleBody(ShiftsPage, ".cal-tab--active"), "background");
        pagePair.Should().Be("var(--primary)");
        Contrast(TokenValue(dark, "--primary-contrast"), TokenValue(dark, "--primary")).Should().BeLessThan(4.5,
            "that is why the dark rule uses --primary-strong instead of keeping the page's --primary");
    }

    [Fact]
    public void ActivePill_LightTheme_KeepsItsPair_AndItsHoverAndPressedText()
    {
        // Light: the page's pair (white on --primary) is fine; what broke was the :hover / :active text (--primary on --primary).
        var light = Block(":root {");
        Contrast(TokenValue(light, "--primary-contrast"), TokenValue(light, "--primary")).Should().BeGreaterThanOrEqualTo(4.5);

        foreach (var state in new[] { ":hover", ":active" })
        {
            var body = Rule(SiteCss, ".cal-tab--active" + state).Body;
            Declaration(body, "color").Should().Be("var(--primary-contrast) !important",
                "components.css turns an anchor's hovered / pressed text into --primary, which is also the active pill's background");
        }
    }

    [Fact]
    public void AdminTabsPreview_IsCoveredByTheSameGlobalRules()
    {
        // The preview's pills are spans with their own page-scoped copy of the pill rules; the dark rules sit in site.css, match by class
        // (not by element) and out-rank that copy's background, so the preview shows what the calendar shows.
        var page = AdminTabsPage;
        page.Should().Contain("<span class=\"cal-tab cal-tab--active\"", "the preview draws spans, which the anchor rules never touched");
        Declaration(RuleBody(page, ".cal-tab--active"), "background").Should().Be("var(--primary)");

        Beats(Specificity(Dark + " .cal-tab--active"), Specificity(".cal-tab--active")).Should().BeTrue(
            "the global dark background must win over the preview's own (0,1,0) copy");
        SiteCss.Should().Contain(Dark + " .cal-tab--active", "in the shared stylesheet, not in one page's <style>");
        ShiftsPage.Should().NotContain(Dark + " .cal-tab", "the rules are not duplicated per page");
        page.Should().NotContain(Dark + " .cal-tab");
    }
}
