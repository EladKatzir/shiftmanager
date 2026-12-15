using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// PT-20 browser-check defects on <c>/Owner/Hub/SidebarRules</c>, both contrast, both fixed in the page's own stylesheet
/// (<c>sidebar-rules.css</c>; <c>calendar.css</c> and <c>components.css</c> stay untouched):
///
/// <list type="bullet">
/// <item><b>F-1 (dark theme).</b> The "New rule" link is <c>&lt;a class="btn btn--primary btn--sm"&gt;</c>. <c>site.css</c> has
/// <c>:root[data-theme="dark"] a { color: var(--primary) }</c> (0,2,1) and an <c>a:hover</c> twin (0,3,1); both out-rank
/// <c>.btn--primary</c> (0,1,0), so the label was --primary on --primary (1.00:1, a blank blue rectangle). The page's "Save" button
/// has the same pair in the dark theme: white on --primary (#5B9BD5) is only 2.96:1. Fix: inside <c>.sr</c> and the dark theme the
/// primary button is <c>--primary-strong</c> (the dark-mode surface for white text, 7.1:1) with <c>--primary-contrast</c> text, in ONE
/// rule per state (rest, hover, active), the colour <c>!important</c> as in the .cal-tab fix.</item>
/// <item><b>F-2 (light theme).</b> The "Partly hideable" badge is <c>.badge--warning</c>: --warning (#D4A017) on --warning-soft
/// (#FFF3CD) = 2.14:1. Fix: inside <c>.sr</c> the text is <c>--text</c> (14.9:1 light, 10.3:1 dark) on the badge's own soft background.
/// The "Always shown" note and the route captions (--text-muted on the depth-0 rows' --surface-soft = 4.31:1 light) become --text on
/// those header rows.</item>
/// </list>
///
/// CSS text and token values pinned here (no browser); the computed colours are the report's Phase B plan.
/// </summary>
public class SidebarRulesContrastTests
{
    private const string Dark = ":root[data-theme=\"dark\"]";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string RulesCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "sidebar-rules.css"));

    private static string SiteCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css"));

    private static string ComponentsCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "components.css"));

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    private static string Editor => CssTestHelpers.ReadRepoFile("Pages", "Owner", "Hub", "_SidebarRulesEditor.cshtml");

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

    private static string Body(string css, string selector)
    {
        var rules = Rules(css, selector);
        rules.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        return rules[^1].Body;
    }

    private static string? Declaration(string body, string property)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        return m.Success ? Regex.Replace(m.Groups["v"].Value.Trim(), @"\s+", " ") : null;
    }

    private static string TokenBlock(bool dark)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(dark ? Dark + " {" : ":root {", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1);
        var open = tokens.IndexOf('{', start);
        return tokens[open..tokens.IndexOf("\n}", open, StringComparison.Ordinal)];
    }

    private static string TokenValue(bool dark, string name)
    {
        var m = Regex.Match(TokenBlock(dark), @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(#[0-9A-Fa-f]{6})\s*;");
        m.Success.Should().BeTrue($"{name} must be a #RRGGBB in the {(dark ? "dark" : "light")} theme block");
        return m.Groups[1].Value;
    }

    /// <summary>The token a declaration value names; the value must be a bare token (so it follows the theme), with or without !important.</summary>
    private static string TokenName(string? value)
    {
        value.Should().NotBeNull("the property must be declared");
        var m = Regex.Match(value!, @"^var\((--[a-z0-9-]+)\)\s*(?:!important)?$");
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

    private static double Contrast(bool dark, string foregroundToken, string backgroundToken) =>
        Contrast(TokenValue(dark, foregroundToken), TokenValue(dark, backgroundToken));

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

    private static bool Beats((int A, int B, int C) x, (int A, int B, int C) y) => x.CompareTo(y) > 0;

    // ---- the cause (what the browser measured) -----------------------------------------------------------------------------

    [Fact]
    public void TheCauses_AreReal_TheDarkAnchorRuleOutranksThePrimaryButton_AndTheBadgePairFailsInLight()
    {
        Specificity(Dark + " a").Should().Be((0, 2, 1));
        Specificity(Dark + " a:hover").Should().Be((0, 3, 1));
        Beats(Specificity(Dark + " a"), Specificity(".btn--primary")).Should().BeTrue("so the plain .btn--primary colour never reached the link");
        Declaration(Body(SiteCss, Dark + " a"), "color").Should().Be("var(--primary)", "which is also the button's background: 1.00:1");

        Contrast(true, "--primary-contrast", "--primary").Should().BeLessThan(4.5, "white on the dark theme's own --primary (Save button) is 2.96:1");

        Declaration(Body(ComponentsCss, ".badge--warning"), "color").Should().Be("var(--warning)");
        Declaration(Body(ComponentsCss, ".badge--warning"), "background-color").Should().Be("var(--warning-soft)");
        Contrast(false, "--warning", "--warning-soft").Should().BeLessThan(4.5, "measured 2.14:1 in the light theme");
    }

    [Fact]
    public void TheNewRuleLink_IsAnAnchorInsideTheEditorRoot_AndTheSaveButtonSitsInTheSameRoot()
    {
        var editor = Editor;
        editor.Should().Contain("<div id=\"sidebarRulesEditor\" class=\"sr\"", "the page's own wrapper is the scope of every fix below");
        editor.Should().Contain("<a class=\"btn btn--primary btn--sm\" asp-page=\"/Owner/Hub/SidebarRules\">", "an anchor: the dark link rules apply to it");
        editor.Should().Contain("<button type=\"submit\" class=\"btn btn--primary\">", "the Save button has the same dark pair");
        editor.Should().Contain("class=\"badge badge--warning\" data-partly-hideable");
    }

    // ---- F-1: the primary button in the dark theme ------------------------------------------------------------------------------

    public static IEnumerable<object[]> ButtonStates() =>
        new[] { "", ":hover", ":active" }.Select(state => new object[] { Dark + " .sr .btn--primary" + state });

    [Theory]
    [MemberData(nameof(ButtonStates))]
    public void DarkPrimaryButton_InsideTheEditor_PairsItsSurfaceWithItsText_InEveryState(string selector)
    {
        var body = Body(RulesCss, selector);

        Declaration(body, "background-color").Should().Be("var(--primary-strong)", "white on the dark --primary is 2.96:1; --primary-strong is the dark-mode surface for white text");
        Declaration(body, "color").Should().Be("var(--primary-contrast) !important",
            "the label must win over the dark anchor rule (0,2,1) and its :hover twin (0,3,1), and the pair lives in one rule");
        Declaration(body, "border-color").Should().Be("var(--primary-strong)", "the border follows the surface, so hover does not show a lighter ring");
    }

    [Theory]
    [MemberData(nameof(ButtonStates))]
    public void DarkPrimaryButton_Pair_PassesAa_AndOutranksTheDarkLinkRules(string selector)
    {
        var body = Body(RulesCss, selector);
        var background = TokenName(Declaration(body, "background-color"));
        var foreground = TokenName(Declaration(body, "color"));

        Contrast(true, foreground, background).Should().BeGreaterThanOrEqualTo(4.5, $"{foreground} on {background} in the dark theme (measured before the fix: 1.00:1 link, 2.96:1 button)");

        var state = selector.EndsWith(":hover", StringComparison.Ordinal) ? ":hover" : "";
        var darkLink = Specificity(Dark + " a" + state);
        Beats(Specificity(selector), darkLink).Should().BeTrue("the colour is also !important, but the rule must not depend on that alone for the background and the rest state");
    }

    [Fact]
    public void LightPrimaryButton_KeepsItsPair_RestAndHover_AndNeedsNoOverride()
    {
        Declaration(Body(ComponentsCss, ".btn--primary"), "background-color").Should().Be("var(--primary)");
        Declaration(Body(ComponentsCss, ".btn--primary"), "color").Should().Be("var(--primary-contrast)");
        Declaration(Body(ComponentsCss, ".btn--primary:hover:not(:disabled)"), "background-color").Should().Be("var(--primary-hover)");

        Contrast(false, "--primary-contrast", "--primary").Should().BeGreaterThanOrEqualTo(4.5, "11.5:1 at rest");
        Contrast(false, "--primary-contrast", "--primary-hover").Should().BeGreaterThanOrEqualTo(4.5, "9.0:1 hovered");
        Rules(RulesCss, ".sr .btn--primary").Should().BeEmpty("the light theme is not touched: there is no unscoped override of the primary button");
    }

    // ---- F-2: the "Partly hideable" badge, and the captions on the header rows --------------------------------------------------

    [Fact]
    public void PartlyHideableBadge_HasItsOwnTextColour_InsideTheEditor_AndOutranksTheBadgeRule()
    {
        var body = Body(RulesCss, ".sr .badge--warning");

        Declaration(body, "color").Should().Be("var(--text)", "a bare token, so the text follows the theme");
        Beats(Specificity(".sr .badge--warning"), Specificity(".badge--warning")).Should().BeTrue();
        // no other stylesheet colours .badge--warning with more weight than (0,1,0), so the plain scoped rule is enough in both themes
        foreach (var css in new[] { SiteCss, ComponentsCss })
            Rules(css, Dark + " .badge--warning").Should().BeEmpty("there is no dark badge override to out-rank");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PartlyHideableBadge_Text_PassesAa_OnTheBadgeSurface_InBothThemes(bool dark)
    {
        var foreground = TokenName(Declaration(Body(RulesCss, ".sr .badge--warning"), "color"));
        var background = TokenName(Declaration(Body(ComponentsCss, ".badge--warning"), "background-color"));

        Contrast(dark, foreground, background).Should().BeGreaterThanOrEqualTo(4.5,
            $"{foreground} on {background} in the {(dark ? "dark" : "light")} theme (measured before the fix: 2.14:1 light)");
    }

    [Fact]
    public void TheHeaderRowCaptions_UseTheFullTextColour_BecauseMutedOnTheSoftSurfaceIsANearMiss()
    {
        Contrast(false, "--text-muted", "--surface-soft").Should().BeLessThan(4.5, "4.31:1 measured on the depth-0 rows in the light theme");

        foreach (var caption in new[] { ".sr-row__route", ".sr-row__note" })
        {
            var selector = ".sr-row[data-depth=\"0\"] " + caption;
            Declaration(Body(RulesCss, selector), "color").Should().Be("var(--text)", $"'{caption}' on the --surface-soft header rows");
        }
        Declaration(Body(RulesCss, ".sr-row[data-depth=\"0\"]"), "background").Should().Be("var(--surface-soft)", "the surface the captions sit on");
    }

    [Theory]
    [InlineData(".sr-row__route", false)]
    [InlineData(".sr-row__route", true)]
    [InlineData(".sr-row__note", false)]
    [InlineData(".sr-row__note", true)]
    public void TheCaptions_PassAa_OnEveryRowSurface_InBothThemes(string caption, bool dark)
    {
        // depth 1 and 2 rows sit on the tree's --surface; depth 0 rows on --surface-soft, where the caption has its own colour.
        var onSurface = TokenName(Declaration(Body(RulesCss, caption), "color"));
        Contrast(dark, onSurface, "--surface").Should().BeGreaterThanOrEqualTo(4.5, $"{caption} on --surface");

        var onSoft = TokenName(Declaration(Body(RulesCss, ".sr-row[data-depth=\"0\"] " + caption), "color"));
        Contrast(dark, onSoft, "--surface-soft").Should().BeGreaterThanOrEqualTo(4.5, $"{caption} on the --surface-soft header rows");
        Beats(Specificity(".sr-row[data-depth=\"0\"] " + caption), Specificity(caption)).Should().BeTrue();
    }
}
