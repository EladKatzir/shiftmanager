using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// LEG-03 CSS guards: what a person note (type B) looks like when it opens its details lives ONLY in the LEG-03 section at
/// the end of <c>wwwroot/css/calendar-annotations.css</c> (linked with the switch on, cache-busted) — never in
/// <c>calendar.css</c> / <c>components.css</c> (pulled in by an uncached <c>@import</c>). A chip or badge that opens
/// something says so with a pointer and changes no box metric (the date header's height is published as a CSS variable and
/// the badge sits in a tight cell). Every coloured background carries its own explicit text colour with a WCAG AA ratio in
/// the light AND the dark theme (the project's contrast rule): the danger button is the case that bites, because the
/// theme's <c>--danger-text</c> on <c>--danger</c> is white on a light red in the dark theme (about 2.4:1).
/// </summary>
public class LegacyNoteDetailsStylesTests
{
    private const string Banner = "LEG-03";
    private const string ChipSelector = ".excel-calendar[data-legacy-note-scope] .excel-calendar__assignment[data-legacy-note=\"B\"]";
    private const string BadgeSelector = ".excel-calendar[data-legacy-note-scope] .excel-calendar__text-entry[data-legacy-note=\"B\"]";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Raw => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    /// <summary>The LEG-03 section: from its banner to the next banner (or the end), comments stripped.</summary>
    private static string Section
    {
        get
        {
            var raw = Raw;
            var label = raw.IndexOf(Banner + ":", StringComparison.Ordinal);
            label.Should().BeGreaterThan(-1, "the section is labelled");
            var start = raw.LastIndexOf("/*", label, StringComparison.Ordinal);
            var next = raw.IndexOf("/* ====", label, StringComparison.Ordinal);
            return CommentRegex.Replace(next < 0 ? raw[start..] : raw[start..next], "");
        }
    }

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
    public void TheProtectedStylesheets_HoldNoLegacyNoteDetailsRule(string file)
    {
        var css = CssTestHelpers.ReadRepoFile("wwwroot", "css", file);

        css.Should().NotContain("data-legacy-note").And.NotContain("assignment-details__delete").And.NotContain("assignment-details__confirm");
    }

    [Fact]
    public void TheSection_IsTheLastOneOfTheFile_AndNeedsNoImportant()
    {
        var raw = Raw;
        var label = raw.IndexOf(Banner + ":", StringComparison.Ordinal);
        label.Should().BeGreaterThan(-1);
        raw.IndexOf("/* ====", label, StringComparison.Ordinal).Should().Be(-1,
            "LEG-03 appends its banner at the end of the file; a later task appends after it, and this test then judges only up to that banner");
        Section.Should().NotContain("!important");
    }

    [Fact]
    public void TheSection_UsesLogicalPropertiesOnly()
    {
        Regex.IsMatch(Section, @"(?<![\w-])(margin|padding|border)-(left|right|top|bottom)\s*:").Should().BeFalse("RTL-safe logical properties only");
        Regex.IsMatch(Section, @"(?<![\w-])(left|right|top|bottom|text-align)\s*:\s*(left|right)?").Should().BeFalse();
    }

    [Fact]
    public void TheSection_UsesTokensForEveryColour()
    {
        Regex.IsMatch(Section, @"#[0-9A-Fa-f]{3,8}\b|rgba?\(|hsla?\(").Should().BeFalse("colours come from the theme tokens");
    }

    // ---- the chip and the badge: a pointer, no box metric ---------------------------------------------------------------------

    [Theory]
    [InlineData(ChipSelector)]
    [InlineData(BadgeSelector)]
    public void ANoteThatOpensItsDetails_SaysSoWithAPointer_AndChangesNoBoxMetric(string selector)
    {
        var body = Rule(Section, selector);

        Declaration(body, "cursor").Should().Be("pointer");
        foreach (var metric in new[]
                 {
                     "padding", "margin", "font-size", "font-weight", "line-height", "height", "min-height", "max-height", "width",
                     "min-width", "gap", "display", "letter-spacing", "transform", "position", "border"
                 })
        {
            Regex.IsMatch(body, @"(?<![\w-])" + Regex.Escape(metric) + @"\s*:").Should().BeFalse(
                $"'{metric}' would change the box of a chip or badge that sits in a tight cell");
        }
    }

    // ---- R126 / AC 20: "styled as legacy" — the look LEG-01 gave a legacy day note, on a person note -----------------------------------

