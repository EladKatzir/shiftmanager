using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02 fix round 1, review I-2 (controller ruling R116): an EMPTY writable cell carries NO per-cell pencil markup (the
/// markup budget cannot pay for it). Instead the grid root renders ONE shared, hidden
/// <c>button.cal-annot__edit.cal-annot__edit--floating</c> — and only when the switch is on AND the grid has at least one
/// writable row anchor — which UI-03's script shows over the hovered / focused writable cell. The script decides that a
/// cell is writable from the row's <c>data-anchor-writable</c> and the cell's <c>data-date</c>. A cell that already renders
/// annotation markup keeps its own pencil; a writer's date header keeps its own too.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class SharedPencilRenderTests
{
    private static readonly DateOnly Start = new(2099, 1, 3);

    private readonly RazorPartialRenderer _renderer;

    public SharedPencilRenderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    private static AnnotationConfig Enabled() => new() { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = true };

    /// <summary>shift-100 (writable or not) with ONE annotated cell on Start; user-21 never writable.</summary>
    private static CalendarAnnotationGrid Annotations(bool rowWritable, bool headerWritable)
    {
        var cells = new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>
        {
            [(AnnotationAnchorKind.ShiftSlot, Start, 100)] =
                new() { Preview = "Gate closed", Version = 2, CanWrite = rowWritable, CanAddNote = rowWritable }
        };
        var rows = new Dictionary<string, AnnotationRowAnchor>
        {
            ["shift-100"] = new(AnnotationAnchorKind.ShiftSlot, 100, rowWritable),
            ["user-21"] = new(AnnotationAnchorKind.PersonDay, 21, false)
        };
        return new CalendarAnnotationGrid(cells, rows, headerWritable);
    }

    private Task<string> RenderAsync(AnnotationConfig? config, CalendarAnnotationGrid? annotations)
    {
        var model = CalendarGridSwitchOffPinTests.Grid("shifts");
        model.AnnotationConfig = config;
        model.Annotations = annotations;
        return _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model);
    }

    private static string RowHtml(string html, string rowId)
    {
        var start = html.IndexOf($"<tr data-row-id=\"{rowId}\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1, "row {0} must render", rowId);
        return html[start..html.IndexOf("</tr>", start, StringComparison.Ordinal)];
    }

    private static int Count(string html, string needle) => Regex.Matches(html, Regex.Escape(needle)).Count;

    // ---- the one shared pencil --------------------------------------------------------------------------------------------

    [Fact]
    public async Task AGridWithAWritableRow_RendersExactlyOneHiddenSharedPencil_WithALocalizedName()
    {
        var html = await RenderAsync(Enabled(), Annotations(rowWritable: true, headerWritable: true));

        Count(html, "cal-annot__edit--floating").Should().Be(1);
        var button = Regex.Match(html, "<button[^>]*cal-annot__edit--floating[^>]*>").Value;
        button.Should().Contain("type=\"button\"")
            .And.Contain("class=\"cal-annot__edit cal-annot__edit--floating\"")
            .And.Contain("aria-label=\"Edit free text\"", "named in the request language (Annotation_EditText)")
            .And.MatchRegex(@"\shidden(\s|>|=)", "a script shows it over the hovered cell; until then it is not rendered");
    }

    [Fact]
    public async Task TheSharedPencil_SitsAtTheGridRoot_AfterTheTable_NotInsideAnyCell()
    {
        var html = await RenderAsync(Enabled(), Annotations(rowWritable: true, headerWritable: false));

        var tableEnd = html.IndexOf("</table>", StringComparison.Ordinal);
        var pencil = html.IndexOf("cal-annot__edit--floating", StringComparison.Ordinal);
        tableEnd.Should().BeGreaterThan(-1);
        pencil.Should().BeGreaterThan(tableEnd, "one element at the root, a sibling of the table");
    }

    [Fact]
    public async Task ManyWritableRows_StillRenderOnePencil()
    {
        var annotations = new CalendarAnnotationGrid(
            new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>(),
            new Dictionary<string, AnnotationRowAnchor>
            {
                ["shift-100"] = new(AnnotationAnchorKind.ShiftSlot, 100, true),
                ["user-21"] = new(AnnotationAnchorKind.PersonDay, 21, true),
                ["dutytype-0"] = new(AnnotationAnchorKind.DutySlot, 0, true)
            },
            headerWritable: true);

        var html = await RenderAsync(Enabled(), annotations);

        Count(html, "cal-annot__edit--floating").Should().Be(1, "ONE shared control, not one per row or per cell");
        html.Should().NotContain("class=\"cal-annot\"", "no cell has anything to draw: not one per-cell layer, hence no per-cell pencil");
    }

    // ---- who gets none ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AReader_GetsNoSharedPencil()
    {
        var html = await RenderAsync(Enabled(), Annotations(rowWritable: false, headerWritable: false));

        html.Should().NotContain("cal-annot__edit--floating");
        html.Should().NotContain("cal-annot__edit", "a reader has no pencil of any kind");
    }

    [Fact]
    public async Task OnlyAWritableHeader_NeedsNoSharedPencil_TheHeaderHasItsOwn()
    {
        var html = await RenderAsync(Enabled(), Annotations(rowWritable: false, headerWritable: true));

        html.Should().NotContain("cal-annot__edit--floating", "the shared pencil is for CELLS; no row is writable");
        html.Should().Contain("cal-annot__edit", "the writer's date header keeps its own pencil");
    }

    [Fact]
    public async Task WithoutAnAnnotationsLoad_ThereIsNoSharedPencil_EvenWithTheSwitchOn()
    {
        var html = await RenderAsync(Enabled(), null);

        html.Should().NotContain("cal-annot__edit");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WithTheSwitchOff_NoSharedPencil_AndTheBytesArePinned(bool disabledConfig)
    {
        // No config, or a disabled one, with a writer's annotations loaded: exactly the base grid.
        var config = disabledConfig ? new AnnotationConfig { ScopeKey = "shifts:1:1", CalendarKey = "shifts:1:1", Enabled = false } : null;

        var html = await RenderAsync(config, Annotations(rowWritable: true, headerWritable: true));

        html.Should().NotContain("cal-annot__edit--floating");
        CalendarGridSwitchOffPinTests.AssertPinned(html, CalendarGridSwitchOffPinTests.PinGridShifts);
    }

    // ---- an empty writable cell: no markup, but the DOM says it is writable -----------------------------------------------

    [Fact]
    public async Task AnEmptyWritableCell_HasNoPencilMarkup_OfItsOwn()
    {
        var html = await RenderAsync(Enabled(), Annotations(rowWritable: true, headerWritable: false));
        var row = RowHtml(html, "shift-100");

        Regex.Matches(row, "<td class=\"excel-calendar__cell ").Count.Should().BeGreaterThanOrEqualTo(7);
        Count(row, "cal-annot__edit").Should().Be(1, "only the one cell that already renders annotation markup keeps its pencil");
        Count(row, "class=\"cal-annot\"").Should().Be(1);
    }

    [Fact]
    public async Task TheDomContract_LetsAScriptDecideThatACellIsWritable_FromItsRowAndItsDate()
    {
        var html = await RenderAsync(Enabled(), Annotations(rowWritable: true, headerWritable: true));
        var writableRow = RowHtml(html, "shift-100");
        var readOnlyRow = RowHtml(html, "user-21");

        // the row's flag is the authorizer's verdict ...
        writableRow.Should().Contain("data-anchor-kind=\"slot\" data-anchor-target=\"100\" data-anchor-writable=\"true\"");
        readOnlyRow.Should().Contain("data-anchor-kind=\"person\" data-anchor-target=\"21\" data-anchor-writable=\"false\"");
        // ... and every day cell of the row names its date
        foreach (var day in Enumerable.Range(0, 7).Select(i => Start.AddDays(i)))
            writableRow.Should().Contain($"data-date=\"{day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}\"");
        // a writable date header says so on its band
        var header = Regex.Match(html, "<th class=\"excel-calendar__header-day[^\"]*\"[^>]*data-date=\"2099-01-04\">.*?</th>", RegexOptions.Singleline).Value;
        header.Should().Contain("cal-annot--header").And.Contain("data-anchor-writable=\"true\"");
    }
}
