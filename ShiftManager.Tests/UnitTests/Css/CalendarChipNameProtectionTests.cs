using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// EVT-02-FX, the two display defects the browser E2E of the context badges recorded.
///
/// <b>NAME-COLLAPSED.</b> A chip is a row flex box (<c>.excel-calendar__assignment</c>, calendar.css): the name is
/// <c>flex: 1</c> (basis 0) and the assignment note is <c>display: block; max-width: 100%</c> with the default
/// <c>flex: 0 1 auto</c> (basis = its own text width). A note that is longer than the chip therefore takes the WHOLE row and the
/// name is left with nothing (measured 0 px on a 110 px week chip, same on the builds before EVT-02 and EVT-04; the markup and
/// both rules are switch-independent, so the switch-off page has it too). calendar.css is protected, so the fix is the switch-on
/// override in <c>calendar-annotations.css</c>, scoped under <c>[data-annotations-enabled]</c>:
/// the note is capped at half of the chip (<c>max-inline-size: 50%</c>) and gives way first (<c>flex-shrink: 1000</c>), and the
/// name starts from three characters (<c>flex-basis: 3ch</c>). That is a SOFT floor, not a <c>min-inline-size</c>: the note absorbs
/// the squeeze first, so the name keeps its three characters while the note can still give way; only when the note is gone does
/// the name yield, to a fixed control (the context indicator, the trainee badge, the hover x and +), so nothing is ever pushed out
/// of the chip by the fix. (Fix round 1: the first version used a hard <c>min-inline-size: 3ch</c> plus a hover lift; the review
/// showed that a hard floor spills the hover buttons out of the 100 px default column and out of the month column on a touch
/// device or with a trainee badge, and that the hover lift brought the 0 px name back in the week view.)
///
/// <b>RTL-BADGE-HEAD-CLIP.</b> A Latin name on the RTL page is a LTR run inside an RTL block: it is start-aligned at the right edge
/// and overflows to the left, so the ellipsis cuts the HEAD ("...t cleanup"). <c>unicode-bidi: plaintext</c> gives every user-text
/// element of the chip the direction of its own first strong character, so its start edge, its overflow and its ellipsis follow
/// the text itself. CSS only: no markup attribute, no byte of the switch-off page and no markup budget changes.
///
/// CSS text guards plus a small model of the CSS flex algorithm (no browser): the same technique as the earlier annotation CSS
/// tests. What only a browser can prove (the real computed widths and the side of the ellipsis) is listed in the task report as
/// the E2E assertions.
/// </summary>
public class CalendarChipNameProtectionTests
{
    private const string Grid = ".excel-calendar[data-annotations-enabled]";
    // FX-4 fix round 1: the HOME chip is a row chip like the others (the same name/note span pair in the same row flex box), so only the
    // commitment chip (a column) is left out of the name floor and the note cap
    private const string RowChip = Grid + " .excel-calendar__assignment:not(.chip-commitment)";
    private const string NameSelector = RowChip + " .excel-calendar__assignment-name";
    private const string NoteSelector = RowChip + " .excel-calendar__assignment-note";

    // the plaintext rule leaves out the commitment chip only (its note is an LTR-isolated time range); the HOME chip's note is user text too
    private const string UserTextNoteSelector = Grid + " .excel-calendar__assignment:not(.chip-commitment) .excel-calendar__assignment-note";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Raw => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    private static string Css => CommentRegex.Replace(Raw, "");

    private static string CalendarCss => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");

