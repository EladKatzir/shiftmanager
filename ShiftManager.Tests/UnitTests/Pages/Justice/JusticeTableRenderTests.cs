using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Justice;
using K = ShiftManager.Tests.Helpers.JusticeRenderKit;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B2, plan 10 sections 5.2 / 5.3: the ONE table renderer (<c>_JusticeTable.cshtml</c>), driven by hand-built golden
/// <see cref="FairnessView"/>s (G2a, G3, G4, G5, G6; plan 7.4). Every numeric cell is read back by its <c>data-fair-col</c>, so a test
/// states the exact text a person sees, whatever the layout. The partial is the app's real Razor view, rendered anonymously
/// through <see cref="RazorPartialRenderer"/>.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class JusticeTableRenderTests
{
    private const string Minus = "−";

    private readonly RazorPartialRenderer _renderer;

    public JusticeTableRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static FairnessView Shifts(FairnessTable table, bool compare = false, FairnessBasis basis = FairnessBasis.BySize, FairnessRowsMode rows = FairnessRowsMode.People)
        => K.ViewOf(FairnessTab.Shifts, table, compare, basis, rows);

    private Task<Rendered> Render(FairnessView view, bool drawer = false, CultureInfo? culture = null)
        => K.RenderTableAsync(_renderer, view, null, drawer, culture);

    private static string C(Rendered r, string domId, string col) => Rendered.Cell(r.Row(domId), col);

    // one row, several columns / several rows, one column: params, so no constant-array argument (CA1861) is built at each call site
    private static List<string> Cols(Rendered r, string domId, params string[] cols) => cols.Select(c => C(r, domId, c)).ToList();

    private static List<string> Rows(Rendered r, string col, params string[] domIds) => domIds.Select(id => C(r, id, col)).ToList();

    private static string[] Header(Rendered r) => r.Root.Select("thead th[data-fair-col]").Select(t => t.Attr("data-fair-col")!).ToArray();

    private static string HeaderText(Rendered r, string col) => r.Root.Single($"thead th[data-fair-col=\"{col}\"]").InnerText();

    // ---- G2a: Shifts, people ----------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsPeople_HeaderOrder_IsNameTotalAverageDifferencePercentThenTheFiveTimeRanges()
    {
        var page = await Render(Shifts(K.ShiftsPeople()));

        Header(page).Should().Equal("name", "total", "expected", "diff", "pct", "b-morning", "b-afternoon", "b-middle", "b-night", "b-other");
        HeaderText(page, "name").Should().Be("Name");
        HeaderText(page, "total").Should().Be("Total");
        HeaderText(page, "expected").Should().Be("Average");
        HeaderText(page, "diff").Should().Be("Difference");
        HeaderText(page, "pct").Should().Be("%");
        HeaderText(page, "b-morning").Should().Be("Morning");
        HeaderText(page, "b-afternoon").Should().Be("Afternoon");
        HeaderText(page, "b-middle").Should().Be("Middle");
        HeaderText(page, "b-night").Should().Be("Night");
        HeaderText(page, "b-other").Should().Be("Other");
        page.Root.Single("table.fair-table").Attr("data-fair-unit").Should().Be("shifts");
    }

    [Fact]
    public async Task ShiftsPeople_EveryCellPrintsTheGoldenText()
    {
        var page = await Render(Shifts(K.ShiftsPeople()));

        (C(page, "p1", "total"), C(page, "p1", "expected"), C(page, "p1", "diff"), C(page, "p1", "pct")).Should().Be(("10 = 7 + 3", "6.0", "+4.0", "+67%"));
        (C(page, "p2", "total"), C(page, "p2", "diff"), C(page, "p2", "pct")).Should().Be(("6 = 6 + 0", "0.0", "0%"));
        (C(page, "p3", "total"), C(page, "p3", "diff"), C(page, "p3", "pct")).Should().Be(("4 = 3 + 1", $"{Minus}2.0", $"{Minus}33%"));
        (C(page, "p4", "total"), C(page, "p4", "diff"), C(page, "p4", "pct")).Should().Be(("4 = 4 + 0", $"{Minus}2.0", $"{Minus}33%"));
    }

    [Fact]
    public async Task ShiftsPeople_BreakdownCells_PrintTheCountAndCarryTheirTint()
    {
        var page = await Render(Shifts(K.ShiftsPeople()));

        // G2e: Morning 6, 3, 1, 2 against a cell average of 3.0 -> Dana over, the third person under, the others untagged
        Rows(page, "b-morning", "p1", "p2", "p3", "p4").Should().Equal("6", "3", "1", "2");
        page.Row("p1").Single("td[data-fair-col=\"b-morning\"]").HasClass("fair-cell--over").Should().BeTrue();
        page.Row("p3").Single("td[data-fair-col=\"b-morning\"]").HasClass("fair-cell--under").Should().BeTrue();
        page.Row("p2").Single("td[data-fair-col=\"b-morning\"]").HasClass("fair-cell--over").Should().BeFalse();
        page.Row("p4").Single("td[data-fair-col=\"b-morning\"]").HasClass("fair-cell--under").Should().BeFalse("1 shift is under the 2-shift floor");
        page.Row("p1").Single("td[data-fair-col=\"b-morning\"]").InnerText().Should().Contain("+3 above the average", "a tinted cell also says it in words");
        Rows(page, "b-afternoon", "p1", "p2", "p3", "p4").Should().OnlyContain(v => v == "0");
    }

    // ---- G3 / G3c: Shifts, desks ------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsDesks_HeaderOrder_AddsEligiblePeopleAndPerPerson_AndCallsTheAverageFairShare()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks));

        Header(page).Should().Equal("name", "people", "total", "perperson", "expected", "diff", "pct", "b-morning", "b-afternoon", "b-middle", "b-night", "b-other");
        HeaderText(page, "people").Should().Be("Eligible people");
        HeaderText(page, "perperson").Should().Be("Per person");
        HeaderText(page, "expected").Should().Be("Fair share");
    }

    [Fact]
    public async Task ShiftsDesks_BySize_SAndLPrintTheGoldenCells()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize), basis: FairnessBasis.BySize, rows: FairnessRowsMode.Desks));

        // G3: S 35 = 30 + 5, 5.0 each, fair share 28.0, +7.0, +25%; L 73 = 60 + 13, 3.7 each (3.65 rounds away from zero), 80.0, -7.0, -9% (8.75)
        Cols(page, "d1", "people", "total", "perperson", "expected", "diff", "pct").Should().Equal("7", "35 = 30 + 5", "5.0", "28.0", "+7.0", "+25%");
        Cols(page, "d2", "people", "total", "perperson", "expected", "diff", "pct").Should().Equal("20", "73 = 60 + 13", "3.7", "80.0", $"{Minus}7.0", $"{Minus}9%");
        (C(page, "d1", "b-morning"), C(page, "d1", "b-night")).Should().Be(("20", "15"));
        (C(page, "d2", "b-morning"), C(page, "d2", "b-night")).Should().Be(("50", "23"));
        page.Row("d1").Single("td[data-fair-col=\"total\"]").Select(".fair-chip--over").Should().HaveCount(1);
        page.Row("d2").Single("td[data-fair-col=\"total\"]").Select(".fair-chip").Should().BeEmpty("7 is under 25% of 80");

        // G3 Night cells (plan 7.4): S 15 against a fair share of 9.9 is +5.1, +52% -> tinted over; L 23 against 28.1 is -5.1, -18% -> not tinted
        // (under 25% of the share); Morning S is only +10% and Morning L -4%, so neither of those is tinted either
        Cols(page, "d1", "b-night").Should().Equal("15");
        page.Row("d1").Single("td[data-fair-col=\"b-night\"]").HasClass("fair-cell--over").Should().BeTrue("Night S is +52% and +5.1 over its fair share");
        page.Row("d1").Single("td[data-fair-col=\"b-night\"]").HasClass("fair-cell--under").Should().BeFalse();
        page.Row("d2").Single("td[data-fair-col=\"b-night\"]").HasClass("fair-cell--over").Should().BeFalse();
        page.Row("d2").Single("td[data-fair-col=\"b-night\"]").HasClass("fair-cell--under").Should().BeFalse("Night L is -18%, under the 25% flag");
        page.Row("d1").Single("td[data-fair-col=\"b-morning\"]").HasClass("fair-cell--over").Should().BeFalse("Morning S is only +10%");
        page.Row("d2").Single("td[data-fair-col=\"b-morning\"]").HasClass("fair-cell--under").Should().BeFalse("Morning L is only -4%");
    }

    [Fact]
    public async Task ShiftsDesks_EqualShare_BothDesksAreExpectedTheSameTotal()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.EqualShare), basis: FairnessBasis.EqualShare, rows: FairnessRowsMode.Desks));

        Cols(page, "d1", "expected", "diff", "pct").Should().Equal("54.0", $"{Minus}19.0", $"{Minus}35%");
        Cols(page, "d2", "expected", "diff", "pct").Should().Equal("54.0", "+19.0", "+35%");
        page.Row("d1").Select(".fair-chip--under").Should().HaveCount(1);
        page.Row("d2").Select(".fair-chip--over").Should().HaveCount(1);
    }

    [Fact]
    public async Task ShiftsDesks_AZeroEligibleDesk_IsGreyedWithDashesAndTheNoDoersLabel()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks));

        var z = page.Row("d3");
        z.Single("tr.fair-row").HasClass("fair-row--muted").Should().BeTrue();
        z.InnerText().Should().Contain("⊘").And.Contain("No one here does these shifts");
        C(page, "d3", "people").Should().Be("0");
        C(page, "d3", "total").Should().Be("0 = 0 + 0", "the real numbers are printed where there are any");
        Cols(page, "d3", "perperson", "expected", "diff", "pct", "b-morning").Should().OnlyContain(v => v == "—");
        z.Select(".fair-chip").Should().BeEmpty();
    }

    // ---- G5: Chores ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ChoresPeople_PrintHoursChoreCountAndTheAverage()
    {
        var view = K.ViewOf(FairnessTab.Chores, K.ChoresPeople());
        var page = await Render(view);

        Header(page).Should().Equal("name", "total", "count", "expected", "diff", "pct");
        HeaderText(page, "total").Should().Be("Hours");
        HeaderText(page, "count").Should().Be("Chores");
        HeaderText(page, "expected").Should().Be("Average");
        page.Root.Single("table.fair-table").Attr("data-fair-unit").Should().Be("hours");
        Cols(page, "p1", "total", "count", "expected", "diff", "pct").Should().Equal("16.0 = 16.0 + 0.0", "2", "8.0", "+8.0", "+100%");
        Cols(page, "p4", "total", "count", "diff", "pct").Should().Equal("0.0 = 0.0 + 0.0", "0", $"{Minus}8.0", $"{Minus}100%");
        Cols(page, "p2", "total", "diff", "pct").Should().Equal("8.0 = 8.0 + 0.0", "0.0", "0%");
        page.Row("p1").Select(".fair-chip--over").Single().InnerText().Should().Contain("+8h", "the chip keeps the short hours form");
    }

    [Fact]
    public async Task ChoresPeople_NotDoingChores_IsAGreySectionWithGlyphLabelAndDashes()
    {
        var page = await Render(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()));

        var section = page.Root.Single("tbody.fair-notcounted");
        section.Attr("data-collapsed").Should().Be("false", "chores shows its grey section open");
        section.Single("button.fair-toggle").InnerText().Should().Contain("Not doing chores (1) · not in the average");
        var e = page.Row("p5");
        e.HasClass("fair-row--muted").Should().BeTrue();
        e.Has("hidden").Should().BeFalse();
        e.Single("th").InnerText().Should().Contain("⊘").And.Contain("E").And.Contain("Not doing chores");
        C(page, "p5", "total").Should().Be("8.0 = 8.0 + 0.0");
        C(page, "p5", "count").Should().Be("1");
        Cols(page, "p5", "expected", "diff", "pct").Should().OnlyContain(v => v == "—");
        section.Select(".fair-chip").Should().BeEmpty();
    }

    [Fact]
    public async Task ChoresGroups_PrintDoersHoursChoresPerPersonAndFairShare()
    {
        var page = await Render(K.ViewOf(FairnessTab.Chores, K.ChoresGroups()));

        Header(page).Should().Equal("name", "people", "total", "count", "perperson", "expected", "diff", "pct");
        HeaderText(page, "people").Should().Be("Chore-doers");
        HeaderText(page, "perperson").Should().Be("Hours per person");
        HeaderText(page, "expected").Should().Be("Fair share");
        Cols(page, "d1", "people", "total", "count", "perperson", "expected", "diff", "pct")
            .Should().Equal("5", "40.0 = 40.0 + 0.0", "5", "8.0", "32.0", "+8.0", "+25%");
        Cols(page, "d2", "total", "diff", "pct").Should().Equal("24.0 = 24.0 + 0.0", $"{Minus}8.0", $"{Minus}25%");
        page.Root.Single("[data-fair-notcounted-caption]").InnerText().Should().Contain("Not doing chores (1)");
    }

    // ---- G6: On-call ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_PrintDaysAndTheAverage_WithNoTagsBelowTheTwoDayFloor()
    {
        var page = await Render(K.ViewOf(FairnessTab.OnCall, K.OnCallPeople()));

        Header(page).Should().Equal("name", "total", "expected", "diff", "pct");
        HeaderText(page, "total").Should().Be("Days");
        HeaderText(page, "expected").Should().Be("Average (days)");
        page.Root.Single("table.fair-table").Attr("data-fair-unit").Should().Be("days");
        Cols(page, "p10", "total", "expected", "diff", "pct").Should().Equal("2 = 1 + 1", "1.0", "+1.0", "+100%");
        Cols(page, "p8", "total", "diff", "pct").Should().Equal("0 = 0 + 0", $"{Minus}1.0", $"{Minus}100%");
        page.Root.Select(".fair-chip").Should().BeEmpty("1 day is under the 2-day floor (G6)");
    }

    [Fact]
    public async Task OnCall_SwitchedOffPeople_AreCollapsedGreyRowsWithDashes()
    {
        var page = await Render(K.ViewOf(FairnessTab.OnCall, K.OnCallPeople()));

        var section = page.Root.Single("tbody.fair-notcounted");
        section.Attr("data-collapsed").Should().Be("true");
        var toggle = section.Single("button.fair-toggle");
        toggle.InnerText().Should().Contain("Not counted (2) · switched off for this duty");
        toggle.Attr("aria-expanded").Should().Be("false");
        foreach (var id in new[] { "p4", "p11" })
        {
            var row = page.Row(id);
            row.Has("hidden").Should().BeTrue("a collapsed section hides its rows until the toggle opens it");
            row.Single("th").InnerText().Should().Contain("⊘").And.Contain("Switched off");
            Cols(page, id, "expected", "diff", "pct").Should().OnlyContain(v => v == "—");
        }
        C(page, "p4", "total").Should().Be("1 = 1 + 0");
        C(page, "p11", "total").Should().Be("1 = 0 + 1");
    }

    [Fact]
    public async Task OnCall_ALockedMoleculeRow_ShowsTheLockedLabel_AndNoPersonNames()
    {
        var page = await Render(K.ViewOf(FairnessTab.OnCall, K.OnCallMolecules()));

        var alpha = page.Row("m1");
        var name = alpha.Single("th").InnerText();
        name.Should().Contain("Alpha").And.Contain("\U0001F512").And.Contain("4 people · you can't open this molecule").And.Contain("1.5 each");
        alpha.Single("tr.fair-row").HasClass("fair-row--locked").Should().BeTrue();
        alpha.Select("a").Should().BeEmpty();
        Cols(page, "m1", "total", "expected", "diff", "pct").Should().Equal("6 = 4 + 2", "4.0", "+2.0", "+50%");
        page.Root.Select("[data-fair-person]").Should().BeEmpty("a locked molecule row never lists people");
        HeaderText(page, "expected").Should().Be("Fair share");
    }

    // ---- G4: Compare ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Compare_People_AddsThenAndChangeRightAfterTheTotal()
    {
        var page = await Render(Shifts(K.ShiftsPeople(compare: true), compare: true));

        Header(page).Should().Equal("name", "total", "then", "change", "expected", "diff", "pct", "b-morning", "b-afternoon", "b-middle", "b-night", "b-other");
        HeaderText(page, "then").Should().Be("Then");
        HeaderText(page, "change").Should().Be("Change");
        // G4: then 7 / 6 / 5 / 0, change +3 / 0 / -1 / +4; the flags and the other columns are "now" (as G2a)
        Rows(page, "then", "p1", "p2", "p3", "p4").Should().Equal("7", "6", "5", "0");
        Rows(page, "change", "p1", "p2", "p3", "p4").Should().Equal("+3", "0", $"{Minus}1", "+4");
        C(page, "p1", "total").Should().Be("10 = 7 + 3");
        page.Row("p1").Single("td[data-fair-col=\"then\"]").Attr("dir").Should().Be("ltr");
    }

    [Fact]
    public async Task Compare_People_CaptionNamesThePeriodAndTheAverageThenAndNow()
    {
        var page = await Render(Shifts(K.ShiftsPeople(compare: true), compare: true));

        var caption = page.Root.Single(".fair-compare-caption").InnerText();
        caption.Should().Contain("Compared with 1 Nov 2026–30 Nov 2026").And.Contain("Average then 4.5 → now 6.0");
        page.Root.Single("caption").InnerText().Should().Contain("Average then 4.5 → now 6.0", "a screen reader gets the caption too");
    }

    [Fact]
    public async Task Compare_Desks_AddThenChangeAndThenPerPerson()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize, compare: true), compare: true, rows: FairnessRowsMode.Desks));

        Header(page).Should().Equal("name", "people", "total", "then", "change", "thenperperson", "perperson", "expected", "diff", "pct", "b-morning", "b-afternoon", "b-middle", "b-night", "b-other");
        HeaderText(page, "thenperperson").Should().Be("Then per person");
        Cols(page, "d1", "then", "change", "thenperperson").Should().Equal("28", "+7", "4.0");
        Cols(page, "d2", "then", "change", "thenperperson").Should().Equal("80", $"{Minus}7", "4.0");
    }

    [Fact]
    public async Task Compare_Desks_Caption_SaysPerPersonUnderBySizeAndFairShareUnderEqualShare()
    {
        var bySize = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize, compare: true), compare: true, rows: FairnessRowsMode.Desks));
        var equal = await Render(Shifts(K.ShiftsDesks(FairnessBasis.EqualShare, compare: true), compare: true, basis: FairnessBasis.EqualShare, rows: FairnessRowsMode.Desks));

        bySize.Root.Single(".fair-compare-caption").InnerText().Should().Contain("Per person then 4.0 → now 4.0");
        equal.Root.Single(".fair-compare-caption").InnerText().Should().Contain("Fair share then 54.0 → now 54.0");
        Cols(equal, "d1", "then", "change").Should().Equal("28", "+7");
    }

    [Fact]
    public async Task Compare_Chores_PrintHoursForThenAndChange()
    {
        var page = await Render(K.ViewOf(FairnessTab.Chores, K.ChoresPeople(compare: true), compare: true));

        // G5c: only A had a chore then (8.0 h); the average then is 2.0 h, now 8.0 h
        Rows(page, "then", "p1", "p2", "p3", "p4", "p5").Should().Equal("8.0", "0.0", "0.0", "0.0", "0.0");
        Rows(page, "change", "p1", "p2", "p3", "p4", "p5").Should().Equal("+8.0", "+8.0", "+8.0", "0.0", "+8.0");
        page.Root.Single(".fair-compare-caption").InnerText().Should().Contain("Average then 2.0 → now 8.0");
    }

    // ---- compact rows (drawer) -----------------------------------------------------------------------------------------

    [Fact]
    public async Task Compact_APersonRow_PrintsLines1To3WithTheSameFigures()
    {
        var plain = await Render(Shifts(K.ShiftsPeople()), drawer: true);

        plain.Root.Exists("table").Should().BeFalse("the drawer has no table");
        plain.Root.Single("ol.fair-clist").Has("data-fair-sortable").Should().BeTrue();
        plain.Root.Select("select[data-fair-sort-select] option").Select(o => o.InnerText()).Should().Equal("Total", "Name", "Difference");
        var dana = plain.Row("p1");
        dana.Tag.Should().Be("li");
        dana.HasClass("fair-crow").Should().BeTrue();
        dana.Single(".fair-crow__l1").InnerText().Should().Contain("Dana").And.Contain("+4");
        dana.Single(".fair-crow__l2").InnerText().Should().Be("10 = 7 + 3 · avg 6.0 · +4.0 (+67%)");
        dana.Exists(".fair-crow__l3").Should().BeFalse("no comparison, no third line");

        var compared = await Render(Shifts(K.ShiftsPeople(compare: true), compare: true), drawer: true);
        compared.Row("p1").Single(".fair-crow__l3").InnerText().Should().Be("then 7 → now 10 (+3)");
        compared.Row("p3").Single(".fair-crow__l3").InnerText().Should().Be($"then 5 → now 4 ({Minus}1)");
    }

    [Fact]
    public async Task Compact_ADeskRow_PrintsLines1To3_AndTheExpandButtonEndsLine1()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize, compare: true), compare: true, rows: FairnessRowsMode.Desks), drawer: true);

        var s = page.Row("d1");
        s.Single(".fair-crow__l2").InnerText().Should().Be("7 people · 35 = 30 + 5 · 5.0 each · fair share 28.0 · +7.0 (+25%)");
        s.Single(".fair-crow__l3").InnerText().Should().StartWith("then 28 → now 35 (+7)").And.Contain("Then per person 4.0");
        var l1 = s.Single(".fair-crow__l1");
        l1.Exists("a[data-justice-fragment-link]").Should().BeTrue();
        l1.Exists("button.fair-expand").Should().BeTrue("the expand button sits at the end of line 1, so the name link and the button never overlap");
        var detail = s.Single("div[id=\"fair-detail-shifts-desks-d1\"]");
        detail.Has("hidden").Should().BeTrue();
        detail.InnerText().Should().Contain("Morning shift").And.Contain("Night shift");
        page.Row("d3").HasClass("fair-row--muted").Should().BeTrue("a desk without eligible people is a grey row in the drawer too");
    }

    [Fact]
    public async Task Compare_Hebrew_TheLineReadsThenArrowNow_WithEachNumberInItsOwnLtrSpan()
    {
        var page = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize, compare: true), compare: true, rows: FairnessRowsMode.Desks), drawer: true, culture: K.He());

        var l3 = page.Row("d1").Single(".fair-crow__l3");
        l3.InnerText().Should().StartWith("קודם 28 ← עכשיו 35 (+7)");
        var spans = l3.Select("span[dir=\"ltr\"]").Select(s => s.InnerText()).ToList();
        spans.Should().Contain("28").And.Contain("35").And.Contain("+7");
    }

    // ---- bar, total cell, chip ------------------------------------------------------------------------------------------

    [Fact]
    public async Task Bar_CustomProperties_AreInvariantOneDecimalNumbers_EvenUnderACommaCulture()
    {
        var page = await Render(Shifts(K.ShiftsPeople()), culture: K.He());

        var bar = page.Row("p1").Single(".fair-bar");
        bar.Attr("aria-hidden").Should().Be("true");
        bar.Attr("style").Should().Be("--done:70.0;--plan:30.0;--avg:60.0", "7 + 3 of a scale of 10, the average tick at 6");
        var desks = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks), culture: K.He());
        desks.Row("d1").Single(".fair-bar").Attr("style").Should().Be("--done:37.5;--plan:6.3;--avg:35.0", "30 and 5 of a scale of 80 (6.25 rounds away from zero), the fair share 28 at 35.0");
        desks.Root.Select(".fair-bar").Select(b => b.Attr("style")).Should().OnlyContain(s => !s!.Contains(','));
        page.Row("p1").Exists(".fair-bar__done").Should().BeTrue();
        page.Row("p1").Exists(".fair-bar__plan").Should().BeTrue();
        page.Row("p1").Exists(".fair-bar__avg").Should().BeTrue();
    }

    [Fact]
    public async Task TotalCell_ReadsNineEqualsSixPlusThree_AndTheHiddenTextSaysItInWords()
    {
        var row = FairnessTestData.PersonRow(1, "Tal", 6, 3, 6.3m);
        var table = FairnessTestData.Table("t", FairnessUnit.Shifts, FairnessRowKind.Person, [row], false);
        var page = await Render(Shifts(table));

        var cell = page.Row("p1").Single("td[data-fair-col=\"total\"]");
        cell.Single(".fair-num").InnerText().Should().Be("9 = 6 + 3");
        cell.Single(".fair-num").Attr("dir").Should().Be("ltr");
        cell.Single(".visually-hidden").InnerText().Should().Be("9 in total: 6 done, 3 planned");
    }

    [Fact]
    public async Task Chip_IsAGlyphAnLtrNumberAndHiddenText_SoColourNeverCarriesTheMeaning()
    {
        var people = await Render(Shifts(K.ShiftsPeople()));
        var over = people.Row("p1").Single(".fair-chip--over");
        over.Single("span[aria-hidden=\"true\"]").InnerText().Should().Be("▲");
        over.Single("span[dir=\"ltr\"]").InnerText().Should().Be("+4");
        over.Single(".visually-hidden").InnerText().Should().Be("+4 above the average");
        var under = people.Row("p3").Single(".fair-chip--under");
        under.Single("span[aria-hidden=\"true\"]").InnerText().Should().Be("▼");
        under.Single("span[dir=\"ltr\"]").InnerText().Should().Be($"{Minus}2");
        under.Single(".visually-hidden").InnerText().Should().Be($"{Minus}2 below the average");

        var desks = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks));
        desks.Row("d1").Single(".fair-chip--over .visually-hidden").InnerText().Should().Be("+7 above its fair share", "a group row is compared with its fair share, not an average");
    }

    [Fact]
    public async Task Chip_IsAbsentOnAnUnflaggedRow()
    {
        var page = await Render(Shifts(K.ShiftsPeople()));

        page.Row("p2").Select(".fair-chip").Should().BeEmpty();
        page.Row("p2").Single("td[data-fair-col=\"total\"]").InnerText().Should().NotContain("▲").And.NotContain("▼");
    }

    [Fact]
    public async Task TotalHeader_IsSortedDescendingToStartWith_AndEveryOtherHeaderIsNone()
    {
        var page = await Render(Shifts(K.ShiftsPeople()));

        page.Root.Single("th[data-fair-col=\"total\"]").Attr("aria-sort").Should().Be("descending");
        var others = page.Root.Select("thead th[data-fair-col]").Where(t => t.Attr("data-fair-col") != "total").ToList();
        others.Should().OnlyContain(t => t.Attr("aria-sort") == "none");
        page.Root.Single("th[data-fair-col=\"total\"] button.fair-sort").Attr("data-sort-key").Should().Be("total");
        page.Root.Single("th[data-fair-col=\"name\"] button.fair-sort").Attr("data-sort-key").Should().Be("name");
        decimal.Parse(page.Row("p1").Attr("data-sort-total")!, CultureInfo.InvariantCulture).Should().Be(10m, "a sort key is the raw invariant number, never the displayed text");
        decimal.Parse(page.Row("p1").Attr("data-sort-diff")!, CultureInfo.InvariantCulture).Should().Be(4m);
        page.Row("p1").Attr("data-sort-name").Should().Be("Dana");
    }

    // ---- expand, drill, lock -------------------------------------------------------------------------------------------

    [Fact]
    public async Task ExpandButton_CarriesAriaExpandedAndControls_AndOnlyRowsWithDetailsHaveOne()
    {
        var shifts = await Render(Shifts(K.ShiftsPeople()));
        var button = shifts.Row("p1").Single("button.fair-expand");
        button.Attr("type").Should().Be("button");
        button.Attr("aria-expanded").Should().Be("false");
        button.Attr("aria-controls").Should().Be("fair-detail-shifts-people-p1");
        button.InnerText().Should().Contain("Dana");
        var detail = shifts.Row("p1").Single("tr[id=\"fair-detail-shifts-people-p1\"]");
        detail.HasClass("fair-detail").Should().BeTrue();
        detail.Has("hidden").Should().BeTrue();
        detail.InnerText().Should().Contain("Shift types").And.Contain("Morning shift").And.Contain("Night shift");

        var chores = await Render(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()));
        chores.Root.Select("button.fair-expand").Should().BeEmpty("chores rows have no breakdown to expand");
        chores.Root.Select("tr.fair-detail").Should().BeEmpty();
    }

    [Fact]
    public async Task ADrillableGroupRow_OnTheFullPage_IsARowLinkAndARealAnchorToTheSameUrl()
    {
        var view = Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks);
        var page = await Render(view);

        var row = page.Row("d1").Single("tr.drillable");
        var href = row.Attr("data-drill-href");
        href.Should().Be(K.UrlsFor(view, false).Drill(view.Tables[0].Rows[0]));
        href.Should().StartWith("/Admin/Analytics?").And.Contain("rows=people").And.Contain("desk=1");
        row.Attr("tabindex").Should().Be("0");
        var anchor = row.Single("th a");
        anchor.Attr("href").Should().Be(href);
        anchor.Has("data-justice-fragment-link").Should().BeFalse("the full page follows the link itself");
    }

    [Fact]
    public async Task ADrillableGroupRow_InTheDrawer_IsAFragmentLinkAndTheRowIsNotDrillable()
    {
        var view = Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks);
        var page = await Render(view, drawer: true);

        page.Root.Select(".drillable").Should().BeEmpty("only justice-panel.js handles a drawer link");
        page.Root.Select("[data-drill-href]").Should().BeEmpty();
        var anchor = page.Row("d1").Single("a[data-justice-fragment-link]");
        anchor.Attr("href").Should().StartWith("/Admin/Analytics?handler=Fragment&host=shifts").And.Contain("desk=1");
    }

    [Fact]
    public async Task ChoresGroupRows_HaveNoExpandButton_AndShiftsDeskRowsHaveOneInTheTotalCell()
    {
        var chores = await Render(K.ViewOf(FairnessTab.Chores, K.ChoresGroups()));
        chores.Root.Select("button.fair-expand").Should().BeEmpty();
        chores.Row("d1").Single("tr.drillable").Attr("data-drill-href").Should().StartWith("/Admin/Analytics?").And.Contain("tab=chores");

        var shifts = await Render(Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks));
        var s = shifts.Row("d1");
        s.Select("td[data-fair-col=\"total\"] button.fair-expand").Should().HaveCount(1);
        s.Select("th button.fair-expand").Should().BeEmpty("the name cell holds the drill link, so the expand button lives in the Total cell");
        s.Single("th a").Should().NotBeNull();
    }

    [Fact]
    public async Task ALockedRow_HasNoHrefNoTabindexAndALockWithHiddenText_ButItsNumbersAreStillPrinted()
    {
        var table = K.ShiftsDesks(FairnessBasis.BySize);
        var locked = table with { Rows = [table.Rows[0], table.Rows[1] with { IsLocked = true, IsDrillable = false }, table.Rows[2]] };
        var page = await Render(Shifts(locked, rows: FairnessRowsMode.Desks));

        var row = page.Row("d2");
        row.Single("tr.fair-row").HasClass("fair-row--locked").Should().BeTrue();
        row.Select("a").Should().BeEmpty();
        row.Select("[data-drill-href]").Should().BeEmpty();
        row.Select("[tabindex]").Should().BeEmpty();
        row.Select(".drillable").Should().BeEmpty();
        row.Single(".fair-lock").Attr("aria-hidden").Should().Be("true");
        row.Single(".fair-lock").InnerText().Should().Be("\U0001F512");
        row.Single("th .visually-hidden").InnerText().Should().Be("Locked row — user-level breakdown unavailable");
        C(page, "d2", "total").Should().Be("73 = 60 + 13");
        C(page, "d2", "expected").Should().Be("80.0");
    }

    // ---- shell attributes, classes, names --------------------------------------------------------------------------------

    [Fact]
    public async Task TheFragmentRoot_CarriesTheTabTheDatesAndTheJobType()
    {
        var query = K.QueryFor(FairnessTab.Shifts) with { JobTypeId = 7 };
        var view = new FairnessView(query, new FairnessName(null, "Scope", null), [K.ShiftsPeople()], [], [], false);
        var page = await K.RenderTabsAsync(_renderer, K.TabsModel(view, forDrawer: true));

        var root = page.Root.Children.First(c => !c.IsText);
        root.Has("data-justice-fragment-root").Should().BeTrue();
        root.Attr("data-fair-tab").Should().Be("shifts");
        root.Attr("data-fair-from").Should().Be("2026-12-01");
        root.Attr("data-fair-to").Should().Be("2026-12-31");
        root.Attr("data-fair-jt").Should().Be("7");

        var tech = new FairnessView(query with { JobTypeId = null }, view.ScopeName, [K.ShiftsPeople()], [], [], IsTech: true);
        var techRoot = (await K.RenderTabsAsync(_renderer, K.TabsModel(tech, forDrawer: true))).Root.Children.First(c => !c.IsText);
        techRoot.Attr("data-fair-jt").Should().Be("", "Tech has no job-type cut: the attribute is there but empty");

        var chores = await K.RenderTabsAsync(_renderer, K.TabsModel(K.ViewOf(FairnessTab.Chores, K.ChoresPeople()), forDrawer: true));
        var choresRoot = chores.Root.Children.First(c => !c.IsText);
        choresRoot.Attr("data-fair-tab").Should().Be("chores");
        choresRoot.Has("data-fair-jt").Should().BeFalse("the job type is a Shifts attribute");
    }

    [Fact]
    public async Task BreakdownColumns_CarryTheBreakdownClass_OnTheHeaderAndEveryRowCell()
    {
        var page = await Render(Shifts(K.ShiftsPeople()));

        var headers = page.Root.Select("thead th.fair-col--breakdown");
        headers.Select(h => h.Attr("data-fair-col")).Should().Equal("b-morning", "b-afternoon", "b-middle", "b-night", "b-other");
        page.Row("p1").Select("td.fair-col--breakdown").Should().HaveCount(5);
        page.Root.Select("th[data-fair-col=\"total\"]").Single().HasClass("fair-col--breakdown").Should().BeFalse();
    }

    [Fact]
    public async Task HebrewNames_AreInsideBdi_ToKeepTheirOrderNextToTheNumbers()
    {
        var page = await Render(Shifts(K.ShiftsPeople(danaName: "דנה כהן")), culture: K.He());

        page.Row("p1").Single("th bdi").InnerText().Should().Be("דנה כהן");
        page.Root.Select("th[scope=\"row\"] bdi").Should().HaveCount(4, "every name is isolated, Hebrew or not");
        page.Root.Select(".fair-summary bdi").Select(b => b.InnerText()).Should().Contain("דנה כהן", "the sentence names the over-outlier inside bdi as well");
    }

    // ---- bidi (he-IL) --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Bidi_UnderTheHebrewUi_EveryNumberSitsInsideItsOwnLtrElement()
    {
        var he = K.He();
        var desks = Shifts(K.ShiftsDesks(FairnessBasis.BySize), rows: FairnessRowsMode.Desks);
        var full = await Render(desks, culture: he);
        var drawer = await Render(desks, drawer: true, culture: he);
        var people = await Render(Shifts(K.ShiftsPeople()), culture: he);

        static bool InsideLtr(MarkupNode root, string text) => root.Select("[dir=\"ltr\"]").Any(e => e.InnerText().Contains(text, StringComparison.Ordinal));

        InsideLtr(full.Root, "35 = 30 + 5").Should().BeTrue();
        InsideLtr(full.Root, "5.0").Should().BeTrue();
        InsideLtr(full.Root, "28.0").Should().BeTrue();
        InsideLtr(full.Root, "+7.0").Should().BeTrue();
        InsideLtr(drawer.Root, "(+25%)").Should().BeTrue("the parentheses travel with the percent so the RTL line cannot flip them");
        InsideLtr(people.Root, "+4").Should().BeTrue();
        InsideLtr(people.Root, $"{Minus}2").Should().BeTrue();
        full.Row("d1").Single("th").Attr("dir").Should().NotBe("ltr", "the name stays in the page direction");
    }

    // ---- the compact-completeness rule ---------------------------------------------------------------------------------

    private static (FairnessView View, FairnessTable Table) Case(string name, bool compare) => name switch
    {
        "ShiftsPeople" => Pair(FairnessTab.Shifts, K.ShiftsPeople(compare), compare),
        "ShiftsDesks" => Pair(FairnessTab.Shifts, K.ShiftsDesks(FairnessBasis.BySize, compare), compare, rows: FairnessRowsMode.Desks),
        "ChoresPeople" => Pair(FairnessTab.Chores, K.ChoresPeople(compare), compare),
        "ChoresGroups" => Pair(FairnessTab.Chores, K.ChoresGroups(compare), compare),
        "OnCallPeople" => Pair(FairnessTab.OnCall, K.OnCallPeople(compare), compare),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };

    private static (FairnessView, FairnessTable) Pair(FairnessTab tab, FairnessTable table, bool compare, FairnessRowsMode rows = FairnessRowsMode.People)
        => (K.ViewOf(tab, table, compare, rows: rows), table);

    [Theory]
    [InlineData("ShiftsPeople", false)]
    [InlineData("ShiftsPeople", true)]
    [InlineData("ShiftsDesks", false)]
    [InlineData("ShiftsDesks", true)]
    [InlineData("ChoresPeople", false)]
    [InlineData("ChoresPeople", true)]
    [InlineData("ChoresGroups", false)]
    [InlineData("ChoresGroups", true)]
    [InlineData("OnCallPeople", false)]
    [InlineData("OnCallPeople", true)]
    public async Task Compact_CarriesEveryFullPageNumber(string tableName, bool compare)
    {
        var (view, table) = Case(tableName, compare);
        var full = await K.RenderTableAsync(_renderer, view, table, forDrawer: false);
        var compact = await K.RenderTableAsync(_renderer, view, table, forDrawer: true);

        var rows = full.Root.Select("[data-fair-row]");
        rows.Should().NotBeEmpty();
        foreach (var row in rows)
        {
            var domId = row.Attr("data-fair-row")!;
            var text = compact.Row(domId).InnerText();
            var compactTokens = NumberTokens(text);
            foreach (var cell in row.Select("td[data-fair-col]"))
            {
                var col = cell.Attr("data-fair-col")!;
                var value = (cell.First(".fair-num") ?? cell).InnerText();
                if (value is "" or "—") continue;

                // token level: "5.0" is not found inside "15.0", "+7" not inside "+70"; a value with no number in it (a word) falls back to its text
                var tokens = NumberTokens(value);
                if (tokens.Count == 0)
                {
                    text.Should().Contain(value, "the {0} figure of row {1} on the {2} table must reach the drawer (compare: {3})", col, domId, tableName, compare);
                    continue;
                }
                foreach (var token in tokens)
                    compactTokens.Should().Contain(token, "the {0} figure '{1}' of row {2} on the {3} table must reach the drawer as its own number (compare: {4})", col, value, domId, tableName, compare);
            }
        }
    }

    /// <summary>
    /// The numbers of a text as whole tokens: an optional sign (+, - or the minus sign U+2212) and digits with one decimal part, then an optional %.
    /// A trailing hours unit (h) is not part of the number (the drawer prints "0.0h" where the full page's column header says hours).
    /// </summary>
    private static List<string> NumberTokens(string text)
        => Regex.Matches(text, @"(?<![\d.,])[+\u2212-]?\d+(?:[.,]\d+)?%?").Select(m => m.Value).ToList();
}
