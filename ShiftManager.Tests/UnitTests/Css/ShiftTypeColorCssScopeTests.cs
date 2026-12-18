using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// Plan 11 (A.3.4): everything new about coloured shift types is styled from ONE file, <c>wwwroot/css/shift-type-colors.css</c>, and
/// every rule in it is scoped to a marker that only the new markup and data emit, so no existing page can change by accident. Logical
/// properties only (the app is bilingual: no <c>left</c> / <c>right</c>). The file is linked from <c>_Layout.cshtml</c> OUTSIDE the
/// area-palette <c>@if</c> (inside it the file would load only for areas that have a palette) and before the print stylesheet.
/// Batch A1 owns the preview and swatch rules; batch A2 adds the calendar surfaces (the name cell, the chip, the Month/Week/Day item,
/// the colour key) and the two area-palette fixes (dark text pins, the shift-class edges), each with its own marker or known selector.
/// </summary>
public sealed class ShiftTypeColorCssScopeTests
{
    private static readonly Regex Comment = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>
    /// The classes and attributes that only the new markup and data emit: A1 the Blueprints preview, its form block and the row swatch;
    /// A2 the name cell of a coloured row (<c>data-type-colored</c> on the row), the coloured chip, the coloured Month/Week/Day item and the colour key.
    /// </summary>
    private static readonly string[] Markers =
    {
        ".shift-color-preview", ".shift-color-create", ".shift-type-swatch",
        "[data-type-colored]", ".chip-type-colored", ".shift-type-colored", ".shift-type-legend",
    };

    /// <summary>The five classes the Month/Week/Day items carry for the built-in shift types (<c>shift-{key}</c>).</summary>
    private static readonly string[] ShiftClasses = { "morning", "middle", "afternoon", "noon", "night" };

    /// <summary>The palette variable each shift class draws its edge with (components.css: the 10% tint of the same variable).</summary>
    private static readonly Dictionary<string, string> EdgeVariable = new()
    {
        ["morning"] = "var(--shift-morning)", ["middle"] = "var(--shift-afternoon)", ["afternoon"] = "var(--shift-afternoon)",
        ["noon"] = "var(--shift-noon, var(--warning))", ["night"] = "var(--shift-night)",
    };

    /// <summary>The existing elements whose TEXT is a palette colour: in the dark theme they take the -text partner (A.3.8, AreaPaletteDarkTextPinTests).</summary>
    private static readonly string[] PaletteTextTargets =
    {
        ".excel-calendar__badge--onduty", ".busy-badge--home", ".busy-badge--chore", ".busy-badge--onduty", ".busy-badge--vacation", ".rank-badge.officer",
    };

    private const string DarkAttribute = ":root[data-theme=\"dark\"]";
    private const string DarkPreference = ":root:not([data-theme=\"light\"])";

    /// <summary>
    /// The only selectors that may leave out a marker: the palette fixes restyle EXISTING elements (that is their point), so each one is
    /// listed by name here: a new unmarked selector fails the test instead of passing quietly.
    /// </summary>
    private static IEnumerable<string> KnownPaletteSelectors() =>
        PaletteTextTargets.SelectMany(t => new[] { DarkAttribute + " " + t, DarkPreference + " " + t })
            .Concat(ShiftClasses.SelectMany(c => new[] { ".calendar-item.shift-" + c, ".day-item.shift-" + c }));

    private static string Css() => Comment.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css"), string.Empty);