    [Theory]
    [InlineData(ChipSelector)]
    [InlineData(BadgeSelector)]
    public void ANote_WearsTheLegacyLookOfLeg01_SoftSurface_OwnTextColour_Italic(string selector)
    {
        var body = Rule(Section, selector);

        Declaration(body, "background").Should().Be("var(--surface-soft)", "LEG-01's legacy surface");
        Declaration(body, "color").Should().Be("var(--text)", "a coloured background states its own text colour");
        Declaration(body, "font-style").Should().Be("italic");
    }

    // ---- UI-02-FX2 AF-4 (LEG-03 browser finding F1): the chip's box is the same with the switch on and off ----------------------------------
    //
    // The first LEG-03 design gave the chip a dashed edge by declaring `border-inline-start-style: dashed` ("only the STYLE and COLOUR of
    // the accent edge it already has"). The premise is false: with the switch OFF a flagged chip has NO start edge at all (the browser read
    // 0px), so the declared style gave it a 3px one (the initial `medium` width) - the chip grew by 3px in the line and moved its text. The
    // tests below pin the premise (why there is no edge to restyle) and the rule that follows from it (the chip declares no border and no
    // outline, anywhere in the stylesheet): a width cannot come back by a later "style only" declaration.

    private static readonly Regex EdgeProperty = new(@"(?<![\w-])(?<p>(?:border|outline)[\w-]*)\s*:", RegexOptions.Compiled);

    [Fact]
    public void TheChipRule_DeclaresNoBorderAndNoOutline_SoItsBoxIsTheSameWithTheSwitchOnAndOff()
    {
        // any border-*-style / -color / -width, the shorthands, and outline (which does not take room but is a dashed edge by another
        // name where the rule of LEG-03 is "a dashed edge only where an edge already has width")
        var body = Rule(Section, ChipSelector);

        EdgeProperty.Matches(body).Select(m => m.Groups["p"].Value).Should().BeEmpty(
            "the chip has no start edge to restyle with the switch off: ANY border declaration gives it one (width medium = 3px) and changes its box");
    }

    [Fact]
    public void NoRuleOfTheStylesheet_ThatReachesAFlaggedChip_DeclaresABorderOrAnOutline()
    {
        var css = CommentRegex.Replace(Raw, "");
        var offenders = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            if (m.Groups["sel"].Value.TrimStart().StartsWith('@')) continue;
            var properties = EdgeProperty.Matches(m.Groups["body"].Value).Select(x => x.Groups["p"].Value).ToList();
            if (properties.Count == 0) continue;
            foreach (var selector in SplitTopLevel(m.Groups["sel"].Value))
            {
                // the subject is the last compound; a chip is `.excel-calendar__assignment` exactly (`__assignment-name` is another element)
                if (Regex.IsMatch(Subject(selector), @"\.excel-calendar__assignment(?![\w-])"))
                    offenders.Add(selector + " { " + string.Join(", ", properties) + " }");
            }
        }

