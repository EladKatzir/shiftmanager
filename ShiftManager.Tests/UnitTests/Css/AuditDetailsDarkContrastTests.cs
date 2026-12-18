using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// PT-26 (B3): the Details block of the two audit pages follows the theme. The old <c>.details-pre</c> had <c>background: white</c> and no text colour
/// of its own, so in the dark theme the light page text sat on a white box. The new Field / Before / After table and the bulk-count list are built the
/// same way: design tokens only (no hex, no <c>white</c>, no <c>rgb()</c>), and every coloured surface sets its OWN text colour (a surface that
/// inherits its text colour is the dark-on-dark bug class of this repository). Both pages carry their own copy of the rules (inline
/// <c>@section Styles</c>, never <c>components.css</c>), so both are read.
/// </summary>
public sealed class AuditDetailsDarkContrastTests
{
    private static readonly string[][] Pages =
    {
        new[] { "Pages", "Admin", "AuditLog.cshtml" },
        new[] { "Pages", "Owner", "Hub", "AuditSearch.cshtml" },
    };

    private static readonly string[] ColourProperties =
    {
        "color", "background", "background-color", "border", "border-color", "border-top", "border-bottom", "border-inline-start", "border-inline-end",
        "outline", "outline-color", "box-shadow",
    };

    private static readonly Regex Literal = new(@"#[0-9a-fA-F]{3,8}\b|\b(white|black|rgba?|hsla?|gray|grey|red|blue|green)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex TokenRef = new(@"var\((--[a-z0-9-]+)", RegexOptions.Compiled);

    private static List<CssRule> RulesOf(string[] page)
        => CssRuleReader.ParseStyleBlocks(CssTestHelpers.ReadRepoFile(page));

    private static double Luminance(string hex)
    {
        double Channel(int start)
        {
            var c = int.Parse(hex.AsSpan(start, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(1) + 0.7152 * Channel(3) + 0.0722 * Channel(5);
    }

    private static double Contrast(string a, string b)
    {
        var (la, lb) = (Luminance(a), Luminance(b));
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double ContrastOf(string textValue, string backgroundValue, bool dark)
    {
        var tokens = CssColor.Tokens(dark);
        return Contrast(CssColor.Resolve(textValue, tokens), CssColor.Resolve(backgroundValue, tokens));
    }

    [Fact]
    public void TheDetailsPreBlock_FollowsTheTheme_OnBothPages_AndStaysReadable()
    {
        foreach (var page in Pages)
        {
            var rule = RulesOf(page).Where(r => r.Selector == ".details-pre" && r.AtContext.Length == 0).Should().ContainSingle($"{string.Join('/', page)} styles .details-pre once").Subject;

            rule.Get("background").Should().Be("var(--surface)", $"{page[^1]}: a white box on the dark theme hid the text");
            rule.Get("color").Should().Be("var(--text)", $"{page[^1]}: the block sets its own text colour");

            // The block sits INSIDE the details row: on the row's own surface only a border would separate them (review of B3).
            var detailsRow = RulesOf(page).Where(r => r.Selector == ".audit-table tbody tr.details-row" && r.AtContext.Length == 0).Should().ContainSingle().Subject;
            rule.Get("background").Should().NotBe(detailsRow.Get("background"), $"{page[^1]}: the pre block must not be painted with the colour of the row it sits in");
            foreach (var dark in new[] { false, true })
                ContrastOf(rule.Get("color")!, rule.Get("background")!, dark).Should().BeGreaterThanOrEqualTo(7.0, $"{page[^1]} {(dark ? "dark" : "light")} theme");
        }
    }

    [Fact]
    public void TheSmallScreenPaddingRule_NeverReachesTheCellsOfTheNestedChangeTable()
    {
        // `.audit-table th, .audit-table td { padding }` inside @media (max-width: 768px) is a descendant rule: it also hit the nested change table's cells
        // and (it comes later) overrode their compact padding. The rule must name the page's OWN cells with child combinators.
        foreach (var page in Pages)
        {
            var smallScreen = RulesOf(page)
                .Where(r => r.AtContext.Contains("max-width: 768px", StringComparison.Ordinal) && r.Selector.StartsWith(".audit-table", StringComparison.Ordinal) && r.Has("padding"))
                .ToList();

            smallScreen.Select(r => r.Selector).Should().Contain(s => s.EndsWith(" th", StringComparison.Ordinal) || s.EndsWith("> th", StringComparison.Ordinal), $"{page[^1]} pads the header cells on a small screen")
                .And.Contain(s => s.EndsWith(" td", StringComparison.Ordinal) || s.EndsWith("> td", StringComparison.Ordinal), $"{page[^1]} pads the body cells on a small screen");
            foreach (var rule in smallScreen)
                rule.Selector.Should().Contain(">", $"{page[^1]}: '{rule.Selector}' is a descendant selector and would also match the nested .audit-change-table cells");
        }
    }

    [Fact]
    public void TheChangeTableAndTheBulkList_UseTokensOnly_SetTheirOwnTextColour_AndAreReadableInBothThemes()
    {
        foreach (var page in Pages)
        {
            var name = page[^1];
            var rules = RulesOf(page)
                .Where(r => r.Selector.Contains(".audit-change-table", StringComparison.Ordinal)
                            || r.Selector.Contains(".audit-bulk-counts", StringComparison.Ordinal)
                            || r.Selector.Contains(".audit-bulk-empty", StringComparison.Ordinal)
                            || r.Selector.Contains(".audit-change-truncated", StringComparison.Ordinal)
                            || r.Selector.Contains(".audit-change-empty", StringComparison.Ordinal))
                .ToList();

            rules.Select(r => r.Selector).Should().Contain(".audit-change-table", $"{name} styles the table")
                .And.Contain(".audit-change-table th").And.Contain(".audit-change-table td")
                .And.Contain(".audit-bulk-counts").And.Contain(".audit-bulk-empty").And.Contain(".audit-change-truncated").And.Contain(".audit-change-empty");

            foreach (var rule in rules)
            {
                foreach (var d in rule.Declarations.Where(d => ColourProperties.Contains(d.Property)))
                {
                    Literal.IsMatch(d.Value).Should().BeFalse($"{name} {rule.Selector} {d.Property}: '{d.Value}' must be a design token, not a literal colour");
                    foreach (Match token in TokenRef.Matches(d.Value))
                    {
                        CssColor.Tokens(false).Should().ContainKey(token.Groups[1].Value, $"{name} {rule.Selector} uses a token that exists");
                        CssColor.Tokens(true).Should().ContainKey(token.Groups[1].Value);
                    }
                }

                var background = rule.Get("background") ?? rule.Get("background-color");
                if (background != null)
                {
                    rule.Get("color").Should().NotBeNull($"{name} {rule.Selector} paints a background, so it sets its own text colour");
                    foreach (var dark in new[] { false, true })
                        ContrastOf(rule.Get("color")!, background, dark).Should().BeGreaterThanOrEqualTo(4.5, $"{name} {rule.Selector} {(dark ? "dark" : "light")} theme");
                }
            }

            // The "no value" dash sits on the table surface: its muted colour must still be readable there.
            var table = rules.Single(r => r.Selector == ".audit-change-table");
            var empty = rules.Single(r => r.Selector == ".audit-change-empty");
            table.Get("background").Should().NotBeNull($"{name}: the table paints the surface its cells sit on");
            foreach (var dark in new[] { false, true })
                ContrastOf(empty.Get("color")!, table.Get("background")!, dark).Should().BeGreaterThanOrEqualTo(4.5, $"{name} dash on the table surface, {(dark ? "dark" : "light")} theme");
        }
    }

    [Fact]
    public void TheActionBadge_IsAnOpaqueTokenSurface_WithItsOwnText_ReadableInBothThemes()
    {
        // Found by the combined-build browser run: the badge was white text on a gradient from --accent to --primary. The light blue ends of that
        // gradient gave 2.96:1 in the light theme and 1.74:1 in the dark theme (all 27 labels on both pages). It now uses the same opaque tokens as the
        // qualification chip: a soft surface, the page text colour and a border.
        foreach (var page in Pages)
        {
            var name = page[^1];
            var rule = RulesOf(page).Where(r => r.Selector == ".action-badge" && r.AtContext.Length == 0).Should().ContainSingle($"{name} styles .action-badge once").Subject;

            var background = rule.Get("background");
            background.Should().NotBeNull();
            background!.Should().NotContain("gradient", $"{name}: a gradient has no single background to measure the text against");
            rule.Get("color").Should().NotBeNull($"{name}: the badge sets its own text colour");
            Literal.IsMatch(background).Should().BeFalse($"{name}: the background is a design token");
            Literal.IsMatch(rule.Get("color")!).Should().BeFalse($"{name}: the text colour is a design token");
            foreach (var dark in new[] { false, true })
                ContrastOf(rule.Get("color")!, background, dark).Should().BeGreaterThanOrEqualTo(4.5, $"{name} action badge, {(dark ? "dark" : "light")} theme");
        }
    }
}
