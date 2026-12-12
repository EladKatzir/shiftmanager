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
/// override in <c>calendar-annotations.css</c>, scoped under <c>[data-annotations-enabled]</c>: the note is capped at half of the
/// chip, the name has a floor, and the floor is lifted while a fine pointer is over the chip (its hover × and + take their room
/// there, exactly as in calendar.css, so the compact month view does not spill).
///
/// <b>RTL-BADGE-HEAD-CLIP.</b> A Latin name on the RTL page is a LTR run inside an RTL block: it is start-aligned at the right edge
/// and overflows to the left, so the ellipsis cuts the HEAD ("...t cleanup"). <c>unicode-bidi: plaintext</c> gives every user-text
/// element of the chip the direction of its own first strong character, so its start edge, its overflow and its ellipsis follow
/// the text itself. CSS only: no markup attribute, no byte of the switch-off page and no markup budget changes.
///
/// CSS text guards (no browser): the same technique as the earlier annotation CSS tests. What only a browser can prove (the real
/// computed widths and the side of the ellipsis) is listed in the task report as the E2E assertions.
/// </summary>
public class CalendarChipNameProtectionTests
{
    private const string Grid = ".excel-calendar[data-annotations-enabled]";
    private const string RowChip = Grid + " .excel-calendar__assignment:not(.chip-commitment):not(.chip-home)";
    private const string NameSelector = RowChip + " .excel-calendar__assignment-name";
    private const string NoteSelector = RowChip + " .excel-calendar__assignment-note";
    private const string HoverLiftSelector = RowChip + ":hover .excel-calendar__assignment-name";

    // the plaintext rule leaves out the commitment chip only (its note is an LTR-isolated time range); the HOME chip's note is user text too
    private const string UserTextNoteSelector = Grid + " .excel-calendar__assignment:not(.chip-commitment) .excel-calendar__assignment-note";

    private static readonly Regex CommentRegex = new(@"/\*.*?\*/", RegexOptions.Singleline | RegexOptions.Compiled);

    private static string Raw => CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar-annotations.css");

    private static string Css => CommentRegex.Replace(Raw, "");

