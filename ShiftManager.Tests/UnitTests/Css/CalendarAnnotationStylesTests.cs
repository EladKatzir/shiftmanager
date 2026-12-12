using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// UI-02 CSS guards for <c>wwwroot/css/calendar-annotations.css</c> (the ONLY place the annotation layer's styles live:
/// <c>calendar.css</c> and <c>components.css</c> are protected). The stylesheet is RTL-first and runs on both themes, so:
/// logical properties only, every token it reads exists, every coloured background carries its own explicit text colour
/// with a WCAG AA ratio in the light AND the dark theme, and the few <c>!important</c>s are exactly the audited ones.
/// </summary>
public class CalendarAnnotationStylesTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Css => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"), "");

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    /// <summary>The declarations of every rule whose selector list contains <paramref name="selector"/> exactly (a later
    /// rule of the same selector, such as a coarse-pointer override, appends its declarations).</summary>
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

    // ---- RTL --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void NoPhysicalSideProperty_IsUsed()
    {
        var offenders = new List<string>();
        foreach (Match m in Regex.Matches(Css, @"(?<![\w-])(?<p>(?:margin|padding|border)-(?:left|right)(?:-[a-z]+)?|left|right|text-align\s*:\s*(?:left|right)|float\s*:\s*(?:left|right))\s*(?::|;)"))
            offenders.Add(m.Value);

        offenders.Should().BeEmpty("the layer is RTL-first: inset-inline-*, margin-inline-*, padding-inline-*, border-inline-*, text-align: start/end");
        Regex.IsMatch(Css, @"(?<![\w-])(left|right)\s*:\s*[^;]+;").Should().BeFalse();
        Regex.IsMatch(Css, @"text-align\s*:\s*(left|right)").Should().BeFalse();
    }

    [Fact]
    public void TheMarkerAndThePlus_ShareNoCorner_AndFitTheMonthColumnOnACoarsePointer()
    {
        var annotations = Css;
        var calendar = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");

        // The + sits at the top inline-END (calendar.css); the marker at the top inline-START.
        var plus = Rule(calendar, ".excel-calendar__add-btn");
        Declaration(plus, "inset-inline-end").Should().Be("2px");
        var marker = Rule(annotations, ".cal-notes-marker");
        Declaration(marker, "inset-inline-start").Should().Be("2px");
        marker.Should().NotContain("inset-inline-end");

        // The narrowest column is the month view's 60 px. On a coarse pointer: 2 + marker + plus + 2 must fit.
        var coarsePlus = int.Parse(Regex.Match(calendar, @"@media \(pointer: coarse\)\s*\{[^@]*?\.excel-calendar__add-btn\s*\{[^}]*?width:\s*(\d+)px", RegexOptions.Singleline).Groups[1].Value,
            CultureInfo.InvariantCulture);
        var coarseMarker = int.Parse(Regex.Match(annotations, @"@media \(pointer: coarse\)\s*\{.*?\.cal-notes-marker,[^{]*\{[^}]*?min-inline-size:\s*(\d+)px", RegexOptions.Singleline).Groups[1].Value,
            CultureInfo.InvariantCulture);
        (2 + coarseMarker + coarsePlus + 2).Should().BeLessThanOrEqualTo(60, "marker | + must not overlap in a 60 px month column");
    }

    // ---- tokens -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryVarWithoutAFallback_IsAKnownToken()
    {
        var defined = new HashSet<string>(
            Regex.Matches(Tokens + Css, @"(?<![\w-])(--[a-z0-9-]+)\s*:").Select(m => m.Groups[1].Value));
        var used = Regex.Matches(Css, @"var\((--[a-z0-9-]+)\s*\)").Select(m => m.Groups[1].Value).Distinct().ToList();

        used.Should().NotBeEmpty();
        used.Where(u => !defined.Contains(u)).Should().BeEmpty("a typo'd token silently resolves to nothing and loses the colour");
    }

    // ---- contrast ---------------------------------------------------------------------------------------------------------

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
    public void EveryColouredControl_CarriesItsOwnTextColour_WithAnAaRatio(string themeBlock, string theme)
    {
        var block = Block(themeBlock);
        var css = Css;

        // pair → (background token, foreground token) as the stylesheet declares them
        var pairs = new (string Selector, string Background, string Foreground)[]
        {
            (".cal-notes-marker", "--primary-strong", "--primary-contrast"),
            (".cal-annot__expand", "--surface", "--text"),
            (".cal-annot__edit", "--surface", "--text"),
            (".cal-ctx-ind", "--surface", "--text"),
        };
        foreach (var (selector, background, foreground) in pairs)
        {
            var body = Rule(css, selector);
            Declaration(body, "background").Should().Be($"var({background})", selector);
            Declaration(body, "color").Should().StartWith($"var({foreground})", selector);

            var ratio = Contrast(Token(block, background), Token(block, foreground));
            ratio.Should().BeGreaterThanOrEqualTo(4.5, $"{selector} text on its background in the {theme} theme (WCAG AA)");
        }
    }

    [Fact]
    public void TheHeaderBand_FollowsTheHeadersTextColour_ButItsControlsKeepTheirOwnPairs()
    {
        var css = Css;

        Declaration(Rule(css, ".cal-annot--header"), "color").Should().Be("inherit");
        // calendar.css makes every descendant of the header inherit the header's text colour; a control with its own light
        // background restates its own dark text so it cannot turn white-on-white.
        var restated = Rule(css, ".cal-annot--header .cal-annot__edit");
        Declaration(restated, "background").Should().Be("var(--surface)");
        Declaration(restated, "color").Should().Be("var(--text)");
        // UI-02-FX F1: the expand control's text (the preview) no longer borrows the band's colour: today's band is --accent with white
        // text (2.96:1). It carries its own explicit pair, --primary-strong with --primary-contrast (CalendarAnnotationFxStylesTests
        // proves the ratio per theme). This assertion pinned the defect ("transparent": the text sat on the band).
        Declaration(Rule(css, ".cal-annot--header .cal-annot__expand"), "background").Should().Be("var(--primary-strong)");
        Declaration(Rule(css, ".cal-annot--header .cal-annot__expand"), "color").Should().Be("var(--primary-contrast)");
    }

    // ---- !important ---------------------------------------------------------------------------------------------------------

    /// <summary>The audited <c>!important</c> declarations of UI-02's part of the stylesheet, one per line.</summary>
    private static readonly string[] AuditedImportant =
    {
        // [hidden] must win over the controls' own display
        "display: none !important;",
        "display: none !important;",
        "display: none !important;",
        // calendar.css forces the header's text colour on descendants; the marker's pair is explicit (the + does the same)
        "color: var(--primary-contrast) !important;",
        // today's header forces --primary-contrast on its descendants; the band follows it
        "color: var(--primary-contrast) !important;"
    };

    [Fact]
    public void ImportantIsUsedOnlyWhereAuditedAsNeeded()
    {
        // UI-02's part of the stylesheet (UI-01's mode selector, above it, has its own audited rules).
        var raw = CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");
        var ui02 = CommentRegex.Replace(raw[raw.IndexOf("UI-02: Free Text previews", StringComparison.Ordinal)..], "");
        var lines = ui02.Split('\n').Where(l => l.Contains("!important", StringComparison.Ordinal)).Select(l => l.Trim()).ToList();

        lines.Should().BeEquivalentTo(AuditedImportant, "every !important is audited: [hidden] wins over display, and two colour pairs beat calendar.css's forced inheritance");
    }

    // ---- past / today dimming ---------------------------------------------------------------------------------------------

    [Fact]
    public void PastDimming_MovesToTheNonAnnotationChildren_OnlyWhileAnnotationsAreOn()
    {
        var css = Css;

        // The whole-cell dimming (opacity .5 + grayscale) is switched off ONLY under [data-annotations-enabled] ...
        var cell = Rule(css, ".excel-calendar[data-annotations-enabled] .excel-calendar__cell--past");
        Declaration(cell, "opacity").Should().Be("1");
        Declaration(cell, "filter").Should().Be("none");
        // ... and applied to every child except the annotation layer, so a note keeps full contrast on a past day, and except
        // the + button, which has its own opacity rules in calendar.css (UI-02 fix round 1, I-3: the selector was deliberately
        // widened; CalendarAnnotationPastPlusTests pins the button's own share)
        var children = Rule(css, ".excel-calendar[data-annotations-enabled] .excel-calendar__cell--past > :not(.cal-annot):not(.excel-calendar__add-btn):not(.cal-annot__edit)");
        Declaration(children, "opacity").Should().Be("0.5");
        Declaration(Rule(css, ".excel-calendar[data-annotations-enabled] .excel-calendar__header-day--past > :not(.cal-annot)"), "opacity")
            .Should().Be("0.45");
        // never a bare (switch-independent) rule on the past classes
        Regex.IsMatch(css, @"(?m)^\.excel-calendar__(cell|header-day)--past[^{]*\{").Should().BeFalse(
            "a rule without [data-annotations-enabled] would change the switch-off grid");
    }

    // ---- the protected files -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("calendar.css")]
    [InlineData("components.css")]
    public void TheProtectedStylesheets_HoldNoAnnotationRule(string file)
    {
        var css = CssTestHelpers.ReadRepoFile("wwwroot", "css", file);

        css.Should().NotContain("cal-annot").And.NotContain("cal-notes-marker").And.NotContain("cal-ctx-ind");
    }

    // ---- hidden controls ------------------------------------------------------------------------------------------------------

    [Fact]
    public void HiddenControls_AreReallyHidden_EvenThoughTheyHaveTheirOwnDisplay()
    {
        var css = Css;

        Declaration(Rule(css, ".cal-annot [hidden]"), "display").Should().Be("none !important");
        Declaration(Rule(css, ".cal-ctx-ind[hidden]"), "display").Should().Be("none !important");
    }

    [Fact]
    public void ThePreview_IsClampedToTwoLines_AndTheHeaderBandToOne()
    {
        var css = Css;

        var text = Rule(css, ".cal-annot__text");
        Declaration(text, "-webkit-line-clamp").Should().Be("2");
        Declaration(text, "overflow").Should().Be("hidden");
        Declaration(Rule(css, ".cal-annot--header .cal-annot__text"), "white-space").Should().Be("nowrap");
    }
}
