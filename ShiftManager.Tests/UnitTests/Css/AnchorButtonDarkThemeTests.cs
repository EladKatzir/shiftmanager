using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Controller ruling D22 (follow-up of the sidebar-rules F-1): an ANCHOR styled as a button (<c>&lt;a class="btn btn--primary"&gt;</c>) is
/// unreadable in the dark theme. <c>site.css</c> has <c>:root[data-theme="dark"] a { color: var(--primary) }</c> (0,2,1) and an
/// <c>a:hover</c> twin (0,3,1); both out-rank every <c>.btn--*</c> variant's own text colour (components.css, (0,1,0)), so the label is
/// --primary on whatever surface the variant paints: --primary on --primary (1.00:1) for <c>.btn--primary</c>, and about 1.2:1 on the
/// bright dark-theme --danger / --success surfaces. Plain links are meant to be --primary; only <c>a.btn--*</c> is wrong.
///
/// Fix (site.css only; components.css stays untouched), scoped to <c>a.btn--*</c> so a plain link keeps its colour. Each variant is
/// MEASURED from the token values (this class computes it from <c>tokens.css</c>; no browser):
/// <list type="bullet">
/// <item><b>primary</b>: white on the dark --primary (#5B9BD5) is 2.96:1 even without the link rule, so the pair moves to
/// <c>--primary-strong</c> (#2A5A8F, the dark-mode surface for white text: 7.1:1) in ONE rule per state, as the .cal-tab--active fix does.</item>
/// <item><b>secondary / ghost</b>: readable at rest and hovered (5.3 / 5.7:1) but --primary on --surface-soft while PRESSED is 4.28:1,
/// so they keep their own text colour (<c>--text</c>) in every state.</item>
/// <item><b>danger / success</b>: their dark surfaces are bright (--danger #FC8181, --success #52B788) and the token text is white
/// (2.4:1 even without the link rule), so the label is the dark ink <c>--bg</c> (7.6 / 7.5:1; 5.6 / 5.5:1 on the pressed 85% mix).
/// The outline-danger combination keeps its own (readable) hover pair and is left out with <c>:not(.btn--outline)</c>.</item>
/// <item><b>outline</b>: --primary / --primary-hover on --bg, --surface and --primary-soft are all above 4.5:1: no rule.</item>
/// </list>
/// The light theme has no link rule at all; its pairs are pinned below as untouched.
/// </summary>
public class AnchorButtonDarkThemeTests
{
    private const string Dark = ":root[data-theme=\"dark\"]";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string SiteCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css"));

