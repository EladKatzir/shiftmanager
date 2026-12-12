using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// UI-02-FX: CSS guards for the defects the browser E2E of UI-02 found (review-UI-02-B F1, F2, F5, F7, F8, C29). Like the
/// earlier UI-02 CSS tests these read the stylesheets as text (no browser): the arithmetic the browser check later
/// confirms is done here from the real tokens and the real declarations, so a changed number cannot go unnoticed.
/// Only <c>calendar-annotations.css</c> is read for the rules under test; <c>calendar.css</c> is read, never changed.
/// </summary>
public class CalendarAnnotationFxStylesTests
{
    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string css) => CommentRegex.Replace(css, "");

    private static string Annotations => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css"));

    private static string Calendar => Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"));

    private static string Tokens => CssTestHelpers.ReadRepoFile("wwwroot", "css", "tokens.css");

    /// <summary>One style rule with the <c>@media</c> condition around it ("" at the top level).</summary>
    private sealed record Rule(string Media, string Selector, string Body)
    {
        /// <summary>The last declaration of <paramref name="property"/> (a later declaration of the same rule wins).</summary>
        public string? Declared(string property)
        {
            var all = Regex.Matches(Body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
            return all.Count == 0 ? null : all[^1].Groups["v"].Value.Trim();
        }
    }

    /// <summary>Every rule of the stylesheet, one per selector of a selector list, with its enclosing <c>@media</c> params
    /// (at most one level deep: the stylesheets here never nest further).</summary>
    private static List<Rule> Rules(string css)
    {
        var rules = new List<Rule>();
        void Walk(string text, string media)
        {
            var i = 0;
            while (i < text.Length)
            {
                var open = text.IndexOf('{', i);
                if (open < 0) break;
                var head = text[i..open].Trim();
                var depth = 1;
                var j = open + 1;
                while (j < text.Length && depth > 0)
                {
                    if (text[j] == '{') depth++;
                    else if (text[j] == '}') depth--;
                    j++;
                }
                var body = text[(open + 1)..(j - 1)];
                if (head.StartsWith("@media", StringComparison.Ordinal))
                    Walk(body, Regex.Replace(head[6..].Trim(), @"\s+", " "));
                else if (!head.StartsWith('@'))
                {
                    foreach (var selector in SplitSelectors(head))
                        rules.Add(new Rule(media, selector, body));
                }
                i = j;
            }
        }
        Walk(css, "");
        return rules;
    }

    /// <summary>Splits a selector list at the commas that are not inside parentheses (<c>:has(a, b)</c> stays whole).</summary>
    private static IEnumerable<string> SplitSelectors(string list)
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

    private static Rule One(List<Rule> rules, string selector, string media = "")
    {
        var found = rules.Where(r => r.Selector == selector && r.Media == media).ToList();
        found.Should().NotBeEmpty($"a rule for '{selector}'{(media.Length > 0 ? " in @media " + media : "")} must exist");
        // the rules of one selector in one media context, in source order, as one rule (a later declaration wins)
        return new Rule(media, selector, string.Join("\n", found.Select(r => r.Body)));
    }

    private static int Px(string? value)
    {
        value.Should().NotBeNull();
        var m = Regex.Match(value!, @"^(?<n>-?\d+(?:\.\d+)?)px$");
        m.Success.Should().BeTrue($"'{value}' must be a px length");
        return (int)double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
    }

    // ---- tokens + contrast (the pattern of CalendarAnnotationStylesTests) -----------------------------------------------

    private static string Block(string selectorStart)
    {
        var tokens = Tokens;
        var start = tokens.IndexOf(selectorStart, StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, selectorStart);
        var open = tokens.IndexOf('{', start);
        return tokens[open..tokens.IndexOf("\n}", open, StringComparison.Ordinal)];
    }

    private static string Hex(string block, string name)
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

    private static string TokenName(string? value)
    {
        value.Should().NotBeNull();
        var m = Regex.Match(value!, @"^var\((?<t>--[a-z0-9-]+)\)$");
        m.Success.Should().BeTrue($"'{value}' must be a bare var(--token): an explicit pair, never inherit / currentColor / transparent");
        return m.Groups["t"].Value;
    }

    // ---- F1: the annotation text inside a date-header band ----------------------------------------------------------------

    /// <summary>Today's band is --accent with white text (2.96:1 in the light theme, 1.7:1 in the dark one) and the dark theme's
    /// normal band is --primary (#5B9BD5, 2.96:1): the annotation text cannot inherit the band's colour. It carries its own pair
    /// in every band, whatever the band is (normal, weekend, today, past), so there is nothing left to check per variant.</summary>
    [Theory]
    [InlineData(":root {", "light")]
    [InlineData(":root[data-theme=\"dark\"] {", "dark")]
    public void TheAnnotationTextInADateHeader_CarriesItsOwnPair_WithAnAaRatio(string themeBlock, string theme)
    {
        var rules = Rules(Annotations);
        var block = Block(themeBlock);

        foreach (var selector in new[]
                 {
                     ".cal-annot--header .cal-annot__expand",
                     ".cal-annot--header .cal-annot--inherited",
                     ".cal-annot--header .cal-annot__draft"
                 })
        {
            var rule = One(rules, selector);
            var background = TokenName(rule.Declared("background"));
            var foreground = TokenName(rule.Declared("color"));
            var ratio = Contrast(Hex(block, background), Hex(block, foreground));
            ratio.Should().BeGreaterThanOrEqualTo(4.5, $"{selector}: {foreground} on {background} in the {theme} theme (WCAG 1.4.3, small text)");
        }
    }

    [Fact]
    public void TheBandItself_StillFailsTheRatio_SoTheOwnPairIsNotOptional()
    {
        // The reason for F1, kept as arithmetic: white on the band colours the grid paints (calendar.css) is below AA where the
        // header is --accent (today) and, in the dark theme, --primary (every header). The fix must not depend on the band.
        var light = Block(":root {");
        var dark = Block(":root[data-theme=\"dark\"] {");

        Contrast(Hex(light, "--accent"), Hex(light, "--primary-contrast")).Should().BeLessThan(4.5, "today's band, light theme (measured 2.96:1)");
        Contrast(Hex(dark, "--accent"), Hex(dark, "--primary-contrast")).Should().BeLessThan(4.5, "today's band, dark theme");
        Contrast(Hex(dark, "--primary"), Hex(dark, "--primary-contrast")).Should().BeLessThan(4.5, "the normal band, dark theme");
    }

    [Fact]
    public void TheHeaderBandsOwnPair_IsNotBeatenByAnImportantInheritance()
    {
        // The band container keeps its audited !important colour (today); the three text carriers set their own colour without
        // !important and sit one level below it, so they are not subject to it (a descendant's own declaration wins over inheritance).
        var rules = Rules(Annotations);
        foreach (var selector in new[] { ".cal-annot--header .cal-annot__expand", ".cal-annot--header .cal-annot--inherited", ".cal-annot--header .cal-annot__draft" })
            One(rules, selector).Declared("color").Should().NotContain("!important");
    }

    // ---- F8: z-order (05 §9) ------------------------------------------------------------------------------------------------

    private static int ZToken(string name)
    {
        var m = Regex.Match(Tokens, @"(?<![\w-])" + Regex.Escape(name) + @"\s*:\s*(\d+)\s*;");
        m.Success.Should().BeTrue($"{name} must be a number in tokens.css");
        return int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>The value of a z-index declaration made only of tokens: <c>var(--z-x)</c> or <c>calc(var(--z-x) +/- n)</c>.</summary>
    private static int EvalZ(string value)
    {
        var m = Regex.Match(value, @"^(?:var\((?<t>--z-[a-z-]+)\)|calc\(var\((?<t2>--z-[a-z-]+)\)\s*(?<op>[+-])\s*(?<n>\d+)\))$");
        m.Success.Should().BeTrue($"'{value}' must be a z token (var(--z-*) or calc(var(--z-*) +/- n)), never a literal");
        if (m.Groups["t"].Success)
            return ZToken(m.Groups["t"].Value);
        var n = int.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
        return ZToken(m.Groups["t2"].Value) + (m.Groups["op"].Value == "+" ? n : -n);
    }

    [Fact]
    public void ThePopoverZIndex_IsBuiltFromTheZTokens()
    {
        var popover = One(Rules(Annotations), ".cal-annot-popover");

        EvalZ(popover.Declared("z-index")!).Should().BeGreaterThan(0);
    }

    [Fact]
    public void ThePopover_SitsAboveTheGridAndTheStickyTiers_AndBelowTheBottomSheetAndEveryDialog()
    {
        // 05 §9, low -> high: grid, sticky thead, pinned notes aside, editor overlay and expand popover, bottom sheet, modal dialogs.
        var z = EvalZ(One(Rules(Annotations), ".cal-annot-popover").Declared("z-index")!);

        foreach (var sticky in new[] { "--z-sticky-col", "--z-sticky", "--z-sticky-group", "--z-sticky-header", "--z-sticky-corner" })
            z.Should().BeGreaterThan(ZToken(sticky), $"above {sticky} (the thead and the sticky label column)");

        z.Should().BeLessThan(ZToken("--z-modal-backdrop"), "below every modal backdrop");
        z.Should().BeLessThan(ZToken("--z-modal"), "below modal dialogs (the clash dialog, FeedbackModal)");

        // The bottom sheet is styled with literals in calendar.css (1040 backdrop, 1050 content): read them, do not assume them.
        var calendar = Rules(Calendar);
        foreach (var selector in new[] { ".bottom-sheet__backdrop", ".bottom-sheet__content" })
        {
            var sheet = Convert.ToInt32(One(calendar, selector).Declared("z-index"), CultureInfo.InvariantCulture);
            z.Should().BeLessThan(sheet, $"below {selector}");
        }

        // FeedbackModal draws its backdrop and dialog at --z-modal + 1 and + 2 (feedback-modal.js).
        var feedback = CssTestHelpers.ReadRepoFile("wwwroot", "js", "feedback-modal.js");
        feedback.Should().Contain("calc(var(--z-modal, 1050) + 1)");
        z.Should().BeLessThan(ZToken("--z-modal") + 1);
    }

    // ---- F2: nothing overlaps the inherited line ------------------------------------------------------------------------------

    private static int CellPadding()
    {
        One(Rules(Calendar), ".excel-calendar__cell").Declared("padding").Should().Be("var(--space-2)");
        var m = Regex.Match(Tokens, @"--space-2:\s*(?<r>[\d.]+)rem");
        m.Success.Should().BeTrue();
        return (int)(double.Parse(m.Groups["r"].Value, CultureInfo.InvariantCulture) * 16);
    }

    private const int Gap = 2;

    private static string CellInheritedSelector(string child) =>
        ".cal-annot:not(.cal-annot--header):not(.cal-annot--compact):has(> " + child + ") > .cal-annot--inherited";

    [Fact]
    public void TheInheritedLine_StartsPastTheExpandButton_WhenItIsShown()
    {
        var rules = Rules(Annotations);
        var expand = One(rules, ".cal-annot__expand");
        var selector = CellInheritedSelector(".cal-annot__expand:not([hidden])");

        // The expand control is absolute at the cell's bottom inline-start corner: [inset, inset + size] from the padding edge.
        // The inherited line is the cell's last line, laid out from the cell's padding: its margin has to cover the difference.
        var fine = Px(expand.Declared("inset-inline-start")) + Px(expand.Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, selector).Declared("margin-inline-start")).Should().BeGreaterThanOrEqualTo(fine, "fine pointer: 16 px control");

        var coarse = Px(expand.Declared("inset-inline-start")) + Px(One(rules, ".cal-annot__expand", "(pointer: coarse)").Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, selector, "(pointer: coarse)").Declared("margin-inline-start")).Should().BeGreaterThanOrEqualTo(coarse, "coarse pointer: 20 px control");
    }

    [Fact]
    public void TheInheritedLine_EndsBeforeThePencil_OfAWriter()
    {
        var rules = Rules(Annotations);
        var edit = One(rules, ".cal-annot__edit");
        var selector = CellInheritedSelector(".cal-annot__edit");

        var fine = Px(edit.Declared("inset-inline-end")) + Px(edit.Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, selector).Declared("margin-inline-end")).Should().BeGreaterThanOrEqualTo(fine);

        var coarse = Px(edit.Declared("inset-inline-end")) + Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, selector, "(pointer: coarse)").Declared("margin-inline-end")).Should().BeGreaterThanOrEqualTo(coarse);
    }

    [Fact]
    public void TheInheritedLineReserve_NeverChangesARowsHeight()
    {
        // Only inline margins: the line stays one nowrap line, so a column of any width gives the same row height.
        var rules = Rules(Annotations).Where(r => r.Selector.Contains("> .cal-annot--inherited", StringComparison.Ordinal) && r.Selector.Contains(":has(", StringComparison.Ordinal)).ToList();

        rules.Should().NotBeEmpty();
        foreach (var rule in rules)
            Regex.Matches(rule.Body, @"(?<![\w-])([a-z-]+)\s*:").Select(m => m.Groups[1].Value)
                .Should().OnlyContain(p => p == "margin-inline-start" || p == "margin-inline-end", rule.Selector);
    }

    // ---- F5: the marker and the + in the 60 px month column ---------------------------------------------------------------------

    [Fact]
    public void InTheMonthView_OnACoarsePointer_TheMarkerAndThePlusLeaveNoOverlap()
    {
        var annotations = Rules(Annotations);
        var calendar = Rules(Calendar);

        // The month column is 60 px (calendar.css .excel-calendar--compact .excel-calendar__header-day min-width) and the cell's
        // border is 1 px per side: the controls are placed in the 58 px PADDING box.
        One(calendar, ".excel-calendar--compact .excel-calendar__header-day").Declared("min-width").Should().Be("60px");
        var border = Px(Regex.Match(One(calendar, ".excel-calendar__cell").Declared("border")!, @"^(\d+px)").Groups[1].Value);
        var box = 60 - 2 * border;

        var markerInset = Px(One(annotations, ".excel-calendar--compact .cal-notes-marker", "(pointer: coarse)").Declared("inset-inline-start"));
        var markerWidth = Px(One(annotations, ".cal-notes-marker", "(pointer: coarse)").Declared("min-inline-size"));

        var plus = Px(One(calendar, ".excel-calendar__add-btn", "(pointer: coarse)").Declared("width"));
        var plusInset = Px(One(annotations, ".excel-calendar--compact[data-annotations-enabled] .excel-calendar__add-btn", "(pointer: coarse)").Declared("inset-inline-end"));

        var gap = box - (markerInset + markerWidth) - (plus + plusInset);
        gap.Should().BeGreaterThanOrEqualTo(0, $"marker [{markerInset}, {markerInset + markerWidth}] and + in a {box} px padding box: gap {gap} px");
    }

    [Fact]
    public void ATwoDigitCount_StillFitsTheMarkersBox_InTheMonthView()
    {
        // 11 px bold digits are about 7 px wide: "99" is 14 px, so the 20 px minimum must hold with the compact padding.
        var rule = One(Rules(Annotations), ".excel-calendar--compact .cal-notes-marker", "(pointer: coarse)");

        (Px(rule.Declared("padding-inline")) * 2 + 14).Should().BeLessThanOrEqualTo(20, "two digits must not widen the marker past its 20 px box");
    }

    [Fact]
    public void TheMarkersVisualSize_IsUnchanged()
    {
        var rules = Rules(Annotations);

        Px(One(rules, ".cal-notes-marker").Declared("block-size")).Should().Be(16);
        Px(One(rules, ".cal-notes-marker", "(pointer: coarse)").Declared("block-size")).Should().Be(20);
        Px(One(rules, ".cal-notes-marker", "(pointer: coarse)").Declared("min-inline-size")).Should().Be(20);
    }

    // ---- F7: an empty writable header costs no height at rest -----------------------------------------------------------------

    private const string EmptyHeader =
        ".cal-annot--header:not(:has(> .cal-notes-marker, > .cal-annot__expand, > .cal-annot--inherited, > .cal-annot__draft))";

    [Fact]
    public void TheCauseOfTheExtraHeaderHeight_IsTheInFlowBandAndItsPencil_NotTheOpacity()
    {
        // 82 px against 64 px = 18 px = the band's 2 px top margin + the 16 px pencil, both IN FLOW: opacity cannot change that.
        var rules = Rules(Annotations);
        One(rules, ".cal-annot--header").Declared("margin-block-start").Should().Be("2px");
        One(rules, ".cal-annot--header .cal-annot__edit").Declared("position").Should().Be("static");
        Px(One(rules, ".cal-annot__edit").Declared("block-size")).Should().Be(16);
    }

    [Fact]
    public void AnEmptyHeaderBand_LeavesTheFlow_SoItAddsNoHeight()
    {
        var rules = Rules(Annotations);

        var empty = One(rules, EmptyHeader);
        empty.Declared("position").Should().Be("absolute");
        empty.Declared("margin-block-start").Should().Be("0", "no 2 px margin either");
        One(rules, ".excel-calendar[data-annotations-enabled] .excel-calendar__header-day").Declared("position")
            .Should().Be("relative", "the th is the containing block of the absolute band");
    }

    [Fact]
    public void TheHeaderPencil_FollowsThePencilRule_HiddenAtRestWithAFinePointerShownOnHoverAndFocus()
    {
        var rules = Rules(Annotations);

        // No header rule may show the pencil at rest (the old `.cal-annot--header .cal-annot__edit { opacity: 1 }`).
        rules.Where(r => r.Media == "" && r.Selector.Contains(".cal-annot--header", StringComparison.Ordinal) && r.Selector.EndsWith(".cal-annot__edit", StringComparison.Ordinal))
            .Should().OnlyContain(r => r.Declared("opacity") == null, "opacity:1 at rest is the always-visible pencil of F7");
        One(rules, ".cal-annot__edit").Declared("opacity").Should().Be("0");

        var reveal = rules.Where(r => r.Media == "" && r.Declared("opacity") == "1").Select(r => r.Selector).ToList();
        reveal.Should().Contain(".excel-calendar__header-day:hover .cal-annot__edit");
        reveal.Should().Contain(".excel-calendar__header-day:focus-within .cal-annot__edit");
    }

    [Fact]
    public void OnACoarsePointer_TheEmptyHeaderBandStaysInFlow_AndThePencilIsVisible()
    {
        var rules = Rules(Annotations);

        One(rules, EmptyHeader, "(pointer: coarse)").Declared("position").Should().Be("static", "reachable and clear of the day name on touch");
        One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("opacity").Should().Be("1");
    }

    // ---- C29: a 24 x 24 hit area for the note marker, only where it moves nothing ------------------------------------------------

    private const string CellMarker = ".excel-calendar:not(.excel-calendar--compact) .cal-annot:not(.cal-annot--header) > .cal-notes-marker";

    [Fact]
    public void OnACoarsePointer_TheCellMarkerHasA24PxBox_WithTheSameVisiblePill()
    {
        var rules = Rules(Annotations);
        var marker = One(rules, CellMarker, "(pointer: coarse)");

        // border-box: a 2 px transparent border around the unchanged 20 px pill (painted inside the padding box only).
        marker.Declared("min-inline-size").Should().Be("24px");
        marker.Declared("block-size").Should().Be("24px");
        marker.Declared("border").Should().Be("2px solid transparent");
        marker.Declared("background-clip").Should().Be("padding-box");
        // the box grew by 2 px on every side, so the offsets shrink by the same 2 px: the pill does not move
        Px(marker.Declared("inset-block-start")).Should().Be(Px(One(rules, ".cal-notes-marker").Declared("inset-block-start")) - 2);
        Px(marker.Declared("inset-inline-start")).Should().Be(Px(One(rules, ".cal-notes-marker").Declared("inset-inline-start")) - 2);
    }

    [Fact]
    public void TheMonthViewAndTheHeaderBand_KeepTheMarkerAsItWas()
    {
        var rules = Rules(Annotations);

        // the month column has no room (2 + 20 + 36 + 2 in 58 px) and a header marker is in flow (a 24 px box would grow the header)
        CellMarker.Should().Contain(":not(.excel-calendar--compact)").And.Contain(":not(.cal-annot--header)");
        rules.Where(r => r.Media == "(pointer: coarse)" && r.Selector.Contains("cal-notes-marker", StringComparison.Ordinal) && r.Selector != CellMarker)
            .Should().OnlyContain(r => r.Declared("min-inline-size") != "24px" && r.Declared("block-size") != "24px");
    }
}
