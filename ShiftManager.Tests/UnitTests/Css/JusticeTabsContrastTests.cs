using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Batch B2, plan 10 section 5.4: the colours of the shared Justice renderer (<c>justice-tabs.css</c>) pass WCAG AA in the light AND the
/// dark theme. Nine foreground / background pairs, each in both themes (18 cases): seven TEXT pairs at 4.5:1 (body text on the
/// table, the muted text of grey rows, the locked-row text, the over chip, the under chip, a tinted breakdown cell, the compare
/// change) and two NON-TEXT pairs at 3:1 (the bar fill and the average tick against the row background).
/// B6 (plan 7.7) adds three TEXT pairs from the drawer's stylesheet (<c>justice-panel.css</c>), the colours the B5 e2e probe found wrong on the
/// dark surface and B5 fixed: the "where to focus" deficit pill against its own soft background, the drawer's close button against the
/// surface it sits on (the header's soft surface, and the drawer surface behind it), and the candidates view's back button against the
/// drawer surface. Twelve pairs, 24 cases; each pair names the stylesheet its selectors live in.
///
/// Built with the same AA helpers as <c>JusticeLockedRowDimTests</c> (copied, not shared: that test file is not touched): the
/// declarations of a rule are read from the stylesheet text, every <c>var(--token)</c> is resolved from tokens.css for the theme, and the
/// ratio is the WCAG relative-luminance one. The stylesheet never restates a colour per theme, so one rule serves both themes and the
/// numbers differ only through the tokens. The pairs name the exact selectors the stylesheet must carry; a renamed selector fails
/// here with "must declare" instead of passing silently.
/// </summary>
public class JusticeTabsContrastTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private const string TabsSheet = "justice-tabs.css";

    private const string PanelSheet = "justice-panel.css";

    private static string Css(string stylesheet) => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", stylesheet), "");

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    // ---- CSS text helpers (same shape as JusticeLockedRowDimTests) ---------------------------------------------------------

    private static Dictionary<string, string> Decls(string css, string selector)
    {
        var merged = new Dictionary<string, string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = m.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (!selectors.Contains(selector))
                continue;
            foreach (var part in m.Groups["body"].Value.Split(';'))
            {
                var colon = part.IndexOf(':');
                if (colon <= 0)
                    continue;
                merged[part[..colon].Trim()] = part[(colon + 1)..].Trim();
            }
        }
        return merged;
    }

    private static string Block(string selectorStart)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(selectorStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, selectorStart);
        var open = tokens.IndexOf('{', start);
        return tokens[open..tokens.IndexOf("\n}", open, StringComparison.Ordinal)];
    }

    /// <summary>The #RRGGBB of the token in the theme (a theme block that does not restate it falls back to :root; var() aliases are followed).</summary>
    private static string Hex(string theme, string name)
    {
        var pattern = @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(?<v>[^;]+);";
        var m = Regex.Match(theme == "dark" ? Block(":root[data-theme=\"dark\"] {") : Block(":root {"), pattern);
        if (!m.Success && theme == "dark")
            m = Regex.Match(Block(":root {"), pattern);
        m.Success.Should().BeTrue($"{name} must be declared in tokens.css");
        var value = m.Groups["v"].Value.Trim();
        var alias = Regex.Match(value, @"^var\((--[a-z0-9-]+)\)$");
        if (alias.Success)
            return Hex(theme, alias.Groups[1].Value);
        value.Should().MatchRegex("^#[0-9A-Fa-f]{6}$", $"{name} must resolve to a #RRGGBB");
        return value;
    }

    private static string Resolve(string theme, string pair, string stylesheet, string selector, string property)
    {
        var decls = Decls(Css(stylesheet), selector);
        decls.Should().ContainKey(property, $"{pair}: {stylesheet} must declare '{property}' in a rule whose selector list contains '{selector}'");
        var m = Regex.Match(decls[property], @"^var\((--[a-z0-9-]+)\)\s*(?:!important)?$");
        m.Success.Should().BeTrue($"{pair}: '{selector} {{ {property}: {decls[property]} }}' must be a bare theme token, so it follows the theme");
        return Hex(theme, m.Groups[1].Value);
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

    // ---- the twelve pairs --------------------------------------------------------------------------------------------------------
    // Review round 1 (M9): pair 1 also carries the Apply buttons of the page's forms (.justice-form__apply, found black on the dark surface by the B5 e2e probe):
    // body text and the Apply button text both sit on the page / table surface, so one row serves both and the nine-pair count is unchanged.

    /// <summary>
    /// One pair: the foreground (selector, property) against the background (selector, property), at least <paramref name="Minimum"/>:1; both
    /// are read from <paramref name="Stylesheet"/> (the shared renderer's stylesheet unless the pair says the drawer's). A pair whose
    /// foreground can sit on more than one surface lists the others in <paramref name="AlsoOn"/>; every foreground is checked on each.
    /// </summary>
    private sealed record Pair(string Name, (string Selector, string Property)[] Foregrounds, (string Selector, string Property) Background, double Minimum, string Stylesheet = TabsSheet, (string Selector, string Property)[]? AlsoOn = null);

    private const string Row = ".fair-table";

    private static readonly Pair[] Pairs =
    [
        new("1 body text on the table", [(".fair-table td", "color"), (".fair-table th", "color"), (".justice-form__apply", "color")], (Row, "background"), 4.5),
        new("2 muted text (grey rows, dashes)", [(".fair-table .fair-row--muted td", "color"), (".fair-table .fair-row--muted th", "color"), (".fair-notcounted-caption", "color")], (Row, "background"), 4.5),
        new("3 locked-row text", [(".fair-table .fair-row--locked td", "color"), (".fair-table .fair-row--locked th", "color")], (Row, "background"), 4.5),
        new("4 over chip", [(".fair-chip--over", "color")], (".fair-chip--over", "background"), 4.5),
        new("5 under chip", [(".fair-chip--under", "color")], (".fair-chip--under", "background"), 4.5),
        new("6 flagged breakdown cell", [(".fair-cell--over", "color"), (".fair-cell--under", "color"), (".fair-table .fair-row--locked td.fair-cell--over", "color"), (".fair-table .fair-row--locked td.fair-cell--under", "color")], (".fair-cell--over", "background"), 4.5),
        new("7 compare change", [(".fair-table .fair-change", "color"), (".fair-table .fair-then", "color")], (Row, "background"), 4.5),
        new("8 bar fill (non-text)", [(".fair-bar__done", "background")], (Row, "background"), 3.0),
        new("9 average tick (non-text)", [(".fair-bar__avg", "background")], (Row, "background"), 3.0),
        new("10 focus deficit pill", [(".justice-focus-list__deficit", "color")], (".justice-focus-list__deficit", "background"), 4.5, PanelSheet),
        new("11 drawer close button (header, drawer)", [(".justice-drawer__close", "color")], (".justice-drawer__header", "background"), 4.5, PanelSheet, [(".justice-drawer", "background")]),
        new("12 candidates back button (drawer)", [(".justice-candidates__back", "color")], (".justice-drawer", "background"), 4.5, PanelSheet),
    ];

    public static TheoryData<int, string> Cases()
    {
        var data = new TheoryData<int, string>();
        for (var i = 0; i < Pairs.Length; i++)
        {
            data.Add(i, "light");
            data.Add(i, "dark");
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Pair_MeetsItsMinimumContrast_InTheTheme(int index, string theme)
    {
        Pairs.Should().HaveCount(12, "plan 10 section 5.4 names nine pairs and B6 adds three (the drawer's deficit pill, close button and back button), each in two themes");
        var pair = Pairs[index];
        var background = Resolve(theme, pair.Name, pair.Stylesheet, pair.Background.Selector, pair.Background.Property);
        var report = new List<string>();
        var all = new List<string>();
        foreach (var (selector, property) in pair.Foregrounds)
        {
            // pair 6: the tinted cell is checked on BOTH of its tints (over on warning-soft, under on info-soft); the locked row's tinted
            // cell (its own foreground rule, declared after the muted locked-row colour) is one of the foregrounds, so the later rule cannot win back a failing colour
            var backgrounds = pair.Name.StartsWith("6 ", StringComparison.Ordinal)
                ? new[] { Resolve(theme, pair.Name, pair.Stylesheet, ".fair-cell--over", "background"), Resolve(theme, pair.Name, pair.Stylesheet, ".fair-cell--under", "background") }
                : new[] { background }.Concat((pair.AlsoOn ?? []).Select(o => Resolve(theme, pair.Name, pair.Stylesheet, o.Selector, o.Property))).ToArray();
            var foreground = Resolve(theme, pair.Name, pair.Stylesheet, selector, property);
            foreach (var bg in backgrounds)
            {
                var ratio = Contrast(foreground, bg);
                var line = $"{selector} {property} {foreground} on {bg} = {ratio:F2}:1";
                all.Add(line);
                if (ratio < pair.Minimum)
                    report.Add(line);
            }
        }

        report.Should().BeEmpty($"{pair.Name} must reach {pair.Minimum}:1 in the {theme} theme; all: " + string.Join(" | ", all));
    }
}
