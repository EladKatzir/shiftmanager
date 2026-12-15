using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// PT-03 (playtest O2, third finding; owner answer Q13 = A, which allows the edit of the protected calendar.css for THIS change
/// only): the weekly-total header ("סה"כ משמרות" / "Total shifts") was nearly invisible.
///
/// Cause: <c>.excel-calendar__header th { color: var(--primary-contrast) }</c> (white, because every other header cell sits on the
/// dark <c>--primary</c> band) while <c>.excel-calendar__header-total { background: var(--surface-soft) !important }</c> paints
/// THIS cell light: measured white on rgb(240,244,248), about 1.1:1. The rule that makes the background light must carry its own
/// text colour (the "pair the background with its colour in the same rule" contrast rule of the project).
///
/// Specificity matters here: the th rule is (0,1,1) and the total rule is (0,1,0), so a plain <c>color</c> in the total rule
/// would LOSE to the th rule and nothing would change. The declaration is <c>!important</c>, as its background is; the span inside
/// the cell takes it through <c>.excel-calendar__header th * { color: inherit }</c>.
///
/// What is pinned (CSS text, no browser; the rendered colours are proven in the browser, Phase B plan of the report):
/// the pair is declared in ONE rule, uses theme tokens (so it follows the theme), and the token pair passes WCAG AA (4.5:1) in
/// the light AND the dark theme.
/// </summary>
public class CalendarTotalHeaderContrastTests
{
    private const string TotalHeader = ".excel-calendar__header-total";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string CalendarCss => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    /// <summary>The declarations of the rule(s) whose selector list contains <paramref name="selector"/> exactly.</summary>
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
        m.Success.Should().BeTrue($"'{property}' must be declared in the same rule as the background it is paired with");
        return m.Groups["v"].Value.Trim();
    }

    private static string TokenOf(string value)
    {
        var m = Regex.Match(value, @"^var\((--[a-z0-9-]+)\)\s*(?:!important)?$");
        m.Success.Should().BeTrue($"'{value}' must be a bare theme token, so it follows the theme");
        return m.Groups[1].Value;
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

    [Fact]
    public void TotalHeaderRule_PairsItsLightBackgroundWithItsOwnTextColour_AndOutranksTheThRule()
    {
        var css = CalendarCss;
        var body = Rule(css, TotalHeader);

        Declaration(body, "background").Should().Be("var(--surface-soft) !important", "the existing forced light background stays");
        Declaration(body, "color").Should().Be("var(--text) !important",
            "the cell is light, so its text is the theme's text token; !important because .excel-calendar__header th (0,1,1) out-ranks this rule (0,1,0) " +
            "and would keep the white --primary-contrast otherwise");

        // The rule that must be beaten really is the th rule, and it really is a plain (non-important) declaration.
        var thRule = Rule(css, ".excel-calendar__header th");
        Declaration(thRule, "color").Should().Be("var(--primary-contrast)");
    }

    [Theory]
    [InlineData(":root {", "light")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark")]
    public void TotalHeader_TextOnItsBackground_PassesAa_InBothThemes(string themeBlock, string theme)
    {
        var body = Rule(CalendarCss, TotalHeader);
        var background = TokenOf(Declaration(body, "background"));
        var foreground = TokenOf(Declaration(body, "color"));
        var block = Block(themeBlock);

        var ratio = Contrast(TokenValue(block, background), TokenValue(block, foreground));
        ratio.Should().BeGreaterThanOrEqualTo(4.5, $"the total header's text ({foreground}) on its background ({background}) in the {theme} theme (WCAG AA)");
    }

    [Fact]
    public void TotalHeader_ResizableOverride_StillTouchesOnlyTheWidths()
    {
        // The resizable-mode rule that frees the width of the header cells must not set a colour: the pair lives in ONE place.
        var body = Rule(CalendarCss, ".excel-calendar--resizable .excel-calendar__header-total");
        body.Should().NotContain("color");
        body.Should().NotContain("background");
    }
}