    private static string ComponentsCss => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "components.css"));

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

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

    private static string? Dec(string css, string selector, string property)
    {
        var rules = Rules(css, selector);
        if (rules.Count == 0)
            return null;
        var m = Regex.Match(rules[^1].Body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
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

    private static string TokenName(string? value)
    {
        value.Should().NotBeNull();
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

    /// <summary><c>color-mix(in srgb, X p%, black)</c> as a hex colour.</summary>
    private static string MixWithBlack(string hex, int percent) =>
        "#" + string.Concat(new[] { 1, 3, 5 }.Select(i =>
            ((int)Math.Round(int.Parse(hex.AsSpan(i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) * percent / 100.0)).ToString("X2", CultureInfo.InvariantCulture)));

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

    // ---- the cascade, for one variant in one state -------------------------------------------------------------------------------

    private static readonly string[] Variants = { "primary", "secondary", "outline", "ghost", "danger", "success" };

    private static readonly string[] States = { "", ":hover", ":active" };

    public static IEnumerable<object[]> Combos() => Variants.SelectMany(v => States.Select(s => new object[] { v, s }));

    /// <summary>The dark selector of the fix rule for a variant/state (danger leaves the outline-danger combination to its own hover pair).</summary>
    private static string FixSelector(string variant, string state) =>
        Dark + " a.btn--" + variant + (variant == "danger" ? ":not(.btn--outline)" : "") + state;

    /// <summary>The text token an anchor button ends up with in the dark theme: the fix rule's colour, else the dark link rule's.</summary>
    private static string EffectiveText(string variant, string state)
    {
        var fix = Dec(SiteCss, FixSelector(variant, state), "color");
        if (fix is not null)
            return TokenName(fix);
        var link = Dec(SiteCss, Dark + " a" + (state == ":hover" ? ":hover" : ""), "color");
        return TokenName(link);
    }

    /// <summary>The surfaces (hex) the label can sit on: the fix rule's background, else components.css's for that state (color-mix resolved; transparent = page and card).</summary>
    private static IReadOnlyList<(string Name, string Hex)> EffectiveSurfaces(string variant, string state)
    {
        var raw = Dec(SiteCss, FixSelector(variant, state), "background-color");
        if (raw is null && state == ":hover")
            raw = Dec(ComponentsCss, ".btn--" + variant + ":hover:not(:disabled)", "background-color");
        if (raw is null && state == ":active")
            raw = Dec(ComponentsCss, ".btn--" + variant + ":active:not(:disabled):not(.is-loading)", "background-color");
        raw ??= Dec(ComponentsCss, ".btn--" + variant, "background-color");
        raw.Should().NotBeNull($".btn--{variant} must paint a background");

        if (raw == "transparent")
            return new[] { ("--bg", TokenValue(true, "--bg")), ("--surface", TokenValue(true, "--surface")) };

        var mix = Regex.Match(raw!, @"^color-mix\(in srgb, var\((--[a-z0-9-]+)\) (\d+)%, black\)$");
        if (mix.Success)
            return new[] { ($"{mix.Groups[2].Value}% of {mix.Groups[1].Value} on black", MixWithBlack(TokenValue(true, mix.Groups[1].Value), int.Parse(mix.Groups[2].Value, CultureInfo.InvariantCulture))) };

        var token = TokenName(raw);
        return new[] { (token, TokenValue(true, token)) };
    }

    // ---- the cause ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheCause_TheDarkLinkRules_OutRankEveryButtonVariant_AndPaintPrimaryText()
    {
        Specificity(Dark + " a").Should().Be((0, 2, 1));
        Specificity(Dark + " a:hover").Should().Be((0, 3, 1));
        foreach (var v in Variants)
            Beats(Specificity(Dark + " a"), Specificity(".btn--" + v)).Should().BeTrue($".btn--{v}'s own text colour never reached an anchor in the dark theme");

        Dec(SiteCss, Dark + " a", "color").Should().Be("var(--primary)");
        Dec(SiteCss, Dark + " a:hover", "color").Should().Be("var(--primary-hover)");
    }

    [Theory]
    [InlineData("primary")]
    [InlineData("danger")]
    [InlineData("success")]
    public void BeforeTheFix_TheFilledVariants_ArePrimaryTextOnTheirOwnSurface_Unreadable(string variant)
    {
        // the dark link colour on the variant's own components.css surface, with no fix rule applied
        var surface = TokenName(Dec(ComponentsCss, ".btn--" + variant, "background-color"));
        Contrast(TokenValue(true, "--primary"), TokenValue(true, surface)).Should().BeLessThan(2.0, $"--primary on {surface}: the label disappears");
    }

    [Fact]
    public void TheIntendedWhiteText_OnTheDarkPrimaryDangerAndSuccessSurfaces_IsBelowAa_SoKeepingItIsNotAnOption()
    {
        Contrast(TokenValue(true, "--primary-contrast"), TokenValue(true, "--primary")).Should().BeLessThan(4.5, "2.96:1");
        Contrast(TokenValue(true, "--danger-text"), TokenValue(true, "--danger")).Should().BeLessThan(4.5, "2.44:1");
        Contrast(TokenValue(true, "--success-text"), TokenValue(true, "--success")).Should().BeLessThan(4.5, "about 2.4:1");
    }

    // ---- the measured result: every variant, every state ---------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Combos))]
    public void AnAnchorButton_InTheDarkTheme_IsReadable_InEveryVariantAndState(string variant, string state)
    {
        var text = EffectiveText(variant, state);

        foreach (var (name, hex) in EffectiveSurfaces(variant, state))
            Contrast(TokenValue(true, text), hex).Should().BeGreaterThanOrEqualTo(4.5,
                $"a.btn--{variant}{state}: {text} on {name} in the dark theme");
    }

    // ---- the rules ------------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("")]
    [InlineData(":hover")]
    [InlineData(":active")]
    public void Primary_PairsItsStrongSurfaceWithItsText_InOneRulePerState(string state)
    {
        var selector = FixSelector("primary", state);

        Dec(SiteCss, selector, "background-color").Should().Be("var(--primary-strong)");
        Dec(SiteCss, selector, "border-color").Should().Be("var(--primary-strong)");
        Dec(SiteCss, selector, "color").Should().Be("var(--primary-contrast) !important");
    }

    [Theory]
    [InlineData("secondary", "")]
    [InlineData("secondary", ":hover")]
    [InlineData("secondary", ":active")]
    [InlineData("ghost", "")]
    [InlineData("ghost", ":hover")]
    [InlineData("ghost", ":active")]
    public void SecondaryAndGhost_KeepTheirOwnTextColour_InEveryState(string variant, string state) =>
        Dec(SiteCss, FixSelector(variant, state), "color").Should().Be("var(--text) !important", "the pressed state alone was 4.28:1 with the link colour");

    [Theory]
    [InlineData("danger", "")]
    [InlineData("danger", ":hover")]
    [InlineData("danger", ":active")]
    [InlineData("success", "")]
    [InlineData("success", ":hover")]
    [InlineData("success", ":active")]
    public void DangerAndSuccess_UseTheDarkInk_OnTheirBrightSurfaces_InEveryState(string variant, string state) =>
        Dec(SiteCss, FixSelector(variant, state), "color").Should().Be("var(--bg) !important");

    [Fact]
    public void Outline_NeedsNoRule_ItsOwnPairsAreAlreadyReadable()
    {
        foreach (var state in States)
            Rules(SiteCss, FixSelector("outline", state)).Should().BeEmpty("the outline button's dark pairs measure 4.7:1 or more as they are");
    }

    [Theory]
    [MemberData(nameof(Combos))]
    public void TheFixRules_OutRankTheDarkLinkRules_AndComponentsCssStateRules(string variant, string state)
    {
        if (Rules(SiteCss, FixSelector(variant, state)).Count == 0)
            return; // outline: no rule

        var selector = FixSelector(variant, state);
        Beats(Specificity(selector), Specificity(Dark + " a" + (state == ":hover" ? ":hover" : ""))).Should().BeTrue("so the label wins on specificity alone, !important on top");
        if (state == ":active")
            Beats(Specificity(selector), Specificity(".btn--" + variant + ":active:not(:disabled):not(.is-loading)")).Should().BeTrue(
                "components.css paints a pressed button with a colour-mix surface; the rule's own surface must win where it sets one");
        if (state == ":hover")
            Beats(Specificity(selector), Specificity(".btn--" + variant + ":hover:not(:disabled)")).Should().BeTrue();
    }

    [Fact]
    public void PlainLinks_AreUnchanged_TheFixIsScopedToAnchorButtons()
    {
        Dec(SiteCss, Dark + " a", "color").Should().Be("var(--primary)");
        Dec(SiteCss, Dark + " a:hover", "color").Should().Be("var(--primary-hover)");

        foreach (Match m in Regex.Matches(SiteCss, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var sel in m.Groups["sel"].Value.Split(',').Select(Normalise))
            {
                if (sel.StartsWith(Dark + " a.btn--", StringComparison.Ordinal))
                    sel.Should().MatchRegex(@"^:root\[data-theme=""dark""\] a\.btn--(primary|secondary|ghost|danger|success)(:not\(\.btn--outline\))?(:hover|:active)?$",
                        "every rule of the fix names an anchor BUTTON variant, never a bare anchor");
            }
        }
    }

    // ---- the light theme has no link rule: its pairs are the variants' own ---------------------------------------------------------

    [Theory]
    [InlineData("primary")]
    [InlineData("danger")]
    [InlineData("success")]
    public void LightTheme_FilledVariants_KeepTheirOwnPassingPair_AtRestAndHovered(string variant)
    {
        var text = TokenName(Dec(ComponentsCss, ".btn--" + variant, "color"));
        foreach (var selector in new[] { ".btn--" + variant, ".btn--" + variant + ":hover:not(:disabled)" })
        {
            var surface = TokenName(Dec(ComponentsCss, selector, "background-color"));
            Contrast(TokenValue(false, text), TokenValue(false, surface)).Should().BeGreaterThanOrEqualTo(4.5, $"{text} on {surface} in the light theme");
        }
        SiteCss.Should().NotContain(":root a.btn--", "no light-theme anchor-button rule exists or is needed");
    }
}
