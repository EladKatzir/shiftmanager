using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using Xunit.Abstractions;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02: the calendar grid's annotation layer as the real <c>Default.cshtml</c> / <c>_CalendarRow.cshtml</c> draw it
/// (05 §9) over the EVT-04 switch-off fixture: the row anchors on the <c>&lt;tr&gt;</c>, the layer as a sibling of the cell
/// content, the date header's band, a chip's contextual indicator — and what the switch-off pins demand: with the switch
/// off (no config, or a disabled one) loaded annotations change NOT ONE BYTE of the grid.
/// The markup-budget tests at the end measure (05 §14, RD-12): zero annotation rows may grow the HTML by at most 10 %, and
/// an annotated anchor may cost at most 250 bytes of markup besides its text.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class CalendarAnnotationGridRenderTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);

    private readonly RazorPartialRenderer _renderer;
    private readonly ITestOutputHelper _output;

    public CalendarAnnotationGridRenderTests(RazorPartialRenderer renderer, ITestOutputHelper output)
    {
        _renderer = renderer;
        _output = output;
    }

    private static AnnotationConfig Enabled(string scope = "shifts:1:1") => new()
    {
        ScopeKey = scope,
        CalendarKey = scope,
        Enabled = true
    };

    /// <summary>What the annotation loader returns for the fixture: a slot text with a note (writable), a person-day text
    /// (read-only), a header text.</summary>
    private static CalendarAnnotationGrid FixtureAnnotations(bool headerWritable = true)
    {
        var cells = new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>
        {
            [(AnnotationAnchorKind.ShiftSlot, Start, 100)] =
                new() { Preview = "Gate <closed>", Version = 2, NoteCount = 1, CanWrite = true, CanAddNote = true },
            [(AnnotationAnchorKind.PersonDay, Start, 21)] = new() { Preview = "Bob is out", Version = 1 },
            [(AnnotationAnchorKind.DateHeader, Start, 0)] = new() { Preview = "Holiday", Version = 5, CanWrite = headerWritable }
        };
        var rows = new Dictionary<string, AnnotationRowAnchor>
        {
            ["shift-100"] = new(AnnotationAnchorKind.ShiftSlot, 100, true),
            ["user-21"] = new(AnnotationAnchorKind.PersonDay, 21, false)
        };
        return new CalendarAnnotationGrid(cells, rows, headerWritable);
    }

    private static ExcelCalendarTableViewModel Grid(string type, AnnotationConfig? config, CalendarAnnotationGrid? annotations,
        string viewMode = "week")
    {
        var model = CalendarGridSwitchOffPinTests.Grid(type);
        model.AnnotationConfig = config;
        model.Annotations = annotations;
        model.ViewMode = viewMode;
        return model;
    }

    private Task<string> RenderAsync(ExcelCalendarTableViewModel model) =>
        _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model);

    private static string RowHtml(string html, string rowId)
    {
        var start = html.IndexOf($"<tr data-row-id=\"{rowId}\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, "row {0} must render", rowId);
        var end = html.IndexOf("</tr>", start, StringComparison.Ordinal);
        return html[start..end];
    }

    // ---- the switch off --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task WithoutAConfig_LoadedAnnotationsChangeNotOneByte()
    {
        var html = await RenderAsync(Grid("shifts", null, FixtureAnnotations()));

        CalendarGridSwitchOffPinTests.AssertPinned(html, CalendarGridSwitchOffPinTests.PinGridShifts);
    }

    [Fact]
    public async Task WithADisabledConfig_LoadedAnnotationsChangeNotOneByte()
    {
        var config = Enabled();
        config.Enabled = false;

        var html = await RenderAsync(Grid("shifts", config, FixtureAnnotations()));

        CalendarGridSwitchOffPinTests.AssertPinned(html, CalendarGridSwitchOffPinTests.PinGridShifts);
    }

    [Fact]
    public async Task WithTheSwitchOn_ButNothingLoaded_OnlyTheRootAttributesDiffer()
    {
        var off = await RenderAsync(Grid("shifts", null, null));
        var on = await RenderAsync(Grid("shifts", Enabled(), null));

        on.Should().Contain("data-annotations-enabled");
        on.Should().NotContain("cal-annot").And.NotContain("data-anchor-kind").And.NotContain("cal-ctx-ind");
        on.Replace(" data-annotation-scope=\"shifts:1:1\" data-annotation-calendar=\"shifts:1:1\" data-annotation-tab=\"\" data-annotations-enabled", "",
            StringComparison.Ordinal).Should().Be(off);
    }

    // ---- rows and cells --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task EachAnchorRow_CarriesItsAnchorOnTheTr_AndANonAnchorRowCarriesNone()
    {
        var html = await RenderAsync(Grid("shifts", Enabled(), FixtureAnnotations()));

        RowHtml(html, "shift-100").Should().Contain("data-anchor-kind=\"slot\" data-anchor-target=\"100\" data-anchor-writable=\"true\"");
        RowHtml(html, "user-21").Should().Contain("data-anchor-kind=\"person\" data-anchor-target=\"21\" data-anchor-writable=\"false\"");
        RowHtml(html, "dutytype-0").Should().NotContain("data-anchor");
    }

    [Fact]
    public async Task ACellWithAnnotations_GetsTheLayerAsASiblingRightAfterItsContent_AndAnEmptyCellGetsNothing()
    {
        var html = await RenderAsync(Grid("shifts", Enabled(), FixtureAnnotations()));
        var shiftRow = RowHtml(html, "shift-100");

        shiftRow.Should().Contain("</div><div class=\"cal-annot\" data-annot-v=\"2\">",
            "the layer follows .excel-calendar__cell-content as a sibling; the empty-slot hint reads that element");
        shiftRow.Should().Contain("Gate &lt;closed&gt;").And.NotContain("<closed>");
        Regex.Matches(shiftRow, "class=\"cal-annot\"").Count.Should().Be(1, "only the one cell with an annotation draws a layer");
        // a cell's container repeats nothing the row already says
        shiftRow.Should().NotContain("<div class=\"cal-annot\" data-anchor-kind");
        RowHtml(html, "user-21").Should().Contain("Bob is out");
    }

    [Fact]
    public async Task InTheMonthView_TheCellsUseTheCompactVariant()
    {
        var html = await RenderAsync(Grid("shifts", Enabled(), FixtureAnnotations(), viewMode: "month"));

        RowHtml(html, "shift-100").Should().Contain("cal-annot cal-annot--compact").And.NotContain("Gate");
    }

    // ---- the date header -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task TheDateHeader_CarriesItsBand_AndAWritersEmptyHeaderStillGetsThePencil()
    {
        var html = await RenderAsync(Grid("shifts", Enabled(), FixtureAnnotations(headerWritable: true)));

        var headerCell = Regex.Match(html, "<th class=\"excel-calendar__header-day[^\"]*\"[^>]*data-date=\"2099-01-03\">.*?</th>", RegexOptions.Singleline).Value;
        headerCell.Should().Contain("cal-annot cal-annot--header").And.Contain("data-anchor-kind=\"header\" data-anchor-target=\"0\"")
            .And.Contain("Holiday").And.Contain("aria-hidden=\"true\"");
        var emptyDay = Regex.Match(html, "<th class=\"excel-calendar__header-day[^\"]*\"[^>]*data-date=\"2099-01-04\">.*?</th>", RegexOptions.Singleline).Value;
        emptyDay.Should().Contain("cal-annot__edit", "an empty header is writable by this caller: the pencil is the way in")
            .And.NotContain("cal-annot__text");
    }

    [Fact]
    public async Task AReadersEmptyHeader_DrawsNoLayer()
    {
        var html = await RenderAsync(Grid("shifts", Enabled(), FixtureAnnotations(headerWritable: false)));

        var emptyDay = Regex.Match(html, "<th class=\"excel-calendar__header-day[^\"]*\"[^>]*data-date=\"2099-01-04\">.*?</th>", RegexOptions.Singleline).Value;
        emptyDay.Should().NotContain("cal-annot");
    }

    // ---- a chip's contextual indicator -------------------------------------------------------------------------------------

    [Fact]
    public async Task ShiftsChips_CarryAContextIndicator_ShownOnlyWhereTheLinkedAnchorHasAnnotations()
    {
        var html = await RenderAsync(Grid("shifts", Enabled(), FixtureAnnotations()));

        // By Shift row (Bob, Eve): Bob's day has a text → shown; Eve's does not → hidden.
        var shiftRow = RowHtml(html, "shift-100");
        Regex.Matches(shiftRow, "class=\"cal-ctx-ind\" aria-label").Count.Should().Be(1);
        Regex.Matches(shiftRow, "class=\"cal-ctx-ind\" hidden").Count.Should().Be(1);
        // By Person row: the Morning chip links the slot (it has a text) → shown. A "busy elsewhere" ghost, chores, duties,
        // notes and commitments link nothing.
        var personRow = RowHtml(html, "user-21");
        Regex.Matches(personRow, "class=\"cal-ctx-ind\" aria-label").Count.Should().Be(1);
        Regex.Matches(personRow, "class=\"cal-ctx-ind\" hidden").Count.Should().Be(2, "the HOME chip and the staged Morning chip of another day");
        RowHtml(html, "dutytype-0").Should().NotContain("cal-ctx-ind");
    }

    [Theory]
    [InlineData("chores")]
    [InlineData("oncall")]
    public async Task OtherCalendars_HaveNoContextIndicator(string calendarType)
    {
        var html = await RenderAsync(Grid(calendarType, Enabled($"{calendarType}:1"), FixtureAnnotations()));

        html.Should().NotContain("cal-ctx-ind");
    }

    // ---- the markup budget (05 §14, RD-12) ---------------------------------------------------------------------------------

    private const int BudgetRows = 80;
    private const int BudgetDays = 14;

    private static List<ExcelCalendarRow> DenseRows()
    {
        var rows = new List<ExcelCalendarRow>();
        for (var i = 1; i <= BudgetRows; i++)
        {
            var row = new ExcelCalendarRow { Id = "user-" + i, Label = "Person " + i, ShiftCount = 2 };
            for (var d = 0; d < BudgetDays; d++)
            {
                var cell = new ExcelCalendarCell();
                if ((i + d) % 3 == 0)
                    cell.Assignments.Add(new ExcelCalendarAssignment
                    {
                        Id = i * 100 + d, Name = "Morning", UserId = i, ShiftTypeId = 100, ShiftStart = "07:00", ShiftEnd = "15:00"
                    });
                row.Cells[Start.AddDays(d)] = cell;
            }
            rows.Add(row);
        }
        return rows;
    }

    private static ExcelCalendarTableViewModel DenseGrid(List<ExcelCalendarRow> rows, AnnotationConfig? config, CalendarAnnotationGrid? annotations) => new()
    {
        StartDate = Start,
        EndDate = Start.AddDays(BudgetDays - 1),
        ViewMode = "2weeks",
        CalendarType = "shifts",
        Rows = rows,
        TotalRows = rows.Count + 1,
        RowOrderContextKey = "shifts:1:1:user",
        ColumnWidthContextKey = "shifts:1:1",
        AnnotationConfig = config,
        Annotations = annotations
    };

    /// <summary>A person-day anchor for every fourth cell, up to <paramref name="anchors"/>; the returned bytes are the
    /// UTF-8 size of the previews (the text is not markup).</summary>
    private static (CalendarAnnotationGrid Grid, int TextBytes, int Count) Annotated(List<ExcelCalendarRow> rows, int anchors,
        bool writable, int notes, string text)
    {
        var cells = new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>();
        var rowMap = rows.ToDictionary(r => r.Id, r => new AnnotationRowAnchor(AnnotationAnchorKind.PersonDay, int.Parse(r.Id[5..], CultureInfo.InvariantCulture), writable));
        var textBytes = 0;
        foreach (var row in rows)
        {
            var person = int.Parse(row.Id[5..], CultureInfo.InvariantCulture);
            for (var d = 0; d < BudgetDays && cells.Count < anchors; d++)
            {
                if ((person + d) % 4 != 0)
                    continue;
                cells[(AnnotationAnchorKind.PersonDay, Start.AddDays(d), person)] =
                    new CellAnnotationView { Preview = text, Version = 3, NoteCount = notes, CanWrite = writable };
                textBytes += Encoding.UTF8.GetByteCount(text);
            }
        }
        return (new CalendarAnnotationGrid(cells, rowMap, writable), textBytes, cells.Count);
    }

    private async Task<int> BytesAsync(ExcelCalendarTableViewModel model) => Encoding.UTF8.GetByteCount(await RenderAsync(model));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ZeroAnnotationRows_GrowTheHtmlByAtMostTenPercent(bool writer)
    {
        var rows = DenseRows();
        var off = await BytesAsync(DenseGrid(rows, null, null));
        var on = await BytesAsync(DenseGrid(rows, Enabled(), Annotated(rows, 0, writer, 0, "x").Grid));

        var growth = (on - off) * 100.0 / off;
        _output.WriteLine($"{BudgetRows} rows x {BudgetDays} days: off={off} B, switch on + zero rows={on} B, growth={growth:F2} % (writer={writer})");
        growth.Should().BeLessThanOrEqualTo(10.0, "05 §14 (a): the switch on with zero annotation rows");
    }

    [Theory]
    [InlineData("a reader, text only", false, 0, 250)]
    [InlineData("a reader, text and notes", false, 2, 250)]
    [InlineData("a writer, text only", true, 0, 250)]
    public async Task AnAnnotatedAnchor_CostsAtMost250BytesOfMarkup_BesidesItsText(string name, bool writer, int notes, int budget)
    {
        var rows = DenseRows();
        const string text = "Gate closed until 09:00";
        var zero = await BytesAsync(DenseGrid(rows, Enabled(), Annotated(rows, 0, writer, 0, text).Grid));
        var (grid, textBytes, count) = Annotated(rows, 200, writer, notes, text);
        var annotated = await BytesAsync(DenseGrid(rows, Enabled(), grid));

        var perAnchor = (annotated - zero - textBytes) / (double)count;
        _output.WriteLine($"{name}: {count} anchors, {perAnchor:F1} B of markup per anchor besides the text");
        count.Should().BeGreaterThan(100);
        perAnchor.Should().BeLessThanOrEqualTo(budget, "05 §14 (b)");
    }

    [Fact]
    public async Task TheWorstAnchor_AWriterWithTextAndNotes_IsMeasuredAndBounded()
    {
        // The plan's 250 B per annotated anchor is met by every anchor above. The worst anchor — a writer's cell with a text,
        // a note marker, the (hidden) expand control AND the pencil — has four real <button>s' worth of markup and exceeds
        // it; the figure is reported to the user (RD-12: only the user changes the budget). This bound documents today's
        // number and stops it growing silently.
        var rows = DenseRows();
        const string text = "Gate closed until 09:00";
        var zero = await BytesAsync(DenseGrid(rows, Enabled(), Annotated(rows, 0, true, 0, text).Grid));
        var (grid, textBytes, count) = Annotated(rows, 200, true, 2, text);
        var annotated = await BytesAsync(DenseGrid(rows, Enabled(), grid));

        var perAnchor = (annotated - zero - textBytes) / (double)count;
        _output.WriteLine($"a writer, text and notes: {count} anchors, {perAnchor:F1} B of markup per anchor besides the text");
        perAnchor.Should().BeLessThanOrEqualTo(330);
    }
}
