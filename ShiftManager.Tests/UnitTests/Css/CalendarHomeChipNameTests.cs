using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Css;

/// <summary>
/// FX-FINAL (browser defect D-B1, severity 3, found by the B-FINAL browser pass): on Shifts "By Person" the shift name of a HOME chip was
/// 5 px wide at 1440 px in English and 0 px in Hebrew (and at 412 px touch), with the annotation switch off AND on.
///
/// Cause (calendar.css, always on): a HOME chip is a row of two fixed icons (12 px each), the name (<c>flex: 1</c>, the FX-4 soft floor
/// <c>flex-basis: 3ch</c>), the time range and the optional note. The time range (<c>.chip-time</c>) had no flex or overflow rule at all:
/// as a flex item with the default <c>flex-shrink: 1</c> and the automatic minimum size it can only shrink down to its longest unbreakable
/// word (the wrapped "00:00-" = 32 px), so it kept those 32 px (plus its 4 px margin) and the NAME got what was left: 5 px in a 94 px
/// chip, nothing in an 82 px one. The FX-4 rules (name floor, note cap) cannot help: they act on the name and the note, not on the time.
///
/// Fix (calendar.css, the HOME part of C32, owner-approved): the time range gives way FIRST, like the note. It becomes one line that may
/// shrink to nothing and ends in an ellipsis (<c>flex-shrink: 1000</c> against the name's 1, <c>min-inline-size: 0</c>,
/// <c>overflow: hidden</c>, <c>text-overflow: ellipsis</c>, <c>white-space: nowrap</c>), so the name keeps its 3ch floor (about 20 px) as
/// long as the time can still give something. The two icons stay (they are the chip's identity); a wide chip is unchanged (the time keeps
/// its natural width, the name grows). A time range that does not fit is cut with an ellipsis (a HOME chip has no tooltip to carry it:
/// adding one would change the switch-off markup).
///
/// The rule is unscoped and the switch-on layer (calendar-annotations.css) declares nothing for the time range, so the switch-off and the
/// switch-on result are the same. Logical properties only, no new <c>!important</c>, so RTL needs nothing of its own.
///
/// CSS text guards plus the CSS flex algorithm over the declared numbers (no browser): the model first reproduces the measured defect
/// (5.4 px / 0 px), then shows the fix. The browser re-run of B-FINAL (<c>test_b_final</c> cases FX4 and FX4touch) is what confirms the real
/// computed widths.
/// </summary>
public class CalendarHomeChipNameTests
{
    private const string TimeSelector = ".excel-calendar__assignment.chip-home .chip-time";
    private const string RowChipName = ".excel-calendar__assignment:not(.chip-commitment) .excel-calendar__assignment-name";

    private static readonly string[] ImportantProperties = { "color" };

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Strip(string file) => CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", file), "");

    private static IEnumerable<(string Selector, string Body)> Rules(string css)
    {
        foreach (Match m in Regex.Matches(css, @"(?<sel>[^{};]+?)\s*\{(?<body>[^{}]*)\}"))
        {
            foreach (var selector in m.Groups["sel"].Value.Split(','))
                yield return (Regex.Replace(selector.Trim(), @"\s+", " "), m.Groups["body"].Value);
        }
    }

    private static Dictionary<string, string> TimeRule() =>
        Regex.Matches(string.Join("\n", Rules(Strip("calendar.css")).Where(r => r.Selector == TimeSelector).Select(r => r.Body)),
                @"(?<p>[\w-]+)\s*:\s*(?<v>[^;]+);")
            .ToDictionary(m => m.Groups["p"].Value, m => m.Groups["v"].Value.Trim());

    // ---- the rule ----------------------------------------------------------------------------------------------------------------

    [Fact]
    public void TheHomeTime_IsOneLine_ThatMayShrinkToNothing_AndEndsInAnEllipsis()
    {
        var time = TimeRule();

        time.GetValueOrDefault("white-space").Should().Be("nowrap", "one line: a wrapped time range (two lines) is what held 32 px of the chip");
        time.GetValueOrDefault("overflow").Should().Be("hidden");
        time.GetValueOrDefault("text-overflow").Should().Be("ellipsis", "a squeezed time range is cut at its end, not mid-glyph");
        time.GetValueOrDefault("min-inline-size").Should().Be("0", "the automatic minimum (its longest word) is exactly what starved the name");
    }

