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
        if (value == "0") return 0;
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

        // The expand control is absolute at the cell's bottom inline-start corner: [inset, inset + size] from the padding edge.
        // The inherited line is the cell's last line, laid out from the cell's padding. UI-02-FX2 AF-1: the line sits inside the
        // container, whose inline-start padding covers the difference (the line adds no margin of its own: that would reserve twice).
        var fine = Px(expand.Declared("inset-inline-start")) + Px(expand.Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, CellPreview).Declared("padding-inline-start")).Should().BeGreaterThanOrEqualTo(fine, "fine pointer: 16 px control");

        var coarse = Px(expand.Declared("inset-inline-start")) + Px(One(rules, ".cal-annot__expand", "(pointer: coarse)").Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, CellPreview, "(pointer: coarse)").Declared("padding-inline-start")).Should().BeGreaterThanOrEqualTo(coarse, "coarse pointer: 20 px control");
        rules.Where(r => r.Selector == CellInheritedSelector(".cal-annot__expand:not([hidden])")).Should().BeEmpty("no second reserve on the line itself");
    }

    [Fact]
    public void TheInheritedLine_EndsBeforeThePencil_OfAWriter()
    {
        var rules = Rules(Annotations);
        var edit = One(rules, ".cal-annot__edit");
        var selector = CellInheritedSelector(".cal-annot__edit");

        var fine = Px(edit.Declared("inset-inline-end")) + Px(edit.Declared("min-inline-size")) + Gap - CellPadding();
        Px(One(rules, selector).Declared("margin-inline-end")).Should().BeGreaterThanOrEqualTo(fine);

        // coarse (UI-02-FX2 AF-1): the line's end offset is the container's end padding plus the line's own margin (reset to 0 there)
        var coarse = Px(edit.Declared("inset-inline-end")) + Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("min-inline-size")) + Gap - CellPadding();
        var ownMargin = rules.Where(r => r.Selector == selector && r.Media == "(pointer: coarse)").Select(r => r.Declared("margin-inline-end")).LastOrDefault(v => v != null)
                        ?? One(rules, selector).Declared("margin-inline-end");
        (Px(One(rules, CellPencilPreview, "(pointer: coarse)").Declared("padding-inline-end")) + Px(ownMargin)).Should().BeGreaterThanOrEqualTo(coarse);
    }

    [Fact]
    public void TheInheritedLineReserve_NeverChangesARowsHeight()
    {
        // Only inline margins: the line stays one nowrap line, so a column of any width gives the same row height.
        var rules = Rules(Annotations).Where(r => Regex.IsMatch(r.Selector, @"^\.cal-annot:not.*\) > \.cal-annot--inherited$")).ToList();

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
        var plusInset = Px(One(annotations, ".excel-calendar[data-annotations-enabled].excel-calendar--compact .excel-calendar__add-btn", "(pointer: coarse)").Declared("inset-inline-end"));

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
    public void TheCappedCount99Plus_StillFitsTheMarkersBox_InTheMonthView()
    {
        // The partial shows at most "99+" (CellAnnotationMarkerCountCapTests): three glyphs of at most 0.6 em at the marker's 11 px
        // bold text are 19.8 px, so the month column's 20 px box holds it only with no inline padding (a 2 px gap to the + stays).
        var rules = Rules(Annotations);
        var rule = One(rules, ".excel-calendar--compact .cal-notes-marker", "(pointer: coarse)");
        One(rules, ".cal-notes-marker").Declared("font-size").Should().Be("0.6875rem");

        (3 * 0.6 * 11 + Px(rule.Declared("padding-inline")) * 2).Should().BeLessThanOrEqualTo(Px(One(rules, ".cal-notes-marker", "(pointer: coarse)").Declared("min-inline-size")));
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

    // Fix round 1: where the empty band sits depends on the grid. Week / day grids (>= 100 px columns) put it in the date line;
    // the month grid (a 60 px column) keeps the top corner on a fine pointer and the flow on a coarse one.
    private const string WeekEmptyHeader = ".excel-calendar:not(.excel-calendar--compact) " + EmptyHeader;
    private const string MonthEmptyHeader = ".excel-calendar--compact " + EmptyHeader;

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
    public void OnACoarsePointer_TheEmptyHeaderBandLeavesTheFlowToo_OnlyTheMonthColumnKeepsIt()
    {
        var rules = Rules(Annotations);

        // Review round 1 (important 1): the ruling "an empty writable header adds NO height" is not pointer-qualified, and the
        // pencil is already opaque on a coarse pointer (nothing to hover), so there is no reason to keep it in flow there.
        One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("opacity").Should().Be("1");
        rules.Where(r => r.Media == "(pointer: coarse)" && r.Declared("position") == "static" && r.Selector.Contains("cal-annot--header", StringComparison.Ordinal))
            .Should().OnlyContain(r => r.Selector.StartsWith(".excel-calendar--compact ", StringComparison.Ordinal),
                "on touch only the 60 px month column keeps the band in flow; no rule may return a week / day header's band to the flow");
        One(rules, MonthEmptyHeader, "(pointer: coarse)").Declared("position").Should().Be("static");
        rules.Where(r => r.Media == "(pointer: coarse)" && r.Selector == WeekEmptyHeader)
            .Should().OnlyContain(r => r.Declared("position") == null, "the week / day band stays absolute on coarse");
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
        rules.Where(r => r.Media == "(pointer: coarse)" && Regex.IsMatch(r.Selector, @"\.cal-notes-marker$") && r.Selector != CellMarker)
            .Should().OnlyContain(r => r.Declared("min-inline-size") != "24px" && r.Declared("block-size") != "24px");
    }

    // ---- F7 (fix round 1): the geometry of the absolute pencil ---------------------------------------------------------------------
    // The th is laid out from three numbers that the stylesheets give: a 12 px padding all round, a 14 px day name and a 12 px date, both
    // at the body's line-height of 1.5 (a 21 px and an 18 px line), and a 1 px bottom border. y0 below is the BOTTOM of the date line,
    // which is where an out-of-flow band with no top offset stays (its static position: the band follows the date in the markup).

    private static double Rem(string token)
    {
        var m = Regex.Match(Tokens, @"(?<![\w-])" + Regex.Escape(token) + @":\s*(?<r>[\d.]+)rem");
        m.Success.Should().BeTrue($"{token} must be a rem length in tokens.css");
        return double.Parse(m.Groups["r"].Value, CultureInfo.InvariantCulture) * 16;
    }

    private sealed record HeaderModel(double Padding, double NameLine, double DateLine, double Border)
    {
        public double NameBottom => Padding + NameLine;
        public double Y0 => NameBottom + DateLine;
        public double Height => Y0 + Padding + Border;
    }

    private static HeaderModel Header()
    {
        var calendar = Rules(Calendar);
        var th = One(calendar, ".excel-calendar__header th");
        th.Declared("padding").Should().Be("var(--space-3)");
        th.Declared("border-bottom").Should().StartWith("1px");
        One(calendar, ".excel-calendar__table").Declared("font-size").Should().Be("var(--text-small)");
        One(calendar, ".excel-calendar__day-date").Declared("font-size").Should().Be("var(--text-tiny)");
        One(calendar, ".excel-calendar__day-name").Declared("font-size").Should().BeNull("the day name takes the table's 14 px");
        One(calendar, ".excel-calendar__day-name").Declared("display").Should().Be("block");
        One(calendar, ".excel-calendar__day-date").Declared("display").Should().Be("block");
        var site = Rules(Strip(CssTestHelpers.ReadRepoFile("wwwroot", "css", "site.css")));
        var lineHeight = double.Parse(One(site, "body").Declared("line-height")!, CultureInfo.InvariantCulture);
        return new HeaderModel(Rem("--space-3"), Rem("--text-small") * lineHeight, Rem("--text-tiny") * lineHeight, 1);
    }

    [Fact]
    public void TheHeaderModel_ReproducesTheMeasuredSwitchOffHeight()
    {
        // 12 + 21 + 18 + 12 + 1 = 64: the thead the E2E measured with the switch off (82 with the in-flow pencil band: +2 +16).
        var h = Header();
        h.NameLine.Should().Be(21);
        h.DateLine.Should().Be(18);
        h.Height.Should().Be(64);
    }

    private const int ResizerInner = 4;

    [Fact]
    public void TheWeekHeaderPencil_OnAFinePointer_SitsInTheDateLine_ClearOfTheNameTheChipsAndTheEdges()
    {
        var rules = Rules(Annotations);
        var calendar = Rules(Calendar);
        var h = Header();
        var week = One(rules, WeekEmptyHeader);
        var pencil = Px(One(rules, ".cal-annot__edit").Declared("block-size"));

        // Vertical, relative to y0 (the bottom of the date line). No top / bottom offset: the band stays at its static position, so it
        // follows the date line when the th grows (a legacy chip row below, a taller neighbour that centres this cell's content).
        One(rules, EmptyHeader).Declared("inset-block-start").Should().BeNull();
        week.Declared("inset-block-start").Should().BeNull();
        week.Declared("inset-block-end").Should().BeNull();
        double top = Px(week.Declared("margin-block-start"));
        var bottom = top + pencil;
        top.Should().BeGreaterThanOrEqualTo(-h.DateLine, "the box starts at or below the bottom of the day name's line (y0 - 18)");
        bottom.Should().BeLessThanOrEqualTo(0, "and ends inside the date line: nothing of it reaches the chips below");
        ((double)Px(One(calendar, ".excel-calendar__day-notes").Declared("margin-top")!.Replace("0.25rem", "4px"))).Should().BeGreaterThanOrEqualTo(bottom);

        // Horizontal: the date is centred and "dd/MM" has 5 glyphs of at most 0.6 em (36 px at 12 px); the th is at least 100 px wide.
        CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "Default.cshtml").Should().Contain("day.ToString(\"dd/MM\")");
        var minWidth = Px(One(calendar, ".excel-calendar__header-day").Declared("min-width"));
        var dateWidth = 5 * 0.6 * Rem("--text-tiny");
        var inset = Px(One(rules, EmptyHeader).Declared("inset-inline-end"));
        var gap = minWidth / 2 - dateWidth / 2 - (inset + pencil);
        gap.Should().BeGreaterThanOrEqualTo(0, $"100 px column: the pencil's footprint {inset + pencil} px against {(minWidth - dateWidth) / 2} px free beside the date (clear from {2 * (dateWidth / 2 + inset + pencil)} px up)");
        inset.Should().BeGreaterThanOrEqualTo(ResizerInner, "clear of the column resizer's 4 px inside the th (8 px wide, straddling the edge)");
    }

    [Fact]
    public void TheWeekHeaderPencil_OnACoarsePointer_HasA24PxBox_WithTheSameVisiblePill_AndTouchesNothing()
    {
        var rules = Rules(Annotations);
        var calendar = Rules(Calendar);
        var h = Header();
        var week = One(rules, WeekEmptyHeader, "(pointer: coarse)");
        var pencil = One(rules, WeekEmptyHeader + " .cal-annot__edit", "(pointer: coarse)");
        var box = Px(pencil.Declared("block-size"));

        // The same technique as the cell marker (C29): a 2 px transparent border around the unchanged 20 px pill.
        box.Should().Be(24);
        Px(pencil.Declared("min-inline-size")).Should().Be(24);
        pencil.Declared("border").Should().Be("2px solid transparent");
        pencil.Declared("background-clip").Should().Be("padding-box");
        var visible = box - 2 * 2;
        visible.Should().Be(Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("min-inline-size")), "the visible pencil is the coarse 20 px one");

        // Vertical, relative to y0: the visible pill starts at the bottom of the day name's line, the 24 px box ends where the chips begin.
        double top = Px(week.Declared("margin-block-start"));
        (top + 2).Should().BeGreaterThanOrEqualTo(-h.DateLine, "the visible pill starts at or below the day name's line");
        (top + box).Should().BeLessThanOrEqualTo(4, "the box ends at or before the first legacy chip (the day-notes stack's 0.25rem margin)");

        // Horizontal: the box keeps the visible pill where the fine pencil is (inline-end 6), clear of the resizer; 100 px column.
        var inset = Px(week.Declared("inset-inline-end"));
        (inset + 2).Should().Be(Px(One(rules, EmptyHeader).Declared("inset-inline-end")), "the pill does not move");
        inset.Should().BeGreaterThanOrEqualTo(ResizerInner);
        var minWidth = Px(One(calendar, ".excel-calendar__header-day").Declared("min-width"));
        var dateWidth = 5 * 0.6 * Rem("--text-tiny");
        (minWidth / 2 - dateWidth / 2 - (inset + box)).Should().BeGreaterThanOrEqualTo(0, "the 24 px box clears the date in a 100 px column (from 92 px up)");
    }

    [Fact]
    public void TheAbsolutePencil_SitsOnTheInlineEndEdge_TheTodayMarkerOnTheInlineStartEdge_InBothDirections()
    {
        var rules = Rules(Annotations);
        var calendar = Rules(Calendar);

        One(calendar, ".excel-calendar__header-day--today").Declared("border-inline-start").Should().Be("3px solid var(--accent)");
        foreach (var (selector, media) in new[] { (EmptyHeader, ""), (WeekEmptyHeader, ""), (MonthEmptyHeader, ""), (WeekEmptyHeader, "(pointer: coarse)") })
        {
            var rule = One(rules, selector, media);
            Regex.IsMatch(rule.Body, @"(?<![\w-])(left|right)\s*:").Should().BeFalse($"{selector}: logical properties only, so the pencil and the marker mirror together in RTL");
        }
        Px(One(rules, EmptyHeader).Declared("inset-inline-end")).Should().BeGreaterThan(3, "the pencil's start edge is on the other side of the th from the marker's 3 px");
    }

    [Fact]
    public void TheMonthColumn_CannotHostThePencilBesideTheDate_SoItKeepsTheTopCornerOnAFinePointer_AndTheFlowOnTouch()
    {
        var rules = Rules(Annotations);
        var calendar = Rules(Calendar);
        var h = Header();
        var minWidth = Px(One(calendar, ".excel-calendar--compact .excel-calendar__header-day").Declared("min-width"));
        var dateWidth = 5 * 0.6 * Rem("--text-tiny");
        var pencil = Px(One(rules, ".cal-annot__edit").Declared("block-size"));

        // 60 px column: (60 - 36) / 2 = 12 px beside the date, the pencil needs 6 + 16: it does not fit beside the date (or the name)
        ((minWidth - dateWidth) / 2).Should().BeLessThan(Px(One(rules, EmptyHeader).Declared("inset-inline-end")) + pencil);

        // fine: the top corner [2, 18] ends above the date line (the day name's line is 12..33), so it never touches the date
        var month = One(rules, MonthEmptyHeader);
        Px(month.Declared("inset-block-start")).Should().Be(2);
        ((double)(Px(month.Declared("inset-block-start")) + pencil)).Should().BeLessThanOrEqualTo(h.NameBottom);

        // touch: in flow, and its cost is stated (the contract says +22 px in the month view only: 2 px margin + the coarse 20 px pencil;
        // fix round 2: the 24 px box belongs to the week / day band only, so the month header does not grow by it either)
        var coarse = One(rules, MonthEmptyHeader, "(pointer: coarse)");
        coarse.Declared("position").Should().Be("static");
        var cost = Px(coarse.Declared("margin-block-start")) + Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("block-size"));
        cost.Should().Be(22);
        rules.Where(r => r.Media == "(pointer: coarse)" && r.Selector.EndsWith(" .cal-annot__edit", StringComparison.Ordinal) && r.Selector.Contains(EmptyHeader, StringComparison.Ordinal) && r.Declared("block-size") == "24px")
            .Should().OnlyContain(r => r.Selector.StartsWith(".excel-calendar:not(.excel-calendar--compact) ", StringComparison.Ordinal),
                "the 24 px box is for the out-of-flow week / day band: in the month column it would add 4 px of height to an in-flow band");
    }

    [Fact]
    public void TheEmptyBandsWhitelist_NamesEveryDirectChildOfTheHeaderPartial_ExceptThePencil()
    {
        // `:has(> :not(.cal-annot__edit))` would be shorter, but :has() is below the supported browsers' floor (BROWSER-SUPPORT.md:
        // Chrome / Edge 88, Firefox ESR 78; :has is Chrome 105 / Firefox 121) and the repo uses it only as a progressive
        // enhancement; the explicit list stays, and this keeps it from going stale when the partial gains a child.
        var list = Rules(Annotations).Select(r => Regex.Match(r.Selector, @"^\.cal-annot--header:not\(:has\((?<l>[^)]*)\)\)$")).First(m => m.Success).Groups["l"].Value;
        var listed = Regex.Matches(list, @"> \.(?<c>[\w-]+)").Select(m => m.Groups["c"].Value).ToHashSet();

        var partial = CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "_CellAnnotation.cshtml").Replace("\r\n", "\n");
        var branch = partial[partial.IndexOf("@if (isHeader)", StringComparison.Ordinal)..partial.IndexOf("else if (isCompact)", StringComparison.Ordinal)];
        var children = Regex.Matches(branch, @"^<(?:button|span|div) [^>]*class=""(?<c>cal-[\w-]+)", RegexOptions.Multiline).Select(m => m.Groups["c"].Value).ToHashSet();

        children.Should().Contain("cal-annot__edit");
        children.Remove("cal-annot__edit");
        listed.Should().BeEquivalentTo(children, "every direct child but the pencil makes the band non-empty, so it keeps its row");
    }

    // ---- R128 (fix round 1): the expand control does not cover the preview's text ----------------------------------------------------

    // UI-02-FX2 AF-1: the reserve moved from the preview (a <bdi>, whose inline sides follow the text's direction) to the container
    // (a div that takes the grid's direction, like the controls); CalendarAnnotationFx2StylesTests pins the direction model and the
    // exact arithmetic. The constants keep their names; what they select is the container of a cell whose expand control is shown.
    private const string CellPreview =
        ".cal-annot:not(.cal-annot--header):not(.cal-annot--compact):has(> .cal-annot__expand:not([hidden]))";

    [Fact]
    public void ThePreviewOfACellWithAnExpandControl_StartsPastTheControl_OnEitherPointer()
    {
        var rules = Rules(Annotations);
        var expand = One(rules, ".cal-annot__expand");
        var inset = Px(expand.Declared("inset-inline-start"));

        // The control is absolute at the cell's bottom inline-start corner: [inset, inset + size] from the padding edge; the preview
        // is laid out from the cell's padding. Text starts at padding + reserve and must be >= control end + gap.
        var fine = Px(One(rules, CellPreview).Declared("padding-inline-start"));
        (CellPadding() + fine).Should().BeGreaterThanOrEqualTo(inset + Px(expand.Declared("min-inline-size")) + Gap, "fine pointer: the 16 px control");

        var coarse = Px(One(rules, CellPreview, "(pointer: coarse)").Declared("padding-inline-start"));
        (CellPadding() + coarse).Should().BeGreaterThanOrEqualTo(inset + Px(One(rules, ".cal-annot__expand", "(pointer: coarse)").Declared("min-inline-size")) + Gap, "coarse pointer: the 20 px control");
    }

    [Fact]
    public void TheReserve_OnlyNarrowsTheLine_ItNeverChangesARowsHeight()
    {
        var rules = Rules(Annotations);
        foreach (var media in new[] { "", "(pointer: coarse)" })
            Regex.Matches(One(rules, CellPreview, media).Body, @"(?<![\w-])([a-z-]+)\s*:").Select(m => m.Groups[1].Value)
                .Should().OnlyContain(p => p == "padding-inline-start", "an inline padding only: the clamp still fixes the line count at two");
        One(rules, ".cal-annot__text").Declared("-webkit-line-clamp").Should().Be("2");
    }

    [Fact]
    public void TheReserve_AppliesOnlyWhileTheExpandControlIsShownAndAbsolute()
    {
        // :not([hidden]) (the script reveals the control on overflow; a hidden control covers nothing), not the header band (its
        // expand is a flex item) and not the month variant (its control is static, in flow).
        CellPreview.Should().Contain(":has(> .cal-annot__expand:not([hidden]))").And.Contain(":not(.cal-annot--header)").And.Contain(":not(.cal-annot--compact)");
        Rules(Annotations).Where(r => r.Selector.Contains("cal-annot__expand", StringComparison.Ordinal) && r.Declared("padding-inline-start") != null)
            .Select(r => r.Selector).Distinct().Should().BeEquivalentTo(new[] { CellPreview });
        Rules(Annotations).Where(r => r.Selector.EndsWith("> .cal-annot__text", StringComparison.Ordinal))
            .Should().BeEmpty("nothing reserves on the preview any more (AF-1)");
    }

    // ---- fix round 2 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheEmptyBand_DoesNotClipItsControlsFocusRing_ButABandWithContentStillClips()
    {
        var rules = Rules(Annotations);

        // N1 (WCAG 2.4.7): the absolute empty band shrink-wraps to the pencil's own 16 / 24 px box, and the ring is drawn OUTSIDE it
        // (outline 2 px + offset 1 px = 3 px on every side): `overflow: hidden` on the band clips it away on a keyboard focus.
        var focus = One(rules, ".cal-annot__edit:focus-visible");
        focus.Declared("outline").Should().StartWith("2px solid");
        Px(focus.Declared("outline-offset")).Should().Be(1);
        One(rules, EmptyHeader).Declared("overflow").Should().Be("visible", "the ring of the only control of an empty band must show");

        // a band WITH content keeps clipping: its text (nowrap, ellipsis) must never spill out of the header cell
        One(rules, ".cal-annot--header").Declared("overflow").Should().Be("hidden");
        rules.Where(r => r.Declared("overflow") == "visible" && r.Selector.Contains("cal-annot--header", StringComparison.Ordinal))
            .Select(r => r.Selector).Distinct().Should().BeEquivalentTo(new[] { EmptyHeader }, "only the empty band lets its ring out");
    }

    private const string CellPencilPreview =
        ".cal-annot:not(.cal-annot--header):not(.cal-annot--compact):has(> .cal-annot__edit)";   // the container (AF-1), no longer the preview

    [Fact]
    public void OnACoarsePointer_ThePreviewEndsBeforeTheAlwaysVisibleWritersPencil()
    {
        // R131: on touch the pencil is ALWAYS visible (nothing to hover), 20 px at [2, 22] from the cell's inline-end padding edge,
        // while the preview ends at the cell's padding (8 px): it would permanently cover ~14 px of a full last line. The preview
        // keeps clear of it with an inline-END padding: control inset + size + the 2 px gap - the cell's padding (2 + 20 + 2 - 8 = 16).
        var rules = Rules(Annotations);
        var inset = Px(One(rules, ".cal-annot__edit").Declared("inset-inline-end"));
        var coarsePencil = Px(One(rules, ".cal-annot__edit", "(pointer: coarse)").Declared("min-inline-size"));
        var reserve = Px(One(rules, CellPencilPreview, "(pointer: coarse)").Declared("padding-inline-end"));

        (CellPadding() + reserve).Should().BeGreaterThanOrEqualTo(inset + coarsePencil + Gap, "the text's end is at or before the pencil's start, with the gap");
    }

    [Fact]
    public void TheWritersPencilReserve_IsForCoarsePointersOnly_AndOnlyNarrowsTheLine()
    {
        var rules = Rules(Annotations);

        // On a FINE pointer the pencil shows on hover / focus only and the overlap is accepted (R131): no rule outside the coarse
        // media may reserve space for it, or every writer's preview would be narrower at all times.
        rules.Where(r => r.Selector == CellPencilPreview).Should().NotBeEmpty().And.OnlyContain(r => r.Media == "(pointer: coarse)");

        // an inline padding only: the clamp still fixes two lines, so no row changes height
        Regex.Matches(One(rules, CellPencilPreview, "(pointer: coarse)").Body, @"(?<![\w-])([a-z-]+)\s*:").Select(m => m.Groups[1].Value)
            .Should().OnlyContain(p => p == "padding-inline-end");
    }

    [Fact]
    public void TheNoteMarker_RendersItsTextInItsOwnDirection_NotTheDirectionOfTheGrid()
    {
        // N2: "99+" has no strong character, so in a right-to-left grid the + would take the grid's direction and read "+99".
        // unicode-bidi: plaintext orders the TEXT by its own first strong character (none: left-to-right); `direction` would also flip
        // the logical insets and the centring, so it must not be used on the marker.
        var markerRules = Rules(Annotations).Where(r => r.Selector == ".cal-notes-marker").ToList();

        markerRules.Should().Contain(r => r.Media == "" && r.Declared("unicode-bidi") == "plaintext");
        markerRules.Should().OnlyContain(r => r.Declared("direction") == null);
    }
}