    /// <summary>The EVT-02-FX section (banner comment to the end of the file), comments removed.</summary>
    private static string Section
    {
        get
        {
            var raw = Raw;
            var at = raw.IndexOf("EVT-02-FX", StringComparison.Ordinal);
            at.Should().BeGreaterThan(-1, "the section is introduced by an EVT-02-FX banner comment");
            return CommentRegex.Replace(raw[raw.LastIndexOf("/*", at, StringComparison.Ordinal)..], "");   // from the banner comment's opening, so the comment is stripped whole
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

    private static double Number(string value, string unit)
    {
        var m = Regex.Match(value, @"^(?<n>\d+(?:\.\d+)?)" + Regex.Escape(unit) + "$");
        m.Success.Should().BeTrue($"'{value}' must be a plain number of {unit}");
        return double.Parse(m.Groups["n"].Value, CultureInfo.InvariantCulture);
    }

    // ---- NAME-COLLAPSED -----------------------------------------------------------------------------------------------------

    [Fact]
    public void TheShiftName_OfARowChip_HasAReadableFloor()
    {
        var floor = Declared(Body(Css, NameSelector), "min-inline-size");

        floor.Should().NotBeNull("the name must never collapse to nothing");
        var chars = Number(floor!, "ch");
        chars.Should().BeGreaterThanOrEqualTo(3, "three characters and an ellipsis are the least that identifies a shift");
        chars.Should().BeLessThanOrEqualTo(6, "a larger floor would push the chip's own controls out of a narrow cell (see the fit model below)");
    }

    [Fact]
    public void TheAssignmentNote_OfARowChip_CannotTakeMoreThanHalfTheChip()
    {
        var cap = Declared(Body(Css, NoteSelector), "max-inline-size");

        cap.Should().NotBeNull("an uncapped note (calendar.css: max-width 100%) is what starved the name");
        Number(cap!, "%").Should().BeInRange(1, 50, "the name keeps at least the other half of the chip");
    }

    [Fact]
    public void TheFloor_IsLifted_OnlyWhileAFinePointerIsOverTheChip()
    {
        var css = Css;

        Declared(Body(css, HoverLiftSelector), "min-inline-size").Should().Be("0",
            "while the pointer is over the chip its hover x and + take their room (calendar.css), as today");

        // the lift sits inside the same media condition calendar.css uses to reveal those buttons
        Regex.IsMatch(css, @"@media\s*\(pointer:\s*fine\)\s*\{[^@]*?" + Regex.Escape(HoverLiftSelector) + @"\s*\{", RegexOptions.Singleline)
            .Should().BeTrue("the floor is lifted for a fine pointer only; a touch device has no hover and keeps the floor");
        var calendar = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");
        Regex.IsMatch(calendar, @"@media\s*\(pointer:\s*fine\)\s*\{[^@]*?\.excel-calendar__assignment:hover \.excel-calendar__remove-btn", RegexOptions.Singleline)
            .Should().BeTrue("calendar.css reveals the hover x under the same media condition: the lift mirrors it");

        // the lift must beat the floor: more specific (it is the floor's selector plus :hover), and later in the sheet
        var rules = Rules(css).ToList();
        rules.FindIndex(r => r.Selector == HoverLiftSelector).Should().BeGreaterThan(rules.FindIndex(r => r.Selector == NameSelector));
    }

    [Fact]
    public void TheDeclaredNumbers_KeepTheNameAndTheControlsInsideTheNarrowestChips()
    {
        // A MODEL of the declared numbers, not a layout: only a browser measures the real boxes.  ch is taken as 0.6 em of the
        // chip's 12 px font (7.2 px, wider than the 6.6-6.7 px of the app fonts, so the model is conservative).
        const double chPx = 7.2, gap = 4, ctxIndicator = 14, button = 18;
        var css = Css;
        var floor = Number(Declared(Body(css, NameSelector), "min-inline-size")!, "ch") * chPx;
        var cap = Number(Declared(Body(css, NoteSelector), "max-inline-size")!, "%") / 100;

        // content box of a chip: week column about 110 - 2 x 8 px padding; month (compact) column 60 - 2 x 4 cell - 2 x 4 chip
        foreach (var (view, content) in new[] { ("week", 94.0), ("month", 44.0) })
        {
            // the note case (the defect): with the note capped the name still has its share, and never less than the floor
            var nameWithNote = Math.Max(floor, content - content * cap - gap);
            nameWithNote.Should().BeGreaterThanOrEqualTo(floor, view);
            (content - gap - nameWithNote).Should().BeGreaterThanOrEqualTo(0, $"{view}: the note gets what is left, the chip does not overflow");
        }

        // not hovered, a shown context indicator beside the floor still fits even the month column
        (floor + gap + ctxIndicator).Should().BeLessThanOrEqualTo(44, "month: name floor + context indicator");
        // hovered in the WEEK view the floor is lifted too, but it would also fit: name floor + the + and x buttons + the indicator
        (floor + gap + button + gap + button + gap + ctxIndicator).Should().BeLessThanOrEqualTo(94, "week: name floor + + + x + context indicator");
        // hovered in the MONTH view the two buttons alone (+ and x) already fill the column: the floor MUST be lifted there
        (floor + gap + button + gap + button).Should().BeGreaterThan(44, "month hover: this is why the floor is lifted while a fine pointer is over the chip");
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

    [Theory]
    [InlineData("calendar.css")]
    [InlineData("components.css")]
    public void TheProtectedStylesheets_AreNotTheFix(string file)
    {
        var css = CssTestHelpers.ReadRepoFile("wwwroot", "css", file);

        css.Should().NotContain("EVT-02-FX").And.NotContain("plaintext");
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
        // the plaintext rule excludes it, and no rule of the section reaches it
        Rules(Css).Where(r => Declared(r.Body, "unicode-bidi") == "plaintext")
            .Where(r => r.Selector.Contains("assignment-note", StringComparison.Ordinal))
            .Should().OnlyContain(r => r.Selector.Contains(":not(.chip-commitment)", StringComparison.Ordinal));

        var calendar = CommentRegex.Replace(CssTestHelpers.ReadRepoFile("wwwroot", "css", "calendar.css"), "");
        var note = Body(calendar, ".excel-calendar__assignment.chip-commitment .excel-calendar__assignment-note");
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