    /// <summary>The selector of every rule, including the rules inside an at-rule block (@media), one entry per comma-separated selector.</summary>
    private static List<string> Selectors(string css)
    {
        var selectors = new List<string>();
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{"))
        {
            var text = m.Groups["sel"].Value.Trim();
            if (text.StartsWith('@')) continue; // @media / @supports: its inner rules are listed on their own
            // split on the commas OUTSIDE parentheses only (a :is(.a, .b) list is one selector)
            selectors.AddRange(CssRuleReader.SplitTopLevel(text, ',').Select(s => Regex.Replace(s.Trim(), @"\s+", " ")).Where(s => s.Length > 0));
        }
        return selectors;
    }

    [Fact]
    public void EverySelector_CarriesAMarkerOnlyTheNewMarkupEmits()
    {
        var selectors = Selectors(Css());

        selectors.Should().NotBeEmpty();
        var known = KnownPaletteSelectors().ToHashSet();
        selectors.Where(s => !Markers.Any(s.Contains) && !known.Contains(s)).Should().BeEmpty(
            "every selector must carry one of {0} (or be one of the named palette selectors), so the file cannot restyle an existing element", string.Join(", ", Markers));
    }

    [Fact]
    public void TheFile_UsesLogicalPropertiesOnly()
    {
        // `left` / `right` as a word: margin-left, padding-right, text-align: left, float: right, an inset
        Regex.Matches(Css(), @"\b(left|right)\b").Select(m => m.Value).Should().BeEmpty("the app is bilingual: use inline-start / inline-end");
    }

    [Fact]
    public void TheLayout_LinksTheFile_OutsideThePaletteIf_AndBeforeThePrintStylesheet()
    {
        var layout = CssTestHelpers.ReadRepoFile("Pages", "Shared", "_Layout.cshtml").Replace("\r\n", "\n");

        var ifAt = layout.IndexOf("@if (__paletteOverride != null)", StringComparison.Ordinal);
        ifAt.Should().BeGreaterThan(0, "the palette block exists");
        var open = layout.IndexOf('{', ifAt);
        var depth = 0;
        var close = -1;
        for (var i = open; i < layout.Length; i++)
        {
            if (layout[i] == '{') depth++;
            else if (layout[i] == '}' && --depth == 0) { close = i; break; }
        }
        close.Should().BeGreaterThan(open, "the palette @if closes (brace-matched)");

        const string link = "<link rel=\"stylesheet\" href=\"~/css/shift-type-colors.css\" asp-append-version=\"true\" />";
        var linkAt = layout.IndexOf(link, StringComparison.Ordinal);
        linkAt.Should().BeGreaterThan(close, "linked after the palette @if closes: inside it, it would load only for areas with a palette");
        layout.IndexOf(link, linkAt + 1, StringComparison.Ordinal).Should().Be(-1, "linked once");
        var printAt = layout.IndexOf("href=\"~/css/print.css\"", StringComparison.Ordinal);
        printAt.Should().BeGreaterThan(linkAt, "linked before the print stylesheet");
    }

    // ------------------------------------------------------------------ A2: the calendar surfaces

    private static List<CssRule> Rules() => CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", "shift-type-colors.css"));

    private static List<CssRule> SiteRules(string file) => CssRuleReader.Parse(CssTestHelpers.ReadRepoFile("wwwroot", "css", file));

    private static (int, int, int) Spec(string selector) => CssRuleReader.Specificity(selector);

    private static bool Wider((int Ids, int Classes, int Types) a, (int Ids, int Classes, int Types) b) => CssRuleReader.Compare(a, b) > 0;

    [Fact]
    public void TheOuterChipRule_ExcludesTheTwoCubeChip()
    {
        var paint = Rules().Where(r => !r.InPrint && r.Selector.Contains(".excel-calendar__assignment.chip-type-colored") && r.Has("background")).ToList();

        paint.Should().ContainSingle("one paint rule for the plain chip");
        paint[0].Selector.Should().Contain(":not(.has-trainee)", "a chip with a trainee is transparent: its two cubes carry the colours");
        paint[0].Get("background").Should().Be("var(--stc-bg)");
        paint[0].Get("color").Should().Be("var(--stc-ink)");
    }

    [Fact]
    public void TheWorkerCubeRule_Exists_AndTheInkNeverReachesTheTraineeCube()
    {
        var rules = Rules();

        var worker = rules.Where(r => !r.InPrint && r.Selector.Contains(".chip-type-colored.has-trainee .excel-calendar__worker-cube") && r.Has("background")).ToList();
        worker.Should().ContainSingle();
        worker[0].Get("background").Should().Be("var(--stc-bg)");
        worker[0].Get("color").Should().Be("var(--stc-ink)");

        rules.Where(r => r.Selector.Contains("trainee-cube") || r.Selector.Contains("trainee-name")).Should().BeEmpty(
            "the trainee cube keeps its own info-soft pair: no rule of this file may name it (a descendant rule of the chip would reach it)");
        rules.Where(r => r.Selector.Contains(".chip-type-colored") && (r.Get("color") ?? string.Empty).Contains("--stc-ink")
                         && !r.Selector.EndsWith(".excel-calendar__assignment-note", StringComparison.Ordinal) && !r.Selector.Contains(":not(.has-trainee)")
                         && !r.Selector.Contains(".excel-calendar__worker-cube") && !r.Selector.Contains(".chip-type-colored:"))
            .Should().BeEmpty("the ink is given to named elements, never to a wildcard that would reach the trainee cube");
    }

    [Fact]
    public void TheMonthWeekDayItemRules_UseTheBackgroundShorthand_AndImportant_InsideMediaScreen()
    {
        var item = Rules().Where(r => !r.InPrint && (r.Selector.Contains(".calendar-item.shift-type-colored") || r.Selector.Contains(".day-item.shift-type-colored"))
                                      && (r.Has("background") || r.Has("background-color") || r.Has("background-image"))).ToList();

        item.Should().NotBeEmpty();
        item.Should().OnlyContain(r => r.InScreen, "the print block paints these items black on white (and wins there)");
        item.Should().OnlyContain(r => r.Has("background") && !r.Has("background-color") && !r.Has("background-image"),
            "the personal item's gradient is a background-image: only the shorthand resets it");
        item.Should().OnlyContain(r => r.Declaration("background")!.Important && r.Declaration("background")!.Value == "var(--stc-bg)");
        item.Should().OnlyContain(r => r.Declaration("color")!.Important && r.Declaration("color")!.Value == "var(--stc-ink)");
    }

    [Fact]
    public void ThePrintBlock_IsBlackOnWhite_WithAThickEdge_ForEveryMarker()
    {
        // the container restores (:has(...), tested on their own below) paint nothing: they only undo a fade
        var print = Rules().Where(r => r.InPrint && !r.Selector.Contains(":has(")).ToList();

        foreach (var marker in new[] { "[data-type-colored]", ".chip-type-colored", ".shift-type-colored" })
        {
            var rules = print.Where(r => r.Selector.Contains(marker)).ToList();
            rules.Should().NotBeEmpty("print has a rule for {0}", marker);
            rules.Should().Contain(r => r.Get("color") == "#000" && r.Get("background") == "#fff", "{0}: black text on white paper", marker);
            rules.Should().Contain(r => (r.Get("border-inline-start") ?? string.Empty).StartsWith("4px solid"), "{0}: the colour is a thick edge, not a fill", marker);
        }

        print.Where(r => r.Selector.Contains(".shift-type-colored")).Should().OnlyContain(
            r => r.Declaration("color")!.Important && r.Declaration("background")!.Important && r.Get("opacity") == "1" && r.Get("filter") == "none",
            "print.css states !important colours for .calendar-item / .day-item, so the print rule does too");
    }

    [Fact]
    public void EveryFadedState_HasAnOverride_AndTheOtherContentInTheSameCellStaysFaded()
    {
        var rules = Rules();

        // annotations ON: the existing rule dims the cell-content child (calendar-annotations.css); a cell-content that holds a coloured chip is restored
        var on = rules.Where(r => r.Selector.StartsWith(".excel-calendar[data-annotations-enabled] .excel-calendar__cell--past > .excel-calendar__cell-content", StringComparison.Ordinal)
                                  && r.Selector.EndsWith(":has(> .chip-type-colored)", StringComparison.Ordinal)).ToList();
        on.Should().ContainSingle();
        on[0].Get("opacity").Should().Be("1");
        on[0].Get("filter").Should().Be("none");
        var existing = SiteRules("calendar-annotations.css").Single(r => r.Selector == ".excel-calendar[data-annotations-enabled] .excel-calendar__cell--past > :not(.cal-annot):not(.excel-calendar__add-btn):not(.cal-annot__edit)");
        Wider(Spec(on[0].Selector), Spec(existing.Selector)).Should().BeTrue("the restore must outrank the rule that dims the cell-content");

        // annotations OFF: calendar.css dims the whole cell
        var off = rules.Where(r => r.Selector.StartsWith(".excel-calendar:not([data-annotations-enabled]) .excel-calendar__cell--past:has(", StringComparison.Ordinal)
                                   && !r.Selector.Contains(" > :not(") && !r.Selector.Contains("> .excel-calendar__add-btn")).ToList();
        off.Should().ContainSingle();
        off[0].Get("opacity").Should().Be("1");
        off[0].Get("filter").Should().Be("none");
        off[0].Get("background").Should().Contain("var(--surface-soft)", "the washed-out cell background is mixed explicitly, as the annotations stylesheet does");

        // the content that is NOT a coloured chip stays faded (the filter functions multiply with an element's own opacity)
        rules.Where(r => r.Selector.Contains("> :not(.chip-type-colored)") && r.Selector.Contains(".excel-calendar__cell--past"))
            .Should().HaveCountGreaterThanOrEqualTo(2, "annotations on and off each re-dim the rest of the cell")
            .And.OnlyContain(r => (r.Get("filter") ?? string.Empty).Contains("grayscale(40%)") && r.Get("filter")!.Contains("opacity(50%)"));

        // busy elsewhere: the page style fades the ghost chip (opacity .45, grayscale .75): a coloured one is pale instead
        var busy = rules.Where(r => r.Selector.Contains(".chip-type-colored.is-busy-elsewhere")).ToList();
        busy.Should().NotBeEmpty();
        busy.Should().OnlyContain(r => r.Get("opacity") == "1" && r.Get("filter") == "none");

        // another person's item: .other { opacity: .7 } in the page styles
        var other = rules.Where(r => !r.InPrint && r.Selector.EndsWith(".shift-type-colored.other", StringComparison.Ordinal) && r.Has("opacity")).ToList();
        other.Should().HaveCount(2, "the Month/Week item and the Day item");
        other.Should().OnlyContain(r => r.Declaration("opacity")!.Value == "1" && r.Declaration("opacity")!.Important);
    }

    [Fact]
    public void TheHoverOutline_OfAColouredChip_IsNeverDrawnOnAKeyboardFocus()
    {
        var outlines = Rules().Where(r => r.Selector.Contains(".chip-type-colored") && r.Has("outline") && !r.InPrint
                                          && !r.Selector.Contains(".is-busy-elsewhere")).ToList();

        outlines.Should().NotBeEmpty("a coloured chip says it is clickable with a faint ring of its own ink");
        outlines.Should().OnlyContain(r => r.Selector.Contains(":not(:focus-visible)"), "the browser's focus ring is the keyboard indicator: nothing here may replace it");
        outlines.Should().OnlyContain(r => r.Get("outline")!.Contains("var(--stc-ink)"));
    }

    [Fact]
    public void TheLegendSwatch_IsDrawnWithABorder_NotABackground()
    {
        var swatch = Rules().Where(r => r.Selector == ".shift-type-legend__swatch").ToList();

        swatch.Should().ContainSingle();
        swatch[0].Get("border").Should().Contain("var(--type-fill)", "a border prints in colour where a background is dropped");
        swatch[0].Has("background").Should().BeFalse();
        swatch[0].Has("background-color").Should().BeFalse();
    }

    [Fact]
    public void ThePaletteEdgeRules_ForTheFiveShiftClasses_AreInsideMediaScreen()
    {
        var rules = Rules();

        foreach (var cls in ShiftClasses)
        {
            var edge = rules.Where(r => r.Selector == ".calendar-item.shift-" + cls).ToList();
            edge.Should().ContainSingle("the Month/Week item of class shift-{0}", cls);
            edge[0].InScreen.Should().BeTrue("print.css gives items a plain border: the edge is for the screen");
            edge[0].Get("border-inline-start").Should().Be("4px solid " + EdgeVariable[cls]);
            edge[0].Declaration("border-inline-start")!.Important.Should().BeTrue("the pages' own .calendar-item border rules come later");
        }
    }

    [Fact]
    public void TheDayItemPaletteEdges_AreSixPixels()
    {
        var rules = Rules();

        foreach (var cls in ShiftClasses)
        {
            var edge = rules.Where(r => r.Selector == ".day-item.shift-" + cls).ToList();
            edge.Should().NotBeEmpty();
            edge[^1].Get("border-inline-start").Should().Be("6px solid " + EdgeVariable[cls], "the wider Day card keeps the thicker edge (the last rule wins)");
        }
    }

    [Fact]
    public void TheDarkTextPins_CoverBothDarkForms()
    {
        var rules = Rules();

        foreach (var target in PaletteTextTargets)
        {
            rules.Should().Contain(r => r.Selector == DarkAttribute + " " + target && !r.InPrint && r.Has("color"), "{0}: the explicit dark theme", target);
            rules.Should().Contain(r => r.Selector == DarkPreference + " " + target && r.AtContext.Contains("prefers-color-scheme: dark") && r.Has("color"),
                "{0}: the dark preference with the theme left on auto", target);
        }
    }

    [Fact]
    public void EveryPaleSelector_IsMoreSpecificThan_TheSolidSelectorItOverrides()
    {
        var rules = Rules().Where(r => !r.InPrint && r.Has("--stc-bg")).ToList();
        var pale = rules.Where(r => r.Get("--stc-bg")!.StartsWith("color-mix", StringComparison.Ordinal)).ToList();
        var solid = rules.Except(pale).ToList();
        pale.Should().NotBeEmpty();
        solid.Should().NotBeEmpty();

        foreach (var p in pale)
        {
            var family = p.Selector.Contains(".day-item") ? ".day-item" : p.Selector.Contains(".calendar-item") ? ".calendar-item" : ".chip-type-colored";
            var base_ = solid.Where(s => s.Selector.Contains(family)).ToList();
            base_.Should().NotBeEmpty("a solid rule for {0}", family);
            foreach (var s in base_)
                Wider(Spec(p.Selector), Spec(s.Selector)).Should().BeTrue("'{0}' must outrank '{1}'", p.Selector, s.Selector);
        }
    }

    [Fact]
    public void BackgroundAndColour_AreDeclared_OnlyInThePaintRules_AndSolidAndPaleRulesSetOnlyTheVariables()
    {
        // surfaces that keep an OWN opaque pair (a descendant button / badge), by selector tail
        var ownSurface = new[] { ".excel-calendar__add-trainee-btn:not(:hover)", ".company-badge" };
        var rules = Rules().Where(r => !r.InPrint
                                       && (r.Selector.Contains(".chip-type-colored") || r.Selector.Contains("[data-type-colored]") || r.Selector.Contains(".shift-type-colored"))).ToList();

        rules.Should().Contain(r => r.Has("--stc-bg"), "the solid and pale state rules exist");
        rules.Where(r => r.Has("--stc-bg") || r.Has("--stc-ink")).Should().OnlyContain(
            r => !r.Has("background") && !r.Has("color") && !r.Has("background-color"), "solid and pale rules set only --stc-bg / --stc-ink");

        // (the annotations-off rule that restores a past CELL carries the cell's own mixed background: it is the cell's paint, not a surface's)
        foreach (var r in rules.Where(r => !ownSurface.Any(r.Selector.Contains) && !r.Selector.Contains(".excel-calendar__cell--past:has(")))
        {
            if (r.Get("background") is { } bg) bg.Should().Be("var(--stc-bg)", "{0}: the one paint declaration", r.Selector);
            if (r.Get("color") is { } fg) fg.Should().Be("var(--stc-ink)", "{0}: the one ink declaration", r.Selector);
            r.Has("background-color").Should().BeFalse(r.Selector);
        }

        foreach (var r in rules.Where(r => ownSurface.Any(r.Selector.Contains)))
        {
            r.Get("background").Should().Be("var(--surface)", r.Selector);
            r.Get("color").Should().Be("var(--text)", r.Selector);
        }
    }

    [Fact]
    public void TheMonthWeekAncestorRestore_CoversTheThreeDimmedContainers_WithImportant()
    {
        var rules = Rules().Where(r => r.InScreen).ToList();

        foreach (var ancestor in new[] { ".calendar-cell.past-date", ".calendar-cell.other-month", ".week-column.past-date" })
        {
            var restore = rules.Where(r => r.Selector == ancestor + ":has(.shift-type-colored)").ToList();
            restore.Should().ContainSingle("{0} is un-dimmed when it holds a coloured item", ancestor);
            restore[0].Declaration("opacity")!.Value.Should().Be("1");
            restore[0].Declaration("opacity")!.Important.Should().BeTrue("v2 / dark-mode / page rules each set the dimming with their own specificity");
            restore[0].Declaration("filter")!.Value.Should().Be("none");
            restore[0].Declaration("filter")!.Important.Should().BeTrue();
        }
    }

    [Fact]
    public void ThePrintBlock_UndoesTheFadeOfAMonthCellOrWeekColumn_OnlyWhenItHoldsAColouredItem()
    {
        // site.css (past .55 / v2 .6, other-month .6 / v2 .4, no media query) and calendar.css (Week past .7) fade the whole container, and print.css does not
        // undo it: a printed black item on an other-month day came out grey (about #999, 2.85:1). The screen restore sits inside @media screen, so print has its own.
        var print = Rules().Where(r => r.InPrint).ToList();
        var containers = new[] { ".calendar-cell.past-date", ".calendar-cell.other-month", ".week-column.past-date" };

        foreach (var container in containers)
        {
            var restore = print.Where(r => r.Selector.StartsWith(container, StringComparison.Ordinal)).ToList();
            restore.Should().ContainSingle("{0} is un-faded in print when it holds a coloured item", container);
            restore[0].Selector.Should().Be(container + ":has(.shift-type-colored, .chip-type-colored)", "only a container that holds a coloured item is touched: any other print stays byte-identical");
            restore[0].Declaration("opacity")!.Value.Should().Be("1");
            restore[0].Declaration("opacity")!.Important.Should().BeTrue("the pages' own fade rules and the v2 / dark-mode variants each have their own specificity");
            restore[0].Declaration("filter")!.Value.Should().Be("none");
            restore[0].Declaration("filter")!.Important.Should().BeTrue();

            // nothing outranks the restore: no other sheet states the container's fade with !important, and print.css does not touch it at all
            foreach (var file in new[] { "site.css", "calendar.css", "print.css" })
            {
                var fades = SiteRules(file).Where(r => !r.InPrint || file == "print.css")
                    .Where(r => r.Selector.Split(',').Any(s => s.Contains(container, StringComparison.Ordinal)) && (r.Has("opacity") || r.Has("filter"))).ToList();
                if (file == "print.css") fades.Should().BeEmpty("print.css (linked after this file) must not state the opacity or filter of {0}", container);
                else foreach (var fade in fades)
                {
                    (fade.Declaration("opacity")?.Important ?? false).Should().BeFalse("{0} in {1}: a !important opacity would outrank the restore", container, file);
                    (fade.Declaration("filter")?.Important ?? false).Should().BeFalse("{0} in {1}: a !important filter would outrank the restore", container, file);
                }
            }
        }

        // no other container is restored in print (a bare reset of every cell would change every printed page)
        print.Where(r => r.Selector.Contains(".calendar-cell") || r.Selector.Contains(".week-column"))
            .Should().OnlyContain(r => r.Selector.Contains(":has(.shift-type-colored, .chip-type-colored)"));
    }

    [Fact]
    public void TheReDimValues_EqualTheValuesTheContainerHadBefore()
    {
        var site = SiteRules("site.css");
        var calendar = SiteRules("calendar.css");
        double Opacity(IEnumerable<CssRule> rules, string selector) =>
            double.Parse(rules.Last(r => r.Selector == selector && r.Has("opacity")).Get("opacity")!, System.Globalization.CultureInfo.InvariantCulture);
        double Of(string value, string function) =>
            double.Parse(Regex.Match(value, function + @"\((?<n>[0-9.]+)\)").Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture);

        // what the pages show today: every calendar page wraps the grid in data-ui-version="v2", whose rules (0,3,0) beat the plain ones (0,2,0)
        var expected = new (string Ancestor, double Opacity, double? Grayscale)[]
        {
            (".calendar-cell.past-date", Opacity(site, "[data-ui-version=\"v2\"] .calendar-cell.past-date"),
                Of(site.Single(r => r.Selector == ".calendar-cell.past-date" && r.Has("filter")).Get("filter")!, "grayscale")),
            (".calendar-cell.other-month", Opacity(site, "[data-ui-version=\"v2\"] .calendar-cell.other-month"), null),
            (".week-column.past-date", Opacity(calendar, ".week-column.past-date"), null),
        };

        var rules = Rules().Where(r => r.InScreen).ToList();
        foreach (var (ancestor, opacity, grayscale) in expected)
        {
            var reDim = rules.Where(r => r.Selector.StartsWith(ancestor + ":has(.shift-type-colored)", StringComparison.Ordinal) && r.Selector.Contains(" > ") || r.Selector.StartsWith(ancestor + ":has(.shift-type-colored) ", StringComparison.Ordinal)).ToList();
            reDim.Should().NotBeEmpty("{0}: what is not a coloured item is faded again", ancestor);
            foreach (var r in reDim)
            {
                var filter = r.Get("filter")!;
                Of(filter, "opacity").Should().Be(opacity, "{0}: {1}", ancestor, r.Selector);
                if (grayscale is { } g) Of(filter, "grayscale").Should().Be(g, "{0}: {1}", ancestor, r.Selector);
                else filter.Should().NotContain("grayscale");
            }
        }
    }

    [Fact]
    public void TheGripRule_Exists_AndOutranksTheHoverRuleOfCalendarCss()
    {
        var existing = SiteRules("calendar.css").Single(r => r.Selector == "tr[data-row-id]:hover .excel-calendar__row-grip");
        var mine = Rules().Where(r => r.Selector.Contains("[data-type-colored]") && r.Selector.Contains(":hover") && r.Selector.EndsWith(".excel-calendar__row-grip", StringComparison.Ordinal)).ToList();

        mine.Should().ContainSingle();
        mine[0].Get("opacity").Should().Be("1", "at .7 the ink on the fill falls under 4.5:1");
        Wider(Spec(mine[0].Selector), Spec(existing.Selector)).Should().BeTrue("'{0}' must outrank '{1}'", mine[0].Selector, existing.Selector);
    }

    [Fact]
    public void TheAddTraineeRule_AppliesOnlyWhenNotHovered_WithTheThemeText()
    {
        var rules = Rules().Where(r => r.Selector.Contains(".excel-calendar__add-trainee-btn")).ToList();

        rules.Should().ContainSingle();
        rules[0].Selector.Should().Contain(".chip-type-colored").And.EndWith(":not(:hover)", "the hovered button keeps calendar.css's primary pair");
        rules[0].Get("color").Should().Be("var(--text)");
        rules[0].Get("background").Should().Be("var(--surface)");
    }

    [Fact]
    public void TheColourKeyContainer_Wraps_AlsoInsideTheOverviewLegend()
    {
        var rules = Rules();

        rules.Single(r => r.Selector == ".shift-type-legend").Get("flex-wrap").Should().Be("wrap");
        rules.Should().Contain(r => r.Selector == ".overview-calendar__legend:has(.shift-type-legend__item)" && r.Get("flex-wrap") == "wrap",
            "the Overview legend is a single-line flex row until a key joins it");
        rules.Should().Contain(r => r.Selector == ".overview-calendar__legend .shift-type-legend" && r.Has("margin-inline-start"),
            "inside the Overview legend the key sits beside its items: calendar.css gives .cal-toolbar__legend margin-inline-start: auto");
    }
}