    /// <summary>The EVT-02-FX section: from its banner comment to its closing marker comment (never to the end of the file, so a
    /// later task may append its own section), comments removed.</summary>
    private static string Section
    {
        get
        {
            var raw = Raw;
            var at = raw.IndexOf("EVT-02-FX:", StringComparison.Ordinal);
            at.Should().BeGreaterThan(-1, "the section is introduced by an EVT-02-FX banner comment");
            var start = raw.LastIndexOf("/*", at, StringComparison.Ordinal);       // from the banner comment's opening, so the comment is stripped whole
            var end = raw.IndexOf("/* end EVT-02-FX */", at, StringComparison.Ordinal);
            end.Should().BeGreaterThan(at, "the section ends with a '/* end EVT-02-FX */' marker comment");
            return CommentRegex.Replace(raw[start..end], "");
        }
    }

    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(','))
                yield return (Regex.Replace(selector.Trim(), @"\s+", " "), m.Groups["body"].Value);
        }
    }

    private static string? Declared(string body, string property)
    {
        var m = Regex.Match(body, @"(?<![\w-])" + Regex.Escape(property) + @"\s*:\s*(?<v>[^;]+);");
        return m.Success ? m.Groups["v"].Value.Trim() : null;
    }

    private static string Body(string css, string selector)
    {
        var bodies = Rules(css).Where(r => r.Selector == selector).Select(r => r.Body).ToList();
        bodies.Should().NotBeEmpty($"a rule for '{selector}' must exist");
        return string.Join("\n", bodies);
    }

    private static double Number(string? value, string unit)
    {
        value.Should().NotBeNull("the declaration must exist");
        var m = Regex.Match(value!, @"^(?<n>\d+(?:\.\d+)?)" + Regex.Escape(unit) + "$");
        m.Success.Should().BeTrue($"'{value}' must be a plain number of '{unit}'");
        return double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
    }

    // ---- the premise: what calendar.css says today (a change there must flag this override for a re-check) --------------------

    [Fact]
    public void CalendarCss_StillHasThePremiseRules_TheOverrideWasDesignedAgainst()
    {
        var calendar = CalendarCss;

        // the chip is a single-line ROW flex box
        var chip = Body(calendar, ".excel-calendar__assignment");
        Declared(chip, "display").Should().Be("flex");
        Declared(chip, "flex-direction").Should().BeNull("a column chip would not have the starvation");
        Declared(chip, "flex-wrap").Should().BeNull("a wrapping chip would not have the starvation");

        // the name is flex: 1 = 1 1 0%: it only gets what is left over
        var name = Body(calendar, ".excel-calendar__assignment-name");
        Declared(name, "flex").Should().Be("1");
        Declared(name, "overflow").Should().Be("hidden");
        Declared(name, "text-overflow").Should().Be("ellipsis");
        Declared(name, "white-space").Should().Be("nowrap");

        // the note takes its natural width (no flex declaration = 0 1 auto), up to the whole chip
        var note = Body(calendar, ".excel-calendar__assignment-note");
        Declared(note, "display").Should().Be("block");
        Declared(note, "max-width").Should().Be("100%");
        Declared(note, "flex").Should().BeNull("the premise is the default 0 1 auto");
        Declared(note, "flex-basis").Should().BeNull();
        Declared(note, "overflow").Should().Be("hidden");
        Declared(note, "white-space").Should().Be("nowrap");
    }

    // ---- NAME-COLLAPSED: the declared values ----------------------------------------------------------------------------------

    [Fact]
    public void TheShiftName_OfARowChip_StartsFromThreeCharacters_AsASoftFloor()
    {
        var name = Body(Css, NameSelector);

        var basis = Number(Declared(name, "flex-basis"), "ch");
        basis.Should().BeInRange(3, 6, "about 20 px: one letter and the ellipsis is the least that identifies a shift, and a larger start would not fit a narrow chip");

        Declared(name, "min-inline-size").Should().BeNull("a HARD floor spills the chip's own controls out of a narrow cell (the fit model below shows where)");
        Declared(name, "min-width").Should().BeNull();
        // it keeps calendar.css's flex: 1 (grow 1, shrink 1): it fills the spare room exactly as today, and (shrink 1, not a tiny
        // factor) it can absorb a squeeze alone once the note is gone, which the flex algorithm requires of a sum of factors >= 1
        Declared(name, "flex").Should().BeNull("only the basis is overridden; calendar.css's grow 1 / shrink 1 stay");
        Declared(name, "flex-shrink").Should().BeNull();
        Declared(name, "flex-grow").Should().BeNull();
    }

    [Fact]
    public void TheAssignmentNote_OfARowChip_CannotTakeMoreThanHalfTheChip_AndGivesWayBeforeTheName()
    {
        var note = Body(Css, NoteSelector);

        Number(Declared(note, "max-inline-size"), "%").Should().BeInRange(1, 50, "the name keeps at least the other half of the chip (calendar.css: max-width 100 %)");
        Number(Declared(note, "flex-shrink"), "").Should().BeGreaterThanOrEqualTo(100,
            "the note must absorb the squeeze before the name loses anything: the weight is scaled by the base sizes, so it has to dwarf the name's");
    }

    [Fact]
    public void NoHoverLift_NoMediaQuery_NoPointerSwitch_TheSoftFloorNeedsNone()
    {
        var section = Section;

        section.Should().NotContain("@media", "the soft floor is the same for a fine pointer, a touch device, the week and the month grid");
        section.Should().NotContain(":hover");
        section.Should().NotContain(":has(", "the fix does not depend on a selector the supported browsers lack (BROWSER-SUPPORT.md: Chrome 88, Firefox 78 ESR)");
    }

    [Fact]
    public void EveryRuleOfTheSection_IsScopedUnderTheSwitch_WithoutImportant_AndWithoutPhysicalSides()
    {
        var css = Section;
        var rules = Rules(css).ToList();

        rules.Should().NotBeEmpty();
        rules.Should().OnlyContain(r => r.Selector.StartsWith(Grid + " ", StringComparison.Ordinal),
            "a rule without [data-annotations-enabled] would change the switch-off grid");
        css.Should().NotContain("!important", "the section out-ranks calendar.css by specificity, not by priority");
        Regex.IsMatch(css, @"(?<![\w-])(margin|padding|border)-(left|right)|(?<![\w-])(left|right)\s*:|text-align\s*:\s*(left|right)|(?<![\w-])(min|max)-width\s*:")
            .Should().BeFalse("the layer is RTL-first: logical properties only");
    }

    [Fact]
    public void TheOverride_OutRanksCalendarCss_BySpecificity_NotByOrder()
    {
        // 0,5,0: .excel-calendar + [attr] + .assignment + :not(.a) + .name; calendar.css's own rules for the same elements are 0,1,0
        // (the commitment rules, 0,3,0, belong to a chip the selector excludes)
        static int Specificity(string selector) =>
            Regex.Matches(selector, @"\.[\w-]+|\[[^\]]+\]|:not\(|:[a-z-]+").Count(m => m.Value != ":not(");

        Specificity(NameSelector).Should().Be(5);
        Specificity(NoteSelector).Should().Be(5);
        Specificity(".excel-calendar__assignment-name").Should().Be(1);
        Specificity(".excel-calendar__assignment-note").Should().Be(1);
        Specificity(NameSelector).Should().BeGreaterThan(Specificity(".excel-calendar__assignment.chip-commitment .excel-calendar__assignment-name"));
    }

    [Fact]
    public void TheProtectedStylesheets_HoldNoSwitchOnRule_ForTheChipText()
    {
        foreach (var file in new[] { "calendar.css", "components.css" })
        {
            var css = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", file), "");

            Rules(css).Where(r => r.Selector.Contains("data-annotations-enabled", StringComparison.Ordinal)
                                  && Regex.IsMatch(r.Selector, "assignment-name|assignment-note|trainee-name"))
                .Should().BeEmpty($"{file} is protected: the switch-on override of the chip text lives in calendar-annotations.css only");
        }
    }

    // ---- the fit model: the CSS flex algorithm over the declared numbers ------------------------------------------------------

    private readonly record struct Item(double Grow, double Shrink, double Basis, double Min = 0, double Max = double.PositiveInfinity);

    /// <summary>CSS Flexbox 9.7 "Resolve Flexible Lengths" for ONE row line (no wrapping): hypothetical sizes, grow or shrink, freeze
    /// the inflexible, then repeat distribute / clamp / freeze the violators until none is left. Includes the rule that a sum of the
    /// unfrozen factors below one only distributes that fraction of the free space (the reason the name keeps shrink 1).</summary>
    private static double[] Resolve(double container, double gap, params Item[] items)
    {
        var n = items.Length;
        var hypothetical = items.Select(i => Math.Clamp(i.Basis, i.Min, i.Max)).ToArray();
        var gaps = gap * Math.Max(0, n - 1);
        var growing = hypothetical.Sum() + gaps < container;

        var target = new double[n];
        var frozen = new bool[n];
        double Factor(int i) => growing ? items[i].Grow : items[i].Shrink;
        for (var i = 0; i < n; i++)
        {
            if (Factor(i) == 0 || (growing && items[i].Basis > hypothetical[i]) || (!growing && items[i].Basis < hypothetical[i]))
            {
                frozen[i] = true;
                target[i] = hypothetical[i];
            }
        }

        double Free(bool useBasisForUnfrozen) =>
            container - gaps - Enumerable.Range(0, n).Sum(i => frozen[i] ? target[i] : (useBasisForUnfrozen ? items[i].Basis : 0));

        var initialFree = Free(true);
        while (frozen.Any(f => !f))
        {
            var free = Free(true);
            var unfrozen = Enumerable.Range(0, n).Where(i => !frozen[i]).ToList();
            var factorSum = unfrozen.Sum(Factor);
            if (factorSum < 1 && Math.Abs(initialFree * factorSum) < Math.Abs(free))
                free = initialFree * factorSum;

            var weights = unfrozen.ToDictionary(i => i, i => growing ? items[i].Grow : items[i].Shrink * items[i].Basis);
            var weightSum = weights.Values.Sum();
            foreach (var i in unfrozen)
                target[i] = items[i].Basis + (weightSum > 0 ? free * weights[i] / weightSum : 0);

            double violation = 0;
            var clamped = new Dictionary<int, double>();
            foreach (var i in unfrozen)
            {
                var c = Math.Clamp(target[i], items[i].Min, items[i].Max);
                clamped[i] = c;
                violation += c - target[i];
            }

            if (Math.Abs(violation) < 1e-9)
            {
                foreach (var i in unfrozen) { target[i] = clamped[i]; frozen[i] = true; }
            }
            else
            {
                foreach (var i in unfrozen.Where(i => violation > 0 ? clamped[i] > target[i] : clamped[i] < target[i]))
                {
                    target[i] = clamped[i];
                    frozen[i] = true;
                }
            }
        }

        return target;
    }

    private const double Gap = 4;            // var(--space-1)

    // the controls of a chip (calendar.css / calendar-annotations.css): fixed size, they do not shrink
    private static Item Fixed(double size) => new(0, 0, size, size, size);

    // the trainee badge: a flex item that CAN shrink but not below its icon
    private static Item Medal => new(0, 1, 22, 22);

    private sealed record Scenario(string Name, double Content, Item[] Controls)
    {
        /// <summary>Everything the fix cannot shrink: the controls and the gaps between ALL items (name, note, controls).</summary>
        public double FixedAndGaps => Controls.Sum(c => c.Basis) + Gap * (Controls.Length + 1);
    }

    // content boxes: the week column of the evidence (110 px chip, 8 px padding each side = 94 px; a coarse pointer pads 12 px = 86 px),
    // the 100 px default column (66 px; coarse 58 px) and the 60 px month column (44 px); the context indicator is 14 px (24 px coarse),
    // the hover x and + are 18 px (the + is always shown on a coarse pointer)
    private static readonly Scenario[] All =
    {
        new("week 94: indicator", 94, new[] { Fixed(14) }),
        new("week 94: hover + and x, indicator", 94, new[] { Fixed(18), Fixed(18), Fixed(14) }),
        new("week 94: trainee badge, indicator", 94, new[] { Medal, Fixed(14) }),
        new("week 66 (100 px column): hover + and x", 66, new[] { Fixed(18), Fixed(18) }),
        new("week 66 (100 px column): hover + and x, indicator", 66, new[] { Fixed(18), Fixed(18), Fixed(14) }),
        new("week 66 (100 px column): trainee badge, indicator", 66, new[] { Medal, Fixed(14) }),
        new("week coarse 86: +, indicator", 86, new[] { Fixed(18), Fixed(24) }),
        new("week coarse 58 (100 px column): +, indicator", 58, new[] { Fixed(18), Fixed(24) }),
        new("month 44: indicator", 44, new[] { Fixed(14) }),
        new("month 44: trainee badge, indicator", 44, new[] { Medal, Fixed(14) }),
        new("month 44: hover + and x", 44, new[] { Fixed(18), Fixed(18) }),
        new("month coarse 44: +, indicator", 44, new[] { Fixed(18), Fixed(24) }),
    };

    public static IEnumerable<object[]> ScenarioNames() =>
        All.SelectMany(a => new[] { 101.0, 40.0 }.Select(note => new object[] { a.Name, note }));

    /// <summary>The name and the note as the stylesheet declares them: the name keeps calendar.css's grow 1 / shrink 1 with the
    /// declared basis; the note keeps its natural width, capped at the declared share of the chip, with the declared shrink weight.</summary>
    private static (Item Name, Item Note) RuleItems(double content, double noteNatural, double chPx)
    {
        var css = Css;
        var name = Body(css, NameSelector);
        var note = Body(css, NoteSelector);
        var basis = Number(Declared(name, "flex-basis"), "ch") * chPx;
        var cap = Number(Declared(note, "max-inline-size"), "%") / 100;
        var shrink = Number(Declared(note, "flex-shrink"), "");
        return (new Item(1, 1, basis), new Item(0, shrink, noteNatural, 0, content * cap));
    }

    private static double TotalOf(double[] sizes) => sizes.Sum() + Gap * (sizes.Length - 1);

    [Theory]
    [MemberData(nameof(ScenarioNames))]
    public void TheDeclaredRules_NeverPushAnythingOutOfTheChip_AndKeepTheNameWhileTheNoteCanGiveWay(string scenarioName, double noteNatural)
    {
        var scenario = All.Single(a => a.Name == scenarioName);
        var (content, controls) = (scenario.Content, scenario.Controls);

        foreach (var chPx in new[] { 6.7, 7.2 })     // the width of "0" in the 12 px chip font, and a wider font for margin
        {
            var (nameItem, noteItem) = RuleItems(content, noteNatural, chPx);
            var sizes = Resolve(content, Gap, new[] { nameItem, noteItem }.Concat(controls).ToArray());

            // 1. the fix never adds a spill: only the fixed controls themselves (and the gaps) can exceed the content box, exactly as before
            var forcedSpill = Math.Max(0, scenario.FixedAndGaps - content);
            Math.Max(0, TotalOf(sizes) - content).Should().BeApproximately(forcedSpill, 0.05,
                $"{scenarioName}, note {noteNatural}, ch={chPx}: name and note must yield before anything is pushed out");

            // 2. whenever the fixed controls leave room for the name's three characters, the name keeps them (the note gave way first);
            //    otherwise nothing else can give and the name takes what the controls leave, as today
            if (scenario.FixedAndGaps + nameItem.Basis <= content)
                sizes[0].Should().BeGreaterThanOrEqualTo(nameItem.Basis - 0.1, $"{scenarioName}, note {noteNatural}, ch={chPx}: the name keeps its start while the note can give way");
            else
                sizes[0].Should().BeApproximately(Math.Max(0, content - scenario.FixedAndGaps), 0.05, $"{scenarioName}, note {noteNatural}, ch={chPx}: the controls leave this much");

            // 3. today's chip (name basis 0, note up to 100 %) never spills LESS: the fix is not worse anywhere
            var today = Resolve(content, Gap, new[] { new Item(1, 1, 0), new Item(0, 1, noteNatural, 0, content) }.Concat(controls).ToArray());
            (Math.Max(0, TotalOf(sizes) - content) - Math.Max(0, TotalOf(today) - content)).Should().BeLessThanOrEqualTo(0.05, $"{scenarioName}: not worse than today");
        }
    }

    [Fact]
    public void TheModel_ReproducesTheDefect_OnTodaysRules_AndTheEvidenceChip_AndTheFixKeepsTheName()
    {
        // the evidence chip: 109.7 px, content 94 px, a note of about 101 px natural width (the F shift note) and nothing else
        var today = Resolve(94, Gap, new Item(1, 1, 0), new Item(0, 1, 101, 0, 94));
        today[0].Should().BeApproximately(0, 0.01, "calendar.css today: the name is 0 px (measured nameWidth 0)");

        // a shorter note leaves a sliver (the "M." of evt02_A1_badges_en.png)
        Resolve(94, Gap, new Item(1, 1, 0), new Item(0, 1, 88, 0, 94))[0].Should().BeLessThan(8);

        var (nameItem, noteItem) = RuleItems(94, 101, 6.7);
        var fixedRule = Resolve(94, Gap, nameItem, noteItem);
        fixedRule[0].Should().BeApproximately(94 - 4 - 47, 0.01, "with the override: the note stops at half the chip, the name has the rest");
        fixedRule[1].Should().BeApproximately(47, 0.01);

        // a short note is not touched: name and note as today
        var (shortName, shortNote) = RuleItems(94, 20, 6.7);
        var shortFix = Resolve(94, Gap, shortName, shortNote);
        var shortToday = Resolve(94, Gap, new Item(1, 1, 0), new Item(0, 1, 20, 0, 94));
        shortFix[0].Should().BeApproximately(shortToday[0], 0.01);
        shortFix[1].Should().BeApproximately(shortToday[1], 0.01);
    }

    // ---- the compact month column and the controls: which spills are the fix's, which are not ---------------------------------

    [Fact]
    public void TheMonthColumn_WithTwoFixedControls_CollapsesTheName_ButNeverPushesAControlOut()
    {
        var (nameItem, noteItem) = RuleItems(44, 101, 6.7);

        // month, touch, + and the 24 px indicator: 18 + 24 + 3 gaps = 54 > 44 content: the controls alone overflow (today too); the name and note are 0
        var coarse = Resolve(44, Gap, nameItem, noteItem, Fixed(18), Fixed(24));
        coarse[0].Should().BeApproximately(0, 0.01);
        coarse[1].Should().BeApproximately(0, 0.01);

        // month, trainee badge + indicator: a hard 3ch floor would need 20 + 22 + 14 + 2 gaps = 64 > 44; the soft floor yields: name 0, nothing pushed out
        var badge = Resolve(44, Gap, nameItem, Medal, Fixed(14));
        TotalOf(badge).Should().BeApproximately(44, 0.01);
        badge[0].Should().BeApproximately(0, 0.01);
    }

    [Theory]
    [InlineData("week 66 (100 px column): hover + and x, indicator")]
    [InlineData("month coarse 44: +, indicator")]
    [InlineData("month 44: trainee badge, indicator")]
    [InlineData("week coarse 58 (100 px column): +, indicator")]
    public void TheFirstVersionsHardFloor_WouldHaveSpilled_Where_TheReviewNamedIt(string scenarioName)
    {
        // documents WHY the floor is soft: the same model with min-inline-size: 3ch (a hard floor, the first version of the fix) pushes
        // the chip's own controls out of the content box beyond what the controls force by themselves
        var scenario = All.Single(a => a.Name == scenarioName);
        var hardName = new Item(1, 1, 0, Min: 3 * 6.7);
        var sizes = Resolve(scenario.Content, Gap, new[] { hardName, new Item(0, 1000, 101, 0, scenario.Content * 0.5) }.Concat(scenario.Controls).ToArray());

        var forced = Math.Max(0, scenario.FixedAndGaps - scenario.Content);
        (Math.Max(0, TotalOf(sizes) - scenario.Content) - forced).Should().BeGreaterThan(10, "the hard floor adds a spill of its own; the soft floor adds none (the theory above)");
    }

    // ---- RTL-BADGE-HEAD-CLIP --------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Grid + " .excel-calendar__assignment-name")]
    [InlineData(Grid + " .excel-calendar__trainee-name")]
    [InlineData(UserTextNoteSelector)]
    public void TheUserTextOfAChip_ResolvesItsOwnDirection(string selector)
    {
        Declared(Body(Css, selector), "unicode-bidi").Should().Be("plaintext",
            "a Latin name on the RTL page must start at its own start edge, so the ellipsis cuts its tail, not its head");
    }

    [Fact]
    public void TheCommitmentChipsTimeRange_KeepsItsLtrIsolation()
    {
        // calendar.css makes the time range of a commitment chip an isolated LTR run ("20:00-02:00" must not be reordered);
        // the plaintext rule excludes it, and no rule of the sheet reaches it
        Rules(Css).Where(r => Declared(r.Body, "unicode-bidi") == "plaintext")
            .Where(r => r.Selector.Contains("assignment-note", StringComparison.Ordinal))
            .Should().OnlyContain(r => r.Selector.Contains(":not(.chip-commitment)", StringComparison.Ordinal));

        var note = Body(CalendarCss, ".excel-calendar__assignment.chip-commitment .excel-calendar__assignment-note");
        Declared(note, "direction").Should().Be("ltr");
        Declared(note, "unicode-bidi").Should().Be("isolate");
    }

    [Fact]
    public void TheFixIsCssOnly_TheChipMarkupCarriesNoDirAttribute()
    {
        // the markup budget of the chip must not grow: the partial writes the user-text spans without any dir attribute
        var markup = CssTestHelpers.ReadRepoFile("Pages", "Shared", "Components", "ExcelCalendarTable", "_CalendarRow.cshtml");

        Regex.IsMatch(markup, @"<span[^>]*excel-calendar__(assignment-name|assignment-note|trainee-name)[^>]*\sdir=").Should().BeFalse();
    }
}