    [Fact]
    public void TheHomeTime_GivesWayBeforeTheName_ByAShrinkWeightThatDwarfsTheNames()
    {
        var time = TimeRule();

        // the flex shrink is weighted by the base size: the name (shrink 1, basis 3ch = 20 px) must stay a rounding error next to the time
        // (shrink x its natural width); the note uses 1000 for the same reason (FX-4)
        time.Should().ContainKey("flex-shrink");
        double.Parse(time["flex-shrink"], CultureInfo.InvariantCulture).Should().BeGreaterThanOrEqualTo(100);
    }

    [Fact]
    public void TheHomeTimeRule_KeepsItsLook_AndUsesLogicalPropertiesOnly_WithNoNewImportant()
    {
        var time = TimeRule();

        time.Should().Contain(new KeyValuePair<string, string>("opacity", "0.75"));
        time.Should().Contain(new KeyValuePair<string, string>("font-size", "0.7rem"));
        time.Should().Contain(new KeyValuePair<string, string>("margin-inline-start", "0.25rem"));
        time.Keys.Should().NotContain(k => Regex.IsMatch(k, @"^(min|max)-width$|(margin|padding)-(left|right)$|^(left|right)$"), "RTL-first: logical properties only");
        time.Where(p => p.Value.Contains("!important", StringComparison.Ordinal)).Select(p => p.Key).Should().BeEquivalentTo(ImportantProperties,
            "the colour was already !important (the HOME palette contrast); nothing else may be");
    }

    [Fact]
    public void TheSwitchOnLayer_DeclaresNothingForTheHomeTime_SoSwitchOffAndSwitchOnAreTheSame()
    {
        var rules = Rules(Strip("calendar-annotations.css")).Where(r => r.Selector.Contains("chip-time", StringComparison.Ordinal)
                                                                         || r.Selector.Contains("chip-home", StringComparison.Ordinal)
                                                                         || r.Selector.Contains("chip-label", StringComparison.Ordinal)).ToList();

        rules.Should().BeEmpty("the time range is styled by calendar.css alone: with the switch on the cascade for it is the same");
    }

    [Fact]
    public void TheCommitmentChip_AndTheNameRuleOfFx4_AreNotTouched()
    {
        // the HOME fix must not edit what FX-4 pinned: the name keeps exactly its soft floor and the HOME chip stays covered by it
        var css = Strip("calendar.css");
        var name = Rules(css).Where(r => r.Selector == RowChipName).Select(r => r.Body).ToList();

        name.Should().Contain(b => Regex.IsMatch(b, @"flex-basis\s*:\s*3ch\s*;"));
        Rules(css).Where(r => r.Selector == RowChipName).SelectMany(r => Regex.Matches(r.Body, @"(?<p>[\w-]+)\s*:").Select(m => m.Groups["p"].Value))
            .Should().Equal("flex-basis");
    }

    // ---- the fit model: the CSS flex algorithm over the declared numbers ------------------------------------------------------

    private readonly record struct Item(double Grow, double Shrink, double Basis, double Min = 0, double Max = double.PositiveInfinity);

    /// <summary>CSS Flexbox 9.7 "Resolve Flexible Lengths" for ONE row line (no wrapping), the same model as
    /// <c>CalendarChipNameProtectionTests</c> (copied, so the two stay independent).</summary>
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

        double Free() => container - gaps - Enumerable.Range(0, n).Sum(i => frozen[i] ? target[i] : items[i].Basis);

