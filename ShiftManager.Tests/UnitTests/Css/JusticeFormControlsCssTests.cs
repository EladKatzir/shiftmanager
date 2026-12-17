using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Batch B5 (found by the dark-theme screenshots and the e2e WCAG probe of the real-browser check): the Apply buttons of the Justice period, custom-range,
/// compare and scope forms (<c>justice-tabs.css</c>) the drawer's close button, the candidate view's back button and the calendar toolbar's trigger (<c>justice-panel.css</c>) are
/// <c>&lt;button class="... btn btn-ghost ..."&gt;</c>. The global <c>.btn</c> / <c>.btn-ghost</c> rules set no text colour, so a <c>&lt;button&gt;</c> takes the
/// browser's black <c>ButtonText</c>: black on the dark surface (the close glyph measured 1.66:1). Each of them has to state its own theme-token text colour
/// (the css text-contrast rule: every coloured control states its text colour).
/// </summary>
public class JusticeFormControlsCssTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    [Theory]
    [InlineData("justice-tabs.css", ".justice-form__apply")]
    [InlineData("justice-panel.css", ".justice-drawer__close")]
    [InlineData("justice-panel.css", ".justice-candidates__back")]
    [InlineData("justice-panel.css", ".cal-toolbar__justice-trigger")]
    public void TheButtons_StateTheirOwnTextColour_FromAThemeToken(string file, string selector)
    {
        var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", file), "");

        var colours = new List<string>();
        foreach (Match rule in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = rule.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (!selectors.Any(s => s.EndsWith(selector, StringComparison.Ordinal)))
                continue;
            var colour = Regex.Match(rule.Groups["body"].Value, @"(?<![\w-])color\s*:\s*(?<v>[^;]+)");
            if (colour.Success)
                colours.Add(colour.Groups["v"].Value.Trim());
        }

        colours.Should().NotBeEmpty("a <button> with no colour rule is black on the dark theme's surface");
        colours.Should().OnlyContain(c => c.StartsWith("var(--", StringComparison.Ordinal), "the colour comes from the theme, not from a literal");
    }

    /// <summary>
    /// Review round 1 (M1): the "<- All desks" link of a desk page carries a literal arrow (plan 5.1). Like the period arrows (mirrored by the rule above them in
    /// the same stylesheet), it has to point the reading direction in Hebrew, so the arrow span is mirrored under <c>[dir="rtl"]</c>.
    /// </summary>
    [Fact]
    public void TheAllDesksArrow_IsMirroredInRtl_LikeThePeriodArrows()
    {
        var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice-tabs.css"), "");
        const string selector = "[dir=\"rtl\"] .justice-desk-back > span[aria-hidden=\"true\"]";

        var declarations = new List<string>();
        foreach (Match rule in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = rule.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (selectors.Contains(selector))
                declarations.AddRange(rule.Groups["body"].Value.Split(';').Select(d => Regex.Replace(d.Trim(), @"\s+", " ")).Where(d => d.Length > 0));
        }

        declarations.Should().Contain("transform: scaleX(-1)").And.Contain("display: inline-block", "a transform needs a box; an inline span ignores it");
    }

    /// <summary>
    /// The desk / molecule name links of the rows. The dark theme paints every anchor with <c>:root[data-theme="dark"] a { color: var(--primary) }</c>
    /// (specificity 0,2,1), which is 4.28:1 on a dark row surface (found by the B5 e2e probe), so these three selectors keep the text colour with
    /// <c>!important</c>: nothing weaker than that can beat the anchor rule.
    /// </summary>
    [Fact]
    public void TheNameLinksOfTheRows_KeepTheTextColour_WithImportant_AgainstTheDarkThemesAnchorRule()
    {
        var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice-tabs.css"), "");
        var wanted = new[] { ".fair-name a", ".fair-crow__name a", ".fair-crow__l1 a" };

        var found = new Dictionary<string, string>();
        foreach (Match rule in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = rule.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " ")).ToList();
            var colour = Regex.Match(rule.Groups["body"].Value, @"(?<![\w-])color\s*:\s*(?<v>[^;]+)");
            if (!colour.Success) continue;
            foreach (var selector in wanted.Where(selectors.Contains))
                found[selector] = Regex.Replace(colour.Groups["v"].Value.Trim(), @"\s+", " ");
        }

        found.Keys.Should().BeEquivalentTo(wanted, "each name link selector must carry a colour rule");
        found.Values.Should().OnlyContain(v => v == "var(--text) !important");
    }
}
