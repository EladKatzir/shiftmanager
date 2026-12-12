using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// LEG-01 CSS guards: the legacy day-note look lives ONLY in <c>wwwroot/css/calendar-annotations.css</c> (linked with the
/// switch on, cache-busted) — never in <c>calendar.css</c> / <c>components.css</c> (pulled in by an uncached
/// <c>@import</c>, DEF-STALE). The chip changes its look, never its size: the date header's height is published as
/// <c>--excel-calendar-header-height</c>, so the legacy rule may not touch any box metric. A coloured background carries
/// its own explicit text colour with a WCAG AA ratio in the light AND the dark theme (the project's contrast rule).
/// </summary>
public class LegacyDayNoteStylesTests
{
    private const string ChipSelector = ".excel-calendar__day-note.excel-calendar__day-note--legacy";
    private const string PanelItemSelector = ".cal-day-notes--legacy .cal-day-notes__item";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Raw => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    private static string Css => CommentRegex.Replace(Raw, "");

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    private static string Rule(string css, string selector)
    {
        var bodies = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            var selectors = m.Groups["sel"].Value.Split(',').Select(s => Regex.Replace(s.Trim(), @"\s+", " "));
            if (selectors.Contains(selector))
                bodies.Add(m.Groups["body"].Value);
        }
        bodies.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        return string.Join("\n", bodies);
    }

    private static string Declaration(string body, string property)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        m.Success.Should().BeTrue($"'{property}' must be declared");
        return m.Groups["v"].Value.Trim();
    }

    // ---- where it lives -------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("calendar.css")]
    [InlineData("components.css")]
    public void TheProtectedStylesheets_HoldNoLegacyDayNoteRule(string file)
    {
        var css = CssTestHelpers.ReadRepoFile("wwwroot", "css", file);

        css.Should().NotContain("day-note--legacy").And.NotContain("cal-day-notes--legacy");
    }

    // ---- the chip: a look, not a size ---------------------------------------------------------------------------------------

    [Fact]
    public void TheLegacyChip_ChangesItsLook_AndNoBoxMetric()
    {
        var body = Rule(Css, ChipSelector);

        Declaration(body, "border").Should().Be("1px dashed var(--border-strong)", "the plain chip's 1px border, dashed");
        Declaration(body, "border-inline-start").Should().Be("2px dashed var(--border-strong)", "the plain chip's 2px accent edge, dashed");
        Declaration(body, "cursor").Should().Be("pointer", "a click opens the legacy panel");
        Declaration(body, "font-style").Should().Be("italic");

        // the header's height is published as --excel-calendar-header-height: nothing that could change it
        foreach (var metric in new[]
                 {
                     "padding", "margin", "font-size", "font-weight", "line-height", "height", "min-height", "max-height",
                     "width", "min-width", "gap", "display", "letter-spacing", "transform", "position"
                 })
        {
            Regex.IsMatch(body, @"(?<![\w-])" + Regex.Escape(metric) + @"\s*:").Should().BeFalse(
                $"'{metric}' would change the chip's box and with it the header's height");
        }
    }

    [Fact]
    public void ThePanelRows_AreDashed_InTheLegacyPanelOnly()
    {
        var body = Rule(Css, PanelItemSelector);

        Declaration(body, "border-inline-start-style").Should().Be("dashed");
        Declaration(body, "border-inline-start-color").Should().Be("var(--border-strong)");
        Regex.IsMatch(body, @"(?<![\w-])(padding|margin|border-inline-start-width|border-inline-start\s*:)").Should().BeFalse();
    }

    // ---- contrast -----------------------------------------------------------------------------------------------------------

    private static string Block(string selectorStart)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(selectorStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, selectorStart);
        var open = tokens.IndexOf('{', start);
        return tokens[open..tokens.IndexOf("\n}", open, StringComparison.Ordinal)];
    }

    private static string Token(string block, string name)
    {
        var m = Regex.Match(block, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(#[0-9A-Fa-f]{6})\s*;");
        m.Success.Should().BeTrue($"{name} must be a #RRGGBB in the block");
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
    [InlineData(":root {", "light")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark")]
    public void TheLegacyChip_CarriesItsOwnTextColour_WithAnAaRatio(string themeBlock, string theme)
    {
        var body = Rule(Css, ChipSelector);
        var block = Block(themeBlock);

        Declaration(body, "background").Should().Be("var(--surface-soft)");
        Declaration(body, "color").Should().Be("var(--text)", "a coloured background states its own text colour");

        Contrast(Token(block, "--surface-soft"), Token(block, "--text")).Should().BeGreaterThanOrEqualTo(4.5,
            $"the legacy chip's text on its background in the {theme} theme (WCAG AA)");
    }

    // ---- the audit -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheLegacySection_NeedsNoImportant()
    {
        // The plain chip (calendar.css) already forces its text colour with !important on both the chip and its text node,
        // and the legacy chip is that same element: nothing here has to fight the header's forced colours.
        var raw = Raw;
        var label = raw.IndexOf("LEG-01: legacy day notes", StringComparison.Ordinal);
        label.Should().BeGreaterThan(-1, "the section is labelled");
        var start = raw.LastIndexOf("/*", label, StringComparison.Ordinal);
        // The section ends where the next banner starts: a later task's section (LEG-03 appends one) is judged by that
        // task's own tests, not by this one (LEG-01 review, Minor 1).
        var next = raw.IndexOf("/* ====", label, StringComparison.Ordinal);
        var section = next < 0 ? raw[start..] : raw[start..next];

        CommentRegex.Replace(section, "").Should().NotContain("!important");
    }
}