        var initialFree = Free();
        while (frozen.Any(f => !f))
        {
            var free = Free();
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

    private const double Gap = 4;               // var(--space-1)
    private const double Icon = 12;             // .chip-home .chip-icon svg
    private const double ChipFrame = 16.4;      // padding 0.45rem x 2 + border 1px x 2
    private const double TimeMargin = 4;        // .chip-time margin-inline-start: 0.25rem
    private const double NameBasis = 19.99;     // 3ch of the chip's font, measured (B-FINAL, D-B1)
    private const double OneCh = 6.5;           // 1ch, what test_b_final calls "not clipped to nothing"
    private const double TimeNatural = 62;      // "00:00-23:59" on one line at 0.7rem (the measured 32.19 px wrapped half + about 30 px)
    private const double TimeMinContent = 32.19; // measured: the automatic minimum of the time today (its first unbreakable word)
    private const double NoteNatural = 300;     // a 78-character note at 9 px, far wider than any chip

    /// <summary>The name's width in a HOME chip of <paramref name="chip"/> px: icon, icon, name, time, and a note if asked for.</summary>
    private static double[] HomeChip(double chip, Item time, bool withNote)
    {
        var content = chip - ChipFrame - TimeMargin;
        var items = new List<Item> { new(0, 0, Icon, Icon, Icon), new(0, 0, Icon, Icon, Icon), new(1, 1, NameBasis), time };
        if (withNote)
            items.Add(new Item(0, 1000, NoteNatural, 0, (chip - ChipFrame) * 0.5));
        return Resolve(content, Gap, items.ToArray());
    }

    private static Item TimeToday => new(0, 1, TimeNatural, TimeMinContent);

    private static Item TimeFixed
    {
        get
        {
            var time = TimeRule();
            time.Should().ContainKey("flex-shrink");
            return new Item(0, double.Parse(time["flex-shrink"], CultureInfo.InvariantCulture), TimeNatural, 0);
        }
    }

    [Theory]
    [InlineData(94, 5.4)]    // English, 1440 px: the measured 5.38 px
    [InlineData(82, 0)]      // Hebrew, 1440 px: the measured 0 px
    public void TheModel_ReproducesTheMeasuredDefect_OfTheTimeRangeAsItWasBefore(double chip, double measured)
    {
        HomeChip(chip, TimeToday, withNote: false)[2].Should().BeApproximately(measured, 0.1,
            "the model must reproduce the browser measurement before it is trusted for the fix");
    }

    [Theory]
    [InlineData(94, false)]
    [InlineData(94, true)]
    [InlineData(82, false)]
    [InlineData(82, true)]
    [InlineData(78, false)]
    public void TheName_KeepsItsThreeCharacterFloor_InTheChipsOfTheEvidence_WithAndWithoutANote(double chip, bool withNote)
    {
        var sizes = HomeChip(chip, TimeFixed, withNote);

        sizes[2].Should().BeApproximately(NameBasis, 0.05, "the time range (and the note) gave way; the name keeps 3ch");
        sizes[3].Should().BeGreaterThanOrEqualTo(0);
        sizes[0].Should().Be(Icon);
        sizes[1].Should().Be(Icon, "the two icons stay");
    }

    // the narrowest chips that can still show one character beside the two icons, the gaps and the time margin: with a note (4 gaps)
    // 66.4 px, without (3 gaps) 62.4 px. Narrower than that (the 60 px month column: a chip of about 52 px) the chip is its two icons, as
    // every chip yields to its fixed parts there; the icons stay on purpose (owner: HOME is recognised by them), so that case is not pinned.
    [Theory]
    [InlineData(78, true)]   // 17.6 px: the note's own gap leaves 2 px less than the 3ch floor, still far more than before the fix (0)
    [InlineData(70, true)]
    [InlineData(68, true)]
    [InlineData(64, false)]
    [InlineData(63, false)]
    public void TheName_IsNeverClippedToNothing_InTheNarrowerChips_NotJustTheWideOnes(double chip, bool withNote)
    {
        var sizes = HomeChip(chip, TimeFixed, withNote);

        sizes[2].Should().BeGreaterThanOrEqualTo(OneCh - 0.5, "at least one character: what is left once the icons, the gaps and the time margin are paid");
        sizes[2].Should().BeGreaterThan(HomeChip(chip, TimeToday, withNote)[2], "and more than before the fix");
    }

    [Fact]
    public void AWideChip_IsUnchanged_TheTimeKeepsItsNaturalWidth_TheNameGrows()
    {
        var before = HomeChip(200, TimeToday, withNote: false);
        var after = HomeChip(200, TimeFixed, withNote: false);

        after.Should().Equal(before, "with room to spare nothing shrinks, so the rule changes no wide chip");
        after[3].Should().Be(TimeNatural);
        after[2].Should().BeGreaterThan(NameBasis);
    }

    [Fact]
    public void TheTimeRange_GivesWayBeforeTheName_AtEveryWidthDownToTheIconsAlone()
    {
        for (double chip = 200; chip >= 60; chip -= 2)
        {
            var sizes = HomeChip(chip, TimeFixed, withNote: false);
            var minimum = Math.Min(NameBasis, chip - ChipFrame - TimeMargin - 2 * Icon - 3 * Gap);
            sizes[2].Should().BeGreaterThanOrEqualTo(minimum - 0.05,
                $"chip {chip}: the name must hold min(3ch, what the icons leave) before the time gives up its last pixel");
        }
    }
}
