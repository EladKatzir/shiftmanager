using System.Globalization;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using ShiftManager.Pages.Api.Calendar.Annotations;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages.Annotations;

/// <summary>
/// UI-02 fix round 1, review I-4. A cleared Free Text keeps its row and its version on purpose (an editor needs a base
/// version: <c>ServerFreeText</c>), but the range read dropped the row, so <c>GET CellFragment</c> answered
/// <c>version: 0</c> for a cleared cell and the grid wrote no <c>data-annot-v</c> for it. The patcher drops fragments older
/// than the element's <c>data-annot-v</c> (05 §10), so a live clear (0 &lt; N) was dropped on every other viewer, and an
/// editor taking its base from the grid sent 0 against a stored N (409). Fixed: the viewed level's stored version reaches
/// the fragment and the grid, with NO preview markup for the empty text, and the Range endpoint's wire (W2: cleared text is
/// left out) does not change.
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ClearedFreeTextVersionTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;

    private readonly RazorPartialRenderer _host;
    private IServiceScope _scope = null!;
    private ICellAnnotationHtmlRenderer _fragmentRenderer = null!;
    private H _h = null!;

    public ClearedFreeTextVersionTests(RazorPartialRenderer host)
    {
        _host = host;
        English();
    }

    private static void English() => CultureInfo.CurrentUICulture = RazorPartialRenderer.DefaultCulture;

    public async Task InitializeAsync()
    {
        _scope = _host.Services.CreateScope();
        _fragmentRenderer = _scope.ServiceProvider.GetRequiredService<ICellAnnotationHtmlRenderer>();
        _h = await H.CreateAsync();
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        _scope.Dispose();
        return Task.CompletedTask;
    }

    private static CellAnchor Slot(CalendarRef? cal = null, int type = W.AlhutMorning) => H.Slot(cal ?? H.ShiftsM1, type);

    private Task<IActionResult> FragmentAsync(int userId, CellAnchor anchor)
    {
        English();
        return _h.GetAsync(userId, H.CellQuery(anchor), s => new CellFragmentModel(s, _fragmentRenderer, DraftAnnotationTestKit.Staging(s)),
            p => p.OnGetAsync());
    }

    private Task<IActionResult> CellAsync(int userId, CellAnchor anchor) =>
        _h.GetAsync(userId, H.CellQuery(anchor), s => new CellModel(s, DraftAnnotationTestKit.Staging(s)), p => p.OnGetAsync());

    private Task<IActionResult> RangeAsync(int userId, CalendarRef calendar) =>
        _h.GetAsync(userId, $"?scope={Uri.EscapeDataString(calendar.ScopeKey)}&from={D:yyyy-MM-dd}&to={D.AddDays(6):yyyy-MM-dd}",
            s => new RangeModel(s), p => p.OnGetAsync());

    /// <summary>save "first" (version 1), then clear it (version 2).</summary>
    private async Task<int> SaveThenClearAsync(CellAnchor anchor, int editor)
    {
        await _h.SaveFreeTextAsync(anchor, "first", 0, editor);
        return await _h.SaveFreeTextAsync(anchor, "", 1, editor);
    }

    private async Task<CalendarAnnotationGrid> BuildGridAsync(int userId, CalendarRef calendar, params string[] rowIds)
    {
        using var caller = _h.World.As(userId);
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, calendar.TabId)!;
        config.Enabled = true;
        var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
            new CalendarAnnotationService(caller.Db, new W.FixedTime(D)), new W.FixedTime(D));
        var grid = await builder.BuildAsync(config, userId, D, D.AddDays(6), rowIds);
        grid.Should().NotBeNull();
        return grid!;
    }

    private Task<string> RenderRowAsync(CalendarAnnotationGrid grid, CalendarRef calendar, string rowId)
    {
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, calendar.TabId)!;
        config.Enabled = true;
        var model = new ExcelCalendarTableViewModel
        {
            StartDate = D,
            EndDate = D.AddDays(6),
            ViewMode = "week",
            CalendarType = "shifts",
            Rows = { new ExcelCalendarRow { Id = rowId, Label = "Morning" } },
            TotalRows = 2,
            AnnotationConfig = config,
            Annotations = grid
        };
        return _host.RenderAsync(ShiftManager.Tests.UnitTests.ViewComponents.CalendarGridSwitchOffPinTests.GridView, model);
    }

    private static string RowHtml(string html, string rowId)
    {
        var start = html.IndexOf($"<tr data-row-id=\"{rowId}\"", StringComparison.Ordinal);
        start.Should().BeGreaterThan(-1);
        return html[start..html.IndexOf("</tr>", start, StringComparison.Ordinal)];
    }

    // ---- GET CellFragment ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(W.PMoleculeAdmin)]
    [InlineData(W.PEmployee)]
    public async Task AfterSaveThenClear_TheFragmentAnswersTheStoredVersion_AndNoPreview(int viewer)
    {
        var slot = Slot();
        var cleared = await SaveThenClearAsync(slot, W.PMoleculeAdmin);
        cleared.Should().Be(2);

        var json = H.JsonOf(await FragmentAsync(viewer, slot));

        json.GetProperty("version").GetInt32().Should().Be(2, "the cleared row keeps its version, so a live clear is newer than data-annot-v=1");
        // UI-02-FX F3 (controller ruling): the grid draws NO container for a cleared-only cell (R116: nothing to show, no per-cell
        // pencil), so the fragment answers an empty html and still the stored version above. It used to answer a pencil-only
        // container with data-annot-v="2" (CellFragmentGridParityTests holds grid == fragment for every case).
        var html = json.GetProperty("html").GetString()!;
        html.Should().BeEmpty("a cleared-only cell has no layer in the grid, so none in the fragment");
    }

    [Fact]
    public async Task TheFragmentAndGetCell_ReportTheSameVersion_ForTheSameClearedCell()
    {
        var slot = Slot();
        await SaveThenClearAsync(slot, W.PMoleculeAdmin);

        var fragment = H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, slot)).GetProperty("version").GetInt32();
        var cell = H.JsonOf(await CellAsync(W.PMoleculeAdmin, slot)).GetProperty("freeText").GetProperty("version").GetInt32();

        fragment.Should().Be(cell).And.Be(2);
    }

    [Fact]
    public async Task AfterAClearAndAFurtherSave_TheFragmentFollowsTheVersion()
    {
        var slot = Slot();
        await SaveThenClearAsync(slot, W.PMoleculeAdmin);
        await _h.SaveFreeTextAsync(slot, "again", 2, W.PMoleculeAdmin);

        var json = H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, slot));

        json.GetProperty("version").GetInt32().Should().Be(3);
        json.GetProperty("html").GetString().Should().Contain("again");
    }

    // ---- the grid -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task AGridCellThatStillHasAContainer_CarriesTheClearedVersion_WithoutAPreview()
    {
        var slot = Slot();
        await SaveThenClearAsync(slot, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(slot, "bring keys", W.PEmployee);
        var grid = await BuildGridAsync(W.PMoleculeAdmin, H.ShiftsM1, $"shift-{W.AlhutMorning}");

        var view = grid.Cell(AnnotationAnchorKind.ShiftSlot, D, W.AlhutMorning);
        view.Should().NotBeNull();
        (view!.Preview, view.NoteCount, view.Version).Should().Be(((string?)null, 1, 2));

        var row = RowHtml(await RenderRowAsync(grid, H.ShiftsM1, $"shift-{W.AlhutMorning}"), $"shift-{W.AlhutMorning}");
        row.Should().Contain("data-annot-v=\"2\"").And.Contain("cal-notes-marker");
        row.Should().NotContain("cal-annot__text", "no preview markup for an empty text");
    }

    [Fact]
    public async Task AClearedOnlyCell_DrawsNothingInTheGrid_AndStaysOutOfTheRangeEndpoint()
    {
        var slot = Slot();
        await SaveThenClearAsync(slot, W.PMoleculeAdmin);
        var grid = await BuildGridAsync(W.PMoleculeAdmin, H.ShiftsM1, $"shift-{W.AlhutMorning}");

        grid.Cells.Should().BeEmpty("a cell with nothing to draw has no layer, cleared or never written");
        RowHtml(await RenderRowAsync(grid, H.ShiftsM1, $"shift-{W.AlhutMorning}"), $"shift-{W.AlhutMorning}")
            .Should().NotContain("class=\"cal-annot");
        H.JsonOf(await RangeAsync(W.PEmployee, H.ShiftsM1)).GetProperty("cells").GetArrayLength().Should().Be(0, "W2: cleared text is left out");
    }

    [Fact]
    public async Task TheRangeEndpointWire_IsUnchanged_ACellWithNotesAndAClearedText_HasNoFreeText()
    {
        var slot = Slot();
        await SaveThenClearAsync(slot, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(slot, "a note", W.PEmployee);

        var cells = H.JsonOf(await RangeAsync(W.PEmployee, H.ShiftsM1)).GetProperty("cells").EnumerateArray().ToList();

        cells.Should().ContainSingle();
        cells[0].GetProperty("noteCount").GetInt32().Should().Be(1);
        cells[0].GetProperty("freeText").ValueKind.Should().Be(System.Text.Json.JsonValueKind.Null, "W2: the Range answer carries no cleared text and no version of it");
    }

    // ---- another level's cleared row is never this level's version --------------------------------------------------------

    [Fact]
    public async Task ACleared_CalendarLevelRow_IsNotTheVersionOfATabCell_NorAnInheritedLine()
    {
        var geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
        await SaveThenClearAsync(Slot(), W.PMoleculeAdmin);          // the All level, cleared (version 2)
        await _h.CreateNoteAsync(Slot(geo), "geo note", W.PEmployee); // the Geo level has a note
        var grid = await BuildGridAsync(W.PMoleculeAdmin, geo, $"shift-{W.AlhutMorning}");

        var view = grid.Cell(AnnotationAnchorKind.ShiftSlot, D, W.AlhutMorning)!;

        view.Version.Should().Be(0, "the cleared row belongs to the All level, not to Geo");
        view.Inherited.Should().BeEmpty("a cleared inherited text is nothing to show");
        H.JsonOf(await FragmentAsync(W.PMoleculeAdmin, Slot(geo))).GetProperty("version").GetInt32().Should().Be(0);
    }

    [Fact]
    public async Task ACleared_TabLevelRow_IsNotTheVersionOfTheCalendarLevelCell()
    {
        var geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
        await SaveThenClearAsync(Slot(geo), W.PMoleculeAdmin);        // a tab level, cleared
        await _h.CreateNoteAsync(Slot(), "all note", W.PEmployee);
        var grid = await BuildGridAsync(W.PMoleculeAdmin, H.ShiftsM1, $"shift-{W.AlhutMorning}");

        var view = grid.Cell(AnnotationAnchorKind.ShiftSlot, D, W.AlhutMorning)!;

        view.Version.Should().Be(0);
        view.Inherited.Should().BeEmpty();
        Regex.IsMatch(await RenderRowAsync(grid, H.ShiftsM1, $"shift-{W.AlhutMorning}"), "data-annot-v=\"[1-9]").Should().BeFalse();
    }
}