        offenders.Should().BeEmpty("a chip's border is calendar.css's: with the switch on the annotation stylesheet adds no edge, no width, no style");
    }

    [Fact]
    public void ThePremise_AFlaggedChipHasNoStartEdgeWithTheSwitchOff_BecauseTheGenericRuleBeatsTheExplicitOneAndIsInvalidAtComputedValueTime()
    {
        var calendar = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");
        const string Generic = ".excel-calendar__assignment[data-role-color]:not([data-role-color=\"\"])";
        const string Explicit = ".excel-calendar__assignment[data-role-color=\"text-entry\"]";

        // 1. the generic rule draws the edge from the variable the chip's style attribute sets ...
        Declaration(Rule(calendar, Generic), "border-inline-start").Should().Be("3px solid var(--_role-color, var(--border))");
        // 2. ... the explicit text-entry rule (calendar.css:4521) would give a dotted edge, but it is LESS specific, so it loses the cascade
        //    for border-inline-start, and an invalid-at-computed-value-time declaration does not fall back to a lower rule: it computes to none
        Declaration(Rule(calendar, Explicit), "border-inline-start").Should().StartWith("3px dotted");
        Specificity(Generic).Should().BeGreaterThan(Specificity(Explicit), "the generic rule outranks the explicit one (0,3,0 against 0,2,0)");
        // 3. and the value of the variable on EVERY flagged chip is not a colour (a flagged chip is a text-entry chip: _CalendarRow.cshtml)
        var style = ShiftManager.ViewComponents.ExcelCalendarChipStyle.SafeRoleColorStyle("text-entry");
        style.Should().Be("--_role-color: text-entry");
        Regex.IsMatch(style!, @"#[0-9A-Fa-f]{6}$").Should().BeFalse("a role token is not a colour, so var(--_role-color) is invalid there");
        var row = CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "_CalendarRow.cshtml");
        row.Should().Contain("if (assignment.Role == \"text-entry\" && LegacyNoteAttributes(assignment.Id) is { } noteAttributes)",
            "only a text-entry chip is ever flagged data-legacy-note=\"B\"");
    }

    /// <summary>The specificity of a selector as (ids, classes + attributes + pseudo-classes) packed in one number: the arguments of
    /// :not() count, :where() does not. Enough for the compound selectors of these stylesheets.</summary>
    private static int Specificity(string selector)
    {
        var s = Regex.Replace(selector, @":where\([^)]*\)", "");
        var ids = Regex.Matches(s, @"#[\w-]+").Count;
        var classes = Regex.Matches(s, @"\.[\w-]+").Count + Regex.Matches(s, @"\[[^\]]*\]").Count
            + Regex.Matches(s, @":(?!not\b|is\b|has\b|where\b)[a-z-]+").Count;
        return ids * 100 + classes;
    }

    /// <summary>The selectors of a list (split at the commas outside parentheses).</summary>
    private static IEnumerable<string> SplitTopLevel(string list)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < list.Length; i++)
        {
            if (list[i] == '(') depth++;
            else if (list[i] == ')') depth--;
            else if (list[i] == ',' && depth == 0)
            {
                yield return Regex.Replace(list[start..i].Trim(), @"\s+", " ");
                start = i + 1;
            }
        }
        yield return Regex.Replace(list[start..].Trim(), @"\s+", " ");
    }

    /// <summary>The last compound selector (after the last combinator that is outside parentheses and brackets).</summary>
    private static string Subject(string selector)
    {
        var depth = 0;
        var cut = 0;
        for (var i = 0; i < selector.Length; i++)
        {
            var c = selector[i];
            if (c is '(' or '[') depth++;
            else if (c is ')' or ']') depth--;
            else if (depth == 0 && (c is ' ' or '>' or '+' or '~')) cut = i + 1;
        }
        return selector[cut..];
    }

    [Fact]
    public void TheChip_ReadsLegacyWithADashedUnderlineOfItsName_LikeTheBadge_AndSetsNoBoxMetric()
    {
        // the chip has no edge to dash (AF-4), so its dashed cue is the one the badge has: a text decoration, which takes no room
        const string NameSelector = ChipSelector + " .excel-calendar__assignment-name";
        var body = Rule(Section, NameSelector);

        Declaration(body, "text-decoration-line").Should().Be("underline");
        Declaration(body, "text-decoration-style").Should().Be("dashed");
        Declaration(body, "text-decoration-color").Should().Be("var(--border-strong)");
        Declaration(Rule(Section, NameSelector + ":hover"), "text-decoration-style").Should().Be("solid", "as the badge does");
        foreach (var metric in new[] { "padding", "margin", "font-size", "font-weight", "line-height", "height", "width", "display", "letter-spacing", "gap" })
            Regex.IsMatch(body, @"(?<![\w-])" + Regex.Escape(metric) + @"\s*:").Should().BeFalse($"'{metric}' would change the box of the chip");
        EdgeProperty.Matches(body).Should().BeEmpty();
    }

    [Fact]
    public void TheBadge_GetsADashedUnderline_NotABorder_SoItsBoxStaysTheSame()
    {
        // the 📝 text badge has no border at all: adding one would change the cell's height. A dashed underline is the same cue
        var body = Rule(Section, BadgeSelector);

        Declaration(body, "text-decoration-line").Should().Be("underline");
        Declaration(body, "text-decoration-style").Should().Be("dashed");
        Declaration(body, "text-decoration-color").Should().Be("var(--border-strong)");
        Regex.IsMatch(body, @"(?<![\w-])(border|outline|box-shadow)[\w-]*\s*:").Should().BeFalse();
    }

    [Theory]
    [InlineData(":root {", "light", ChipSelector)]
    [InlineData(":root[data-theme=\"dark\"] {", "dark", ChipSelector)]
    [InlineData(":root {", "light", BadgeSelector)]
    [InlineData(":root[data-theme=\"dark\"] {", "dark", BadgeSelector)]
    public void TheLegacyNote_TextOnItsSoftSurface_HasAnAaRatio_InBothThemes(string themeBlock, string theme, string selector)
    {
        var body = Rule(Section, selector);
        var block = Block(themeBlock);

        var background = VarName(Declaration(body, "background"));
        var color = VarName(Declaration(body, "color"));
        Contrast(Token(block, background), Token(block, color)).Should().BeGreaterThanOrEqualTo(4.5,
            $"{color} on {background} in the {theme} theme (WCAG AA)");
    }

    [Fact]
    public void TheChipRule_IsMoreSpecificThanTheDarkThemeRuleOfCalendarCss_SoItWinsWithoutImportant()
    {
        // calendar.css: [data-theme="dark"] .excel-calendar__assignment[data-role-color="text-entry"]  = 1 class + 2 attributes + ... (0,3,0)
        // this rule: .excel-calendar[data-legacy-note-scope] .excel-calendar__assignment[data-legacy-note="B"]  = (0,4,0)
        ChipSelector.Split(' ').Sum(part => Regex.Matches(part, @"\.[\w-]+|\[[^\]]+\]").Count).Should().BeGreaterThan(3);
        Section.Should().NotContain("!important");
    }

    [Fact]
    public void TheSection_NeverStylesAnUnflaggedChip()
    {
        // every selector that names a chip or a badge says data-legacy-note: with the switch off nothing carries it
        foreach (Match m in Regex.Matches(Section, @"(?<sel>[^{};]+?)\s*\{"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(',').Select(s => s.Trim()))
            {
                if (selector.Contains("excel-calendar__assignment", StringComparison.Ordinal) || selector.Contains("excel-calendar__text-entry", StringComparison.Ordinal))
                    selector.Should().Contain("data-legacy-note", "a chip rule of this section may only reach a chip the server flagged");
            }
        }
    }

    // ---- the popover's additions ------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePopoverActions_AreSeparatedFromTheText_AndWrap()
    {
        var body = Rule(Section, ".assignment-details__actions");

        Declaration(body, "display").Should().Be("flex");
        Declaration(body, "flex-wrap").Should().Be("wrap");
        Declaration(body, "border-block-start").Should().Be("1px solid var(--border)");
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

    private static string VarName(string value)
    {
        var m = Regex.Match(value, @"^var\((?<n>--[a-z0-9-]+)\)$");
        m.Success.Should().BeTrue($"'{value}' must be a bare theme token");
        return m.Groups["n"].Value;
    }

    [Theory]
    [InlineData(":root {", "light", ".assignment-details__button")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark", ".assignment-details__button")]
    [InlineData(":root {", "light", ".assignment-details__button--danger")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark", ".assignment-details__button--danger")]
    public void EveryButtonOfThePopover_StatesItsOwnTextColour_WithAnAaRatio(string themeBlock, string theme, string selector)
    {
        var body = Rule(Section, selector);
        var block = Block(themeBlock);

        var background = VarName(Declaration(body, "background"));
        var color = VarName(Declaration(body, "color"));
        Contrast(Token(block, background), Token(block, color)).Should().BeGreaterThanOrEqualTo(4.5,
            $"{selector}: {color} on {background} in the {theme} theme (WCAG AA)");
    }

    [Fact]
    public void TheDangerButton_DoesNotUseTheThemesDangerTextOnTheDangerFill()
    {
        // --danger-text (white) on --danger is ~2.4:1 in the dark theme: the soft fill with the danger colour is the AA pair
        var body = Rule(Section, ".assignment-details__button--danger");

        Declaration(body, "background").Should().Be("var(--danger-soft)");
        Declaration(body, "color").Should().Be("var(--danger)");
    }

    [Theory]
    [InlineData(":root {", "light")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark")]
    public void TheAuthorAndConfirmLines_UseTextPairsOfThePopoverSurface(string themeBlock, string theme)
    {
        var block = Block(themeBlock);
        var surface = Token(block, "--surface-elevated");

        foreach (var selector in new[] { ".assignment-details__author", ".assignment-details__confirm" })
        {
            var color = VarName(Declaration(Rule(Section, selector), "color"));
            Contrast(surface, Token(block, color)).Should().BeGreaterThanOrEqualTo(4.5,
                $"{selector} text ({color}) on the popover surface in the {theme} theme (WCAG AA)");
        }
    }
}
