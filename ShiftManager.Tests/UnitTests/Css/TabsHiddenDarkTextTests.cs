using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 lane-4 bug PB-1: on the Admin Tabs page a HIDDEN tab is meant to read as muted text in both themes. In the dark theme the
/// hidden preview pill (<c>.cal-tab--hidden</c>) and the hidden row's text (<c>.tab-row--hidden td</c>) were rgb(232,237,245), the normal
/// text colour, instead of the muted rgb(148,163,184); the dashed border, the badge and the note were muted.
///
/// Cause: two global dark rules out-rank the page's own muted colours, which are (0,1,0) and (0,1,1).
///  - <c>site.css</c> <c>:root[data-theme="dark"] .cal-tab { color: var(--text) !important }</c> (and its :hover / :active twins, (0,4,0)), the
///    F-1 rule that keeps the calendar pills readable. It is <c>!important</c>, so the pill needs an <c>!important</c> override of higher
///    specificity (an id: the preview strip is <c>#tabsPreviewStrip</c>, and the page may not repeat the global selector, see CalTabDarkThemeTests).
///  - <c>site.css</c> <c>:root[data-theme="dark"] td { color: var(--text) }</c> (0,2,1), and its system-dark twin
///    <c>:root:not([data-theme="light"]) td</c> inside <c>@media (prefers-color-scheme: dark)</c>, for the visitor whose page carries no data-theme.
///
/// Fix: dark-scoped overrides in the page's own <c>@section Styles</c> (not site.css, whose bundle stamp is untouched), for the manual
/// dark theme and for the system-dark case. CSS text and the contrast are pinned here (no browser).
/// </summary>
public class TabsHiddenDarkTextTests
{
    private const string Dark = ":root[data-theme=\"dark\"]";
    private const string SystemDark = ":root:not([data-theme=\"light\"])";
    private const string PillSelector = "#tabsPreviewStrip .cal-tab--hidden";
    private const string RowSelector = ".tab-row--hidden td";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string SiteCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css"));

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    /// <summary>The page's <c>@section Styles { &lt;style&gt;...&lt;/style&gt; }</c>, comments removed.</summary>
    private static string PageStyles
    {
        get
        {
            var page = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Organization", "Tabs", "Index.cshtml");
            var start = page.IndexOf("@section Styles", StringComparison.Ordinal);
            start.Should().BeGreaterThan(-1, "the page has its own styles section");
            var open = page.IndexOf("<style>", start, StringComparison.Ordinal);
            var close = page.IndexOf("</style>", open, StringComparison.Ordinal);
            // Razor writes a literal at-sign as two (the media query is "@@media" in the page, "@media" on the wire)
            return Strip(page[(open + "<style>".Length)..close]).Replace("@@", "@");
        }
    }

    private static string Normalise(string selector) => Regex.Replace(selector.Trim(), @"\s+", " ");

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

    /// <summary>The text between the braces of the <c>@media (prefers-color-scheme: dark)</c> block of <paramref name="css"/> that holds a rule
    /// for <paramref name="selector"/> (site.css has several such blocks).</summary>
    private static string SystemDarkBlock(string css, string selector)
    {
        var from = 0;
        while (true)
        {
            var at = css.IndexOf("@media (prefers-color-scheme: dark)", from, StringComparison.Ordinal);
            at.Should().BeGreaterThan(-1, $"a prefers-color-scheme: dark block with a rule for '{selector}' must exist");
            var open = css.IndexOf('{', at);
            var depth = 0;
            var close = -1;
            for (var i = open; i < css.Length && close < 0; i++)
            {
                if (css[i] == '{') depth++;
                else if (css[i] == '}' && --depth == 0) close = i;
            }
            close.Should().BeGreaterThan(open, "balanced braces in the system-dark block");
            var block = css[(open + 1)..close];
            if (Rules(block, selector).Count > 0) return block;
            from = close;
        }
    }

