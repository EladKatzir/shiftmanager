using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Services.Annotations;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-01 (DEF-ROWLESS, AC 3, NT-13): a Shifts calendar without rows. Today the page draws no grid at all, so the date
/// headers — and the header annotations with them — are unreachable. With the switch on, and only for a calendar the
/// caller may view, the page still draws the grid (headers, no rows) above the "No shifts" message; with the switch off
/// the page is exactly today's empty state.
/// <para>The row-less calendar is (Molecule 4, P2Job) of the fixture once its only shift type is removed; the page runs for
/// real (<see cref="ShiftsPageKit"/>: real page model, mode configuration and grid component over real SQLite).</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ShiftsRowlessHeaderTests : IAsyncLifetime
{
    private readonly RazorPartialRenderer _renderer;
    private H _h = null!;
    private W World => _h.World;

    public ShiftsRowlessHeaderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        // Molecule 4's calendar loses its only shift type: a calendar with a molecule, a job type and no rows.
        await World.Db.ShiftTypes.Where(st => st.Id == W.P2Shift).ExecuteDeleteAsync();
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CalendarRef RowlessCalendar = CalendarRef.Shifts(W.Molecule4, W.P2Job);

    // ---- the page, for real ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_ARowlessCalendar_StillDrawsItsGrid_AndAnAssignerWritesTheHeaders()
    {
        using var page = new ShiftsPageKit(World, W.PP2Manager);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule4, W.P2Job);

        model.CalendarData.Rows.Should().BeEmpty("the calendar has no shift types");
        config!.ScopeKey.Should().Be(RowlessCalendar.ScopeKey);
        ShiftsModel.RendersRowlessGrid(model.CalendarData, config).Should().BeTrue("the header annotations must stay reachable");
        drawn.Should().BeTrue();
        model.CalendarData.AnnotationConfig!.Enabled.Should().BeTrue();
        model.CalendarData.Annotations.Should().NotBeNull("the header model is present");
        model.CalendarData.Annotations!.HeaderWritable.Should().BeTrue("the molecule's admin is an assigner of this calendar");
        model.CalendarData.Annotations.Rows.Should().BeEmpty();
        model.CalendarData.StartDate.Should().Be(W.D);
        model.CalendarData.EndDate.Should().Be(W.D.AddDays(6));
    }

    [Fact]
    public async Task SwitchOn_ARowlessCalendar_ShowsTheHeaderTextThatIsStored()
    {
        await _h.SaveFreeTextAsync(H.Header(RowlessCalendar), "No shifts this week", 0, W.PP2Manager);
        await _h.CreateNoteAsync(H.Header(RowlessCalendar), "ask the owner", W.PP2Manager);
        using var page = new ShiftsPageKit(World, W.PP2Manager);

        var (model, _, drawn) = await page.RenderAsync(W.Molecule4, W.P2Job);

        drawn.Should().BeTrue();
        var header = model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!;
        header.Preview.Should().Be("No shifts this week");
        header.NoteCount.Should().Be(1);
        header.CanWrite.Should().BeTrue();
        header.CanAddNote.Should().BeTrue();
    }

    [Fact]
    public async Task SwitchOff_ARowlessCalendar_IsTodaysEmptyState_NoGrid_NoAnnotationRead()
    {
        await _h.SaveFreeTextAsync(H.Header(RowlessCalendar), "hidden while off", 0, W.PP2Manager);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PP2Manager, switchOn: false, interceptor: counter);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule4, W.P2Job);

        model.CalendarData.Rows.Should().BeEmpty();
        config.Should().BeNull("the mode configuration does not exist while the switch is off");
        ShiftsModel.RendersRowlessGrid(model.CalendarData, config).Should().BeFalse();
        drawn.Should().BeFalse("with the switch off the page draws the empty state only, as today");
        model.CalendarData.Annotations.Should().BeNull();
        counter.AnnotationContentCommands.Should().BeEmpty();
    }

    // ---- the rule --------------------------------------------------------------------------------------------------------

    private static ExcelCalendarTableViewModel Calendar(int rows = 0) => new()
    {
        StartDate = W.D,
        EndDate = W.D.AddDays(6),
        Rows = Enumerable.Range(1, rows).Select(i => new ExcelCalendarRow { Id = $"shift-{i}" }).ToList()
    };

    private static AnnotationConfig Config(string scope = "shifts:4:3", bool enabled = true) =>
        new() { ScopeKey = scope, CalendarKey = scope, Enabled = enabled };

    [Fact]
    public void TheRule_OnlyARowlessCalendarTheCallerMayView_WithTheSwitchOn()
    {
        ShiftsModel.RendersRowlessGrid(Calendar(), Config()).Should().BeTrue();

        ShiftsModel.RendersRowlessGrid(Calendar(), null).Should().BeFalse("switch off: no configuration");
        ShiftsModel.RendersRowlessGrid(Calendar(), Config(enabled: false)).Should().BeFalse("a configuration that is not on");
        ShiftsModel.RendersRowlessGrid(Calendar(), Config(scope: "")).Should().BeFalse(
            "no calendar the caller may view (the mode builder names no scope): nothing to annotate, today's empty state");
        ShiftsModel.RendersRowlessGrid(Calendar(rows: 1), Config()).Should().BeFalse("a calendar with rows draws its grid as always");
        ShiftsModel.RendersRowlessGrid(new ExcelCalendarTableViewModel(), Config()).Should().BeFalse(
            "a page that built no calendar (no molecule) has no dates to draw");
        ShiftsModel.RendersRowlessGrid(null, Config()).Should().BeFalse();
    }

    [Fact]
    public async Task ACalendarTheCallerMayNotView_KeepsTodaysEmptyState()
    {
        // The mode builder answers a caller who may not view the calendar with a configuration WITHOUT a scope.
        using var page = new ShiftsPageKit(World, W.PEmployee);
        var model = page.Model(W.Molecule4, W.P2Job);
        model.CalendarData = Calendar();

        var config = await page.ModeConfigAsync(model);

        config.Should().NotBeNull();
        config!.ScopeKey.Should().BeEmpty();
        ShiftsModel.RendersRowlessGrid(model.CalendarData, config).Should().BeFalse();
    }

    // ---- the markup ------------------------------------------------------------------------------------------------------

    private static ExcelCalendarTableViewModel RowlessGrid(bool headerWritable, CellAnnotationView? header = null)
    {
        var cells = new Dictionary<(AnnotationAnchorKind, DateOnly, int), CellAnnotationView>();
        if (header is not null)
            cells[(AnnotationAnchorKind.DateHeader, new DateOnly(2099, 1, 3), 0)] = header;
        return new ExcelCalendarTableViewModel
        {
            StartDate = new DateOnly(2099, 1, 3),
            EndDate = new DateOnly(2099, 1, 9),
            ViewMode = "week",
            CalendarType = "shifts",
            IsReadOnly = !headerWritable,
            TotalRows = 1,
            AnnotationConfig = Config(),
            Annotations = new CalendarAnnotationGrid(cells, new Dictionary<string, AnnotationRowAnchor>(), headerWritable)
        };
    }

    [Fact]
    public async Task TheRowlessGrid_DrawsSevenHeaders_EachWithAWritersPencil_AndNoRows()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, RowlessGrid(headerWritable: true));

        html.Should().Contain("data-annotation-scope=\"shifts:4:3\"").And.Contain("data-annotations-enabled");
        System.Text.RegularExpressions.Regex.Matches(html, "<th class=\"excel-calendar__header-day").Count.Should().Be(7);
        System.Text.RegularExpressions.Regex.Matches(html, "class=\"cal-annot cal-annot--header\"").Count.Should().Be(7,
            "a writer's date header always carries its layer (the pencil), also on a calendar without rows");
        System.Text.RegularExpressions.Regex.Matches(html, "class=\"cal-annot__edit\"").Count.Should().Be(7);
        html.Should().NotContain("data-row-id=", "there are no rows");
        html.Should().NotContain("cal-annot__edit--floating", "the shared pencil exists only for writable ROWS");
    }

    [Fact]
    public async Task TheRowlessGrid_ForAReader_DrawsTheStoredHeaderText_AndNoPencil()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView,
            RowlessGrid(headerWritable: false, new CellAnnotationView { Preview = "Closed <today>", Version = 3, NoteCount = 2 }));

        html.Should().Contain("Closed &lt;today&gt;");
        html.Should().Contain("cal-notes-marker");
        html.Should().NotContain("cal-annot__edit");
        System.Text.RegularExpressions.Regex.Matches(html, "class=\"cal-annot cal-annot--header\"").Count.Should().Be(1,
            "a reader's header draws a layer only where something is stored");
    }

    // ---- the page's wiring -------------------------------------------------------------------------------------------------

    [Fact]
    public void ThePage_DrawsTheRowlessGridAboveTheEmptyMessage_AndOnlyThroughTheRule()
    {
        var page = File.ReadAllText(Path.Combine(RepoRoot(), "Pages", "Calendar", "Shifts.cshtml"));

        var withRows = page.IndexOf("@if (Model.CalendarData.Rows.Any())", StringComparison.Ordinal);
        var rule = page.IndexOf("ShiftsModel.RendersRowlessGrid(Model.CalendarData, modeConfig)", StringComparison.Ordinal);
        var empty = page.IndexOf("<div class=\"cal-empty\">", StringComparison.Ordinal);

        withRows.Should().BeGreaterThan(-1, "a calendar with rows is drawn exactly as before");
        rule.Should().BeGreaterThan(withRows, "the row-less grid belongs to the branch without rows");
        empty.Should().BeGreaterThan(rule, "the \"No shifts\" message stays, below the header grid (AC 3)");
        System.Text.RegularExpressions.Regex.Matches(page, "Component\\.InvokeAsync\\(\"ExcelCalendarTable\", Model\\.CalendarData\\)")
            .Count.Should().Be(2, "one grid with rows, one without");
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repository root not found");
    }
}
