using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// PT-14 fix round 2 (browser check F-4, lane 4): the Analytics / Justice "locked" comparison-only row never looked dimmed.
///
/// Cause: <c>table.jt tbody tr.locked { opacity: .62 }</c> is overridden for the whole life of the row by the entry animation of the
/// very same &lt;tr&gt; (<c>.table-row-anim { animation: fadeIn 300ms ... both }</c>, <c>fadeIn { to { opacity: 1 } }</c>): with
/// <c>fill-mode: both</c> the animated <c>opacity: 1</c> outranks every normal declaration, so the row paints at full opacity (measured
/// 1 in the browser; 0.62 only with the animation removed). A naive repair that makes the .62 show would also lower every text carrier
/// in the row (the lock badge and the "no target" pill fall to 2.2:1 - 2.9:1, the basis tag to 2.7:1 - 3.5:1).
///
/// Decision: the row is dimmed by COLOUR, never by row-level opacity. The name and the cells take <c>--text-muted</c>; the lock badge, whose
/// nominal pair is a light-theme near-miss (<c>--text-muted</c> on <c>--surface-soft</c> = 4.31:1), sits on <c>--surface</c> (so does the
/// "no target" pill, in EVERY row: the same near-miss, fixed in the nominal rule); the avatar initials are dimmed by colour instead of an inline opacity.
///
/// What is pinned (CSS and page text, no browser; the rendered colours are proven in the browser, Phase B plan of the report):
/// no rule of a locked row declares <c>opacity</c>; the row's text is dimmed by colour; and EVERY text carrier of a locked row passes
/// WCAG AA (4.5:1) in the light AND the dark theme, against the row's worst-case striped background (the .015 / .012 hatch of the rule).
/// The contrast figures are computed from the token values of tokens.css, resolving the cascade of the Justice rules by hand.
/// </summary>
public class JusticeLockedRowDimTests
{
    private const string Locked = "table.jt tbody tr.locked";
    private const string DarkPrefix = "[data-theme=\"dark\"] ";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string JusticeCss => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "justice.css"), "");

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    private static string PageSource => CssTestHelpers.ReadRepoFile("Pages", "Admin", "Analytics.cshtml").Replace("\r\n", "\n");

    // ---- CSS text helpers -------------------------------------------------------------------------------------------------

    /// <summary>The merged declarations (property to value, later rules win) of every rule whose selector list contains <paramref name="selector"/> exactly. Empty when there is none.</summary>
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

    private static string Value(Dictionary<string, string> decls, string property) =>
        decls.TryGetValue(property, out var v) ? v : "";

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

    private static string HexOfDeclaration(string theme, string carrier, string property, string value)
    {
        var m = Regex.Match(value, @"^var\((--[a-z0-9-]+)\)\s*(?:!important)?$");
        m.Success.Should().BeTrue($"{carrier}: '{property}: {value}' must be a bare theme token, so it follows the theme");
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

    /// <summary>The colour a hatch stripe (rgba over the row background) produces: the worst-case background of text sitting directly on the row.</summary>
    private static string Blend(string hex, (int R, int G, int B, double A) stripe)
    {
        string Mix(int shift, int over)
        {
            var under = int.Parse(hex.AsSpan(1 + shift, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            return ((int)Math.Round(under * (1 - stripe.A) + over * stripe.A)).ToString("X2", CultureInfo.InvariantCulture);
        }
        return "#" + Mix(0, stripe.R) + Mix(2, stripe.G) + Mix(4, stripe.B);
    }

    private static (int R, int G, int B, double A)? Stripe(string css, string theme)
    {
        var rule = Decls(css, theme == "dark" ? DarkPrefix + Locked : Locked);
        var matches = Regex.Matches(Value(rule, "background"), @"rgba\((\d+),\s*(\d+),\s*(\d+),\s*(\d*\.?\d+)\)");
        if (matches.Count == 0)
            return null;
        var last = matches[^1];
        return (int.Parse(last.Groups[1].Value, CultureInfo.InvariantCulture), int.Parse(last.Groups[2].Value, CultureInfo.InvariantCulture),
                int.Parse(last.Groups[3].Value, CultureInfo.InvariantCulture), double.Parse(last.Groups[4].Value, CultureInfo.InvariantCulture));
    }

    // ---- the text carriers of a locked row ----------------------------------------------------------------------------------

    /// <param name="Name">Reported name.</param>
    /// <param name="Nominal">Selectors of the carrier's own rules (a dark-theme override of each is added in the dark theme).</param>
    /// <param name="LockedOverrides">Selectors of the locked-row rules that outrank the nominal ones (specificity (0,3,x) and up).</param>
    /// <param name="Inline">The inline style of the carrier in the page, which outranks every rule.</param>
    private sealed record Carrier(string Name, string[] Nominal, string[] LockedOverrides, string Inline = "");

    private static string InlineStyleOf(string classToken)
    {
        var m = Regex.Match(PageSource, @"class=""" + Regex.Escape(classToken) + @"""\s+style=""(?<s>[^""]*)""");
        m.Success.Should().BeTrue($"the page must give <... class=\"{classToken}\"> an inline style");
        return m.Groups["s"].Value;
    }

    private static IEnumerable<Carrier> Carriers()
    {
        yield return new("row name", new[] { ".row-name-text" }, new[] { Locked + " .row-name-text" });
        yield return new("cell text (Actual, % of total)", new[] { "table.jt td" }, new[] { Locked + " td" });
        yield return new("expected % of total", new[] { ".expected-share" }, new[] { Locked + " td" });
        yield return new("(done / planned)", new[] { "table.jt td" }, new[] { Locked + " td" }, InlineStyleOf("actual-split"));
        yield return new("lock badge", new[] { ".lock-badge" }, new[] { Locked + " .lock-badge" });
        foreach (var band in new[] { "over", "softover", "balanced", "softunder", "under", "notarget" })
            yield return new($"deviation pill ({band})", new[] { ".dev-band-" + band }, new[] { Locked + " .dev-pill.dev-band-" + band });
        yield return new("basis tag", new[] { ".basis-tag" }, new[] { Locked + " .basis-tag" });
        yield return new("avatar initials", new[] { ".row-avatar-init" }, new[] { Locked + " .row-avatar-init" });
        foreach (var delta in new[] { "up", "down", "flat" })
            yield return new($"delta badge ({delta})", new[] { ".delta-" + delta }, new[] { Locked + " .delta-" + delta });
    }

    /// <summary>The cascade of one carrier in one theme, in precedence order: nominal rules, their dark override, the locked-row rules, the inline style.</summary>
    private static Dictionary<string, string> Cascade(Carrier carrier, string theme)
    {
        var css = JusticeCss;
        var chain = new List<string>(carrier.Nominal);
        if (theme == "dark")
            chain.AddRange(carrier.Nominal.Select(s => DarkPrefix + s));
        chain.AddRange(carrier.LockedOverrides);

        var merged = new Dictionary<string, string>();
        foreach (var selector in chain)
            foreach (var (property, value) in Decls(css, selector))
                merged[property] = value;
        foreach (var part in carrier.Inline.Split(';'))
        {
            var colon = part.IndexOf(':');
            if (colon > 0)
                merged[part[..colon].Trim()] = part[(colon + 1)..].Trim();
        }
        return merged;
    }

    // ---- tests --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Cause_TheEntryAnimationHoldsRowOpacityAtOne_SoNoRowLevelOpacityCanDimTheRow()
    {
        // The facts behind the decision (they hold before and after the fix): a tr.locked opacity is dead because of these two.
        var css = JusticeCss;
        var anim = Value(Decls(css, ".table-row-anim"), "animation");
        anim.Should().Contain("fadeIn").And.Contain("both", "fill-mode both keeps the final keyframe's opacity after the animation ends");
        css.Should().MatchRegex(@"@keyframes\s+fadeIn\s*\{[^}]*\}\s*[^}]*to\s*\{\s*opacity:\s*1\s*;?\s*\}", "the final keyframe is opacity 1");
    }

    [Fact]
    public void LockedRow_NoRuleDimsByOpacity()
    {
        var offenders = new List<string>();
        foreach (Match m in Regex.Matches(JusticeCss, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = m.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " ")).Where(s => s.Contains("locked")).ToList();
            if (selectors.Count > 0 && Regex.IsMatch(m.Groups["body"].Value, @"(?<![\w-])opacity\s*:"))
                offenders.AddRange(selectors);
        }
        offenders.Should().BeEmpty(
            "a row-level opacity is cancelled by the fill of .table-row-anim (the row paints at 1) and, if it ever applied, would multiply into the " +
            "text carriers (lock badge, pills, tags fall under 3:1); the locked row is dimmed by colour");
    }

    [Fact]
    public void LockedRow_IsDimmedByColour_NotLeftAtTheNominalTextColour()
    {
        var css = JusticeCss;
        Value(Decls(css, ".row-name-text"), "color").Should().Be("var(--text)", "the nominal name colour (what a locked row must visibly differ from)");
        Value(Decls(css, "table.jt td"), "color").Should().Be("var(--text)");

        Value(Decls(css, Locked + " .row-name-text"), "color").Should().Be("var(--text-muted)", "the locked row's name is dimmed by colour");
        Value(Decls(css, Locked + " td"), "color").Should().Be("var(--text-muted)", "the locked row's figures are dimmed by colour");
        Value(Decls(css, Locked + " .row-avatar-init"), "color").Should().Be("var(--text-muted)", "the avatar initials are dimmed by colour, not by an inline opacity");
    }

    [Fact]
    public void LockedRow_AvatarInitials_CarryNoInlineOpacity()
    {
        var tags = Regex.Matches(PageSource, @"<div class=""row-avatar-init""[^>]*>");
        tags.Count.Should().BeGreaterThanOrEqualTo(2, "the user-level and the molecule/company-level avatar");
        foreach (Match tag in tags)
            tag.Value.Should().NotContain("opacity",
                "initials are text: an inline opacity of .6 left them at 3.1:1 (light); the locked rule dims them by colour: " + tag.Value);
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void LockedRow_EveryTextCarrier_PassesAa_InBothThemes(string theme)
    {
        var css = JusticeCss;
        var stripe = Stripe(css, theme);
        stripe.Should().NotBeNull("the locked row keeps its hatch, whose worst case is part of the contrast budget");

        var report = new List<string>();
        var all = new List<string>();
        foreach (var carrier in Carriers())
        {
            var decls = Cascade(carrier, theme);
            decls.ContainsKey("color").Should().BeTrue($"{carrier.Name}: a colour must be declared");

            var foreground = HexOfDeclaration(theme, carrier.Name, "color", decls["color"]);
            string background;
            if (decls.TryGetValue("background", out var declared))
                background = HexOfDeclaration(theme, carrier.Name, "background", declared);
            else
                background = Blend(Hex(theme, "--surface"), stripe!.Value); // sits directly on the row: the .table-inner surface under the hatch

            var ratio = Contrast(foreground, background);
            var line = $"{carrier.Name}: {decls["color"]} {foreground} on {background} = {ratio:F2}:1";
            all.Add(line);
            if (ratio < 4.5)
                report.Add(line);
        }

        report.Should().BeEmpty($"every text carrier of a locked row must reach WCAG AA (4.5:1) in the {theme} theme; all carriers: " + string.Join(" | ", all));
    }

    [Theory]
    [InlineData("light")]
    [InlineData("dark")]
    public void DeviationPills_OnAnyRow_PassAa_InBothThemes(string theme)
    {
        // Follow-up of F-4 (controller): the NON-locked "no target" pill had the same nominal near-miss as the lock badge
        // (--text-muted on --surface-soft = 4.31:1 in light). The pill sits on its own background, so no hatch is involved.
        var report = new List<string>();
        var all = new List<string>();
        foreach (var band in new[] { "over", "softover", "balanced", "softunder", "under", "notarget" })
        {
            var carrier = new Carrier($"deviation pill ({band})", new[] { ".dev-band-" + band }, Array.Empty<string>());
            var decls = Cascade(carrier, theme);
            decls.ContainsKey("color").Should().BeTrue($"{carrier.Name}: a colour must be declared");
            decls.ContainsKey("background").Should().BeTrue($"{carrier.Name}: the colour is paired with its own background in the same rule");

            var foreground = HexOfDeclaration(theme, carrier.Name, "color", decls["color"]);
            var background = HexOfDeclaration(theme, carrier.Name, "background", decls["background"]);
            var ratio = Contrast(foreground, background);
            var line = $"{carrier.Name}: {decls["color"]} {foreground} on {background} = {ratio:F2}:1";
            all.Add(line);
            if (ratio < 4.5)
                report.Add(line);
        }

        report.Should().BeEmpty($"every deviation pill must reach WCAG AA (4.5:1) in the {theme} theme; all pills: " + string.Join(" | ", all));
    }
}