    private static (int A, int B, int C) Specificity(string selector)
    {
        var s = Regex.Replace(selector, @":not\(([^()]*)\)", "$1");
        var b = Regex.Matches(s, @"\[[^\]]*\]").Count;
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

    private static bool Beats((int A, int B, int C) x, (int A, int B, int C) y) => x.CompareTo(y) > 0;

    // ---- the rules ----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheLightRules_AreUntouched_AndStillMuted()
    {
        var styles = PageStyles;

        Declaration(Rule(styles, ".tab-row--hidden td").Body, "color").Should().Be("var(--text-muted)");
        Declaration(Rule(styles, ".cal-tab--hidden").Body, "color").Should().Be("var(--text-muted)");
    }

    [Fact]
    public void TheHiddenPill_HasADarkOverride_InTheMutedColour_OfHigherSpecificityThanTheGlobalImportantRule()
    {
        var body = Rule(PageStyles, Dark + " " + PillSelector).Body;

        Declaration(body, "color").Should().Be("var(--text-muted) !important",
            "the F-1 rule it has to beat is !important, so a plain colour could never win");
        foreach (var state in new[] { "", ":hover", ":active" })
            Beats(Specificity(Dark + " " + PillSelector), Specificity(Dark + " .cal-tab" + state)).Should().BeTrue(
                $"the global '.cal-tab{state}' rule is (0,3,0) / (0,4,0) and !important; the override wins on specificity (an id), not on source order");
    }

    [Fact]
    public void TheHiddenRowText_HasADarkOverride_InTheMutedColour_OfHigherSpecificityThanTheGlobalTdRule()
    {
        var body = Rule(PageStyles, Dark + " " + RowSelector).Body;

        Declaration(body, "color").Should().Be("var(--text-muted)");
        Beats(Specificity(Dark + " " + RowSelector), Specificity(Dark + " td")).Should().BeTrue("(0,3,1) over (0,2,1): independent of the order the sheets load in");
    }

    [Fact]
    public void TheSystemDarkVisitor_WithNoDataTheme_GetsTheSameOverrides()
    {
        var block = SystemDarkBlock(PageStyles, SystemDark + " " + RowSelector);

        Declaration(Rule(block, SystemDark + " " + RowSelector).Body, "color").Should().Be("var(--text-muted)");
        Declaration(Rule(block, SystemDark + " " + PillSelector).Body, "color").Should().Be("var(--text-muted) !important");
        Beats(Specificity(SystemDark + " " + RowSelector), Specificity(SystemDark + " td")).Should().BeTrue();
    }

    [Fact]
    public void TheCause_IsStillInSiteCss_SoTheOverridesAreNeeded()
    {
        var site = SiteCss;

        Declaration(Rule(site, Dark + " .cal-tab").Body, "color").Should().Be("var(--text) !important");
        Declaration(Rule(site, Dark + " td").Body, "color").Should().Be("var(--text)");
        Declaration(Rule(SystemDarkBlock(site, SystemDark + " td"), SystemDark + " td").Body, "color").Should().Be("var(--text)");
    }

    [Fact]
    public void ThePageDoesNotRepeatTheGlobalPillRules_ItOnlyOverridesTheHiddenPillByItsOwnStrip()
    {
        // CalTabDarkThemeTests: the dark pill rules live in site.css, not per page. The override is anchored on the preview strip's id.
        var page = CssTestHelpers.ReadRepoFile("Pages", "Admin", "Organization", "Tabs", "Index.cshtml");

        page.Should().NotContain(Dark + " .cal-tab");
        PageStyles.Should().Contain(Dark + " #tabsPreviewStrip .cal-tab--hidden");
        page.Should().Contain("id=\"tabsPreviewStrip\"", "the override is anchored on this id");
    }

    // ---- contrast, with the real tokens -------------------------------------------------------------------------------------

    private static string Block(string selectorStart)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(selectorStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, selectorStart);
        var open = tokens.IndexOf('{', start);
        var closer = selectorStart.StartsWith(' ') ? "\n  }" : "\n}"; // the system-dark block is indented inside its @media
        return tokens[open..tokens.IndexOf(closer, open, StringComparison.Ordinal)];
    }

    private static string TokenValue(string block, string name)
    {
        var m = Regex.Match(block, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(#[0-9A-Fa-f]{6})\s*;");
        m.Success.Should().BeTrue($"{name} must be a #RRGGBB in the theme block");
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

    [Theory]
    [InlineData("--surface")]
    [InlineData("--surface-soft")]
    [InlineData("--bg")]
    public void TheMutedText_InTheDarkTheme_PassesAa_OnEverySurfaceTheHiddenTabSitsOn(string surface)
    {
        // The pill is transparent (the section's surface shows through); the row's cells sit on the card, a striped row or the page.
        // The tokens the override uses are the ones the light rule uses, so its measured 4.52 (pill) / 4.76 (badge) cannot drop.
        var light = Block(":root {");
        var dark = Block(Dark + " {");
        var systemDark = Block("  " + SystemDark + " {");

        var onDark = Contrast(TokenValue(dark, "--text-muted"), TokenValue(dark, surface));
        var onSystemDark = Contrast(TokenValue(systemDark, "--text-muted"), TokenValue(systemDark, surface));
        var onLight = Contrast(TokenValue(light, "--text-muted"), TokenValue(light, surface));

        onDark.Should().BeGreaterThanOrEqualTo(4.5, $"--text-muted on {surface}, manual dark theme");
        onSystemDark.Should().BeGreaterThanOrEqualTo(4.5, $"--text-muted on {surface}, system dark");
        onDark.Should().BeGreaterThanOrEqualTo(Math.Min(onLight, 4.52), "the dark theme must not read worse than the light one (4.52 measured on the pill)");
    }
}
