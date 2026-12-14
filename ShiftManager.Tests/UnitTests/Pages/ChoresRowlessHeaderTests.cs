using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.ViewComponents;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FX-7 (QA-02b2 D-A, S3, owner-approved 2026-12-14): a Chores calendar without rows. Until now the page drew no grid at all
/// (<c>Chores.cshtml</c> drew <c>ExcelCalendarTable</c> only inside <c>Rows.Any()</c>), so its date headers, and the header
/// Free Text and notes with them, were unreachable (NT-13, CH-01 expect a writable header). The Shifts page solved the same
/// problem in SH-01 (<see cref="ShiftsRowlessHeaderTests"/>); the Chores page now mirrors it: with the annotation switch ON,
/// and only for a calendar the caller may view, the page draws the grid (the date headers, no rows) above the unchanged
/// "no chores" message. With the switch OFF the page is exactly today's empty state, byte for byte.
/// <para>A Chores calendar has no rows when its molecule has no chore participants (no active Standard user who does
/// chores): here, the fixture's users with <c>DoesChores</c> removed. The page runs for real (<see cref="ChoresPageKit"/>:
/// real page model, mode configuration and grid component over real SQLite).</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ChoresRowlessHeaderTests : IAsyncLifetime
{
    private readonly RazorPartialRenderer _renderer;
    private H _h = null!;
    private W World => _h.World;

    public ChoresRowlessHeaderTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public async Task InitializeAsync()
    {
        _h = await H.CreateAsync();
        // The molecule has users but nobody takes part in chores: none opted in (DoesChores) and no chore category member.
        // No row, the calendar's dates remain.
        await World.Db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.DoesChores, false));
        await World.Db.UserChoreCategories.ExecuteDeleteAsync();
        World.Db.ChangeTracker.Clear();
    }

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CalendarRef RowlessCalendar = CalendarRef.Chores(W.Molecule1);

    // ---- the page, for real ----------------------------------------------------------------------------------------------

    [Fact]
    public async Task SwitchOn_ARowlessChoresCalendar_StillDrawsItsGrid_AndAnAssignerWritesTheHeaders()
    {
        using var page = new ChoresPageKit(World, W.PMoleculeAdmin);

        var (model, config) = await page.RenderAsync();

        model.CalendarData.Rows.Should().BeEmpty("no user of the molecule does chores");
        config!.ScopeKey.Should().Be(RowlessCalendar.ScopeKey);
        ChoresModel.RendersRowlessGrid(model.CalendarData, config).Should().BeTrue("the header annotations must stay reachable");
        page.GridDrawn.Should().BeTrue();
        model.CalendarData.AnnotationConfig!.Enabled.Should().BeTrue();
        model.CalendarData.Annotations.Should().NotBeNull("the header model is present");
        model.CalendarData.Annotations!.HeaderWritable.Should().BeTrue("the molecule's admin assigns chores here");
        model.CalendarData.Annotations.Rows.Should().BeEmpty();
        model.CalendarData.StartDate.Should().Be(W.D);
        model.CalendarData.EndDate.Should().Be(W.D.AddDays(6));
    }

    [Fact]
    public async Task SwitchOn_ARowlessChoresCalendar_ShowsTheHeaderTextThatIsStored()
    {
        await _h.SaveFreeTextAsync(H.Header(RowlessCalendar), "No chores this week", 0, W.PMoleculeAdmin);
        await _h.CreateNoteAsync(H.Header(RowlessCalendar), "ask the owner", W.PMoleculeAdmin);
        using var page = new ChoresPageKit(World, W.PMoleculeAdmin);

        var (model, _) = await page.RenderAsync();

        page.GridDrawn.Should().BeTrue();
        var cell = model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.DateHeader, W.D, 0)!;
        cell.Preview.Should().Be("No chores this week");
        cell.NoteCount.Should().Be(1);
        cell.CanWrite.Should().BeTrue();
        cell.CanAddNote.Should().BeTrue();
    }

    [Fact]
    public async Task SwitchOff_ARowlessChoresCalendar_IsTodaysEmptyState_NoGrid_NoAnnotationRead()
    {
        var counter = new AnnotationQueryCounter();
        using var page = new ChoresPageKit(World, W.PMoleculeAdmin, switchOn: false, interceptor: counter);

        var (model, config) = await page.RenderAsync();

        model.CalendarData.Rows.Should().BeEmpty();
        config.Should().BeNull("the mode configuration does not exist while the switch is off");
        ChoresModel.RendersRowlessGrid(model.CalendarData, config).Should().BeFalse();
        page.GridDrawn.Should().BeFalse("with the switch off the page draws the empty state only, as today");
        model.CalendarData.Annotations.Should().BeNull();
        counter.AnnotationContentCommands.Should().BeEmpty();
    }

    [Fact]
    public async Task ACalendarWithRows_DrawsItsGridAsAlways_WithTheSwitchOnOrOff()
    {
        await World.Db.Users.ExecuteUpdateAsync(s => s.SetProperty(u => u.DoesChores, true));
        World.Db.ChangeTracker.Clear();

        foreach (var switchOn in new[] { true, false })
        {
            using var page = new ChoresPageKit(World, W.PMoleculeAdmin, switchOn);

            var (model, config) = await page.RenderAsync();

            model.CalendarData.Rows.Should().NotBeEmpty();
            ChoresModel.RendersRowlessGrid(model.CalendarData, config).Should().BeFalse("a calendar with rows never takes the row-less branch");
            page.GridDrawn.Should().BeTrue($"switch on: {switchOn}");
        }
    }

    // ---- the rule --------------------------------------------------------------------------------------------------------

    private static ExcelCalendarTableViewModel Calendar(int rows = 0) => new()
    {
        StartDate = W.D,
        EndDate = W.D.AddDays(6),
        CalendarType = "chores",
        Rows = Enumerable.Range(1, rows).Select(i => new ExcelCalendarRow { Id = $"user-{i}" }).ToList()
    };

    private static AnnotationConfig Config(string scope = "chores:1", bool enabled = true) =>
        new() { ScopeKey = scope, CalendarKey = scope, Enabled = enabled };

    [Fact]
    public void TheRule_OnlyARowlessCalendarTheCallerMayView_WithTheSwitchOn_AndItIsTheShiftsRule()
    {
        ChoresModel.RendersRowlessGrid(Calendar(), Config()).Should().BeTrue();

        ChoresModel.RendersRowlessGrid(Calendar(), null).Should().BeFalse("switch off: no configuration");
        ChoresModel.RendersRowlessGrid(Calendar(), Config(enabled: false)).Should().BeFalse("a configuration that is not on");
        ChoresModel.RendersRowlessGrid(Calendar(), Config(scope: "")).Should().BeFalse(
            "no calendar the caller may view (the mode builder names no scope): nothing to annotate, today's empty state");
        ChoresModel.RendersRowlessGrid(Calendar(rows: 1), Config()).Should().BeFalse("a calendar with rows draws its grid as always");
        ChoresModel.RendersRowlessGrid(new ExcelCalendarTableViewModel(), Config()).Should().BeFalse("a page that built no calendar has no dates to draw");
        ChoresModel.RendersRowlessGrid(null, Config()).Should().BeFalse();

        foreach (var (calendar, config) in new (ExcelCalendarTableViewModel?, AnnotationConfig?)[]
                 { (Calendar(), Config()), (Calendar(), null), (Calendar(rows: 2), Config()), (null, Config()), (Calendar(), Config(scope: "")) })
            ChoresModel.RendersRowlessGrid(calendar, config).Should().Be(ShiftsModel.RendersRowlessGrid(calendar, config), "one rule for both calendars");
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
            CalendarType = "chores",
            RowMode = "Chores",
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

        html.Should().Contain("data-annotation-scope=\"chores:1\"").And.Contain("data-annotations-enabled");
        Regex.Matches(html, "<th class=\"excel-calendar__header-day").Count.Should().Be(7);
        Regex.Matches(html, "class=\"cal-annot cal-annot--header\"").Count.Should().Be(7,
            "a writer's date header always carries its layer (the pencil), also on a calendar without rows");
        Regex.Matches(html, "class=\"cal-annot__edit\"").Count.Should().Be(7);
        html.Should().NotContain("data-row-id=", "there are no rows");
    }

    [Fact]
    public async Task TheRowlessGrid_ForAReader_DrawsTheStoredHeaderText_AndNoPencil()
    {
        var html = await _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView,
            RowlessGrid(headerWritable: false, new CellAnnotationView { Preview = "Closed <today>", Version = 3, NoteCount = 2 }));

        html.Should().Contain("Closed &lt;today&gt;");
        html.Should().Contain("cal-notes-marker");
        html.Should().NotContain("cal-annot__edit");
    }

    // ---- the page's wiring and the switch-off bytes -----------------------------------------------------------------------

    private static string PageSource()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShiftManager.csproj")))
            dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "Pages", "Calendar", "Chores.cshtml")).Replace("\r\n", "\n");
    }

    [Fact]
    public void ThePage_DrawsTheRowlessGridAboveTheEmptyMessage_AndOnlyThroughTheRule()
    {
        var page = PageSource();

        var withRows = page.IndexOf("@if (Model.CalendarData.Rows.Any())", StringComparison.Ordinal);
        var rule = page.IndexOf("ShiftManager.Pages.Calendar.ChoresModel.RendersRowlessGrid(Model.CalendarData, modeConfig)", StringComparison.Ordinal);
        var empty = page.IndexOf("<div class=\"cal-empty\">", StringComparison.Ordinal);

        withRows.Should().BeGreaterThan(-1, "a calendar with rows is drawn exactly as before");
        rule.Should().BeGreaterThan(withRows, "the row-less grid belongs to the branch without rows");
        empty.Should().BeGreaterThan(rule, "the \"no chores\" message stays, below the header grid");
        Regex.Matches(page, "Component\\.InvokeAsync\\(\"ExcelCalendarTable\", Model\\.CalendarData\\)").Count.Should().Be(2, "one grid with rows, one without");
    }

    [Fact]
    public void TheEmptyStateMarkup_TheBytesTheSwitchOffPageWrites_IsUnchanged()
    {
        // The row-less grid is a C# statement (it writes nothing while the rule says no); the markup that follows it is the
        // empty state of 47aed69, byte for byte (hash of the block from its opening div to the closing brace of the else).
        var page = PageSource();
        var start = page.IndexOf("<div class=\"cal-empty\">", StringComparison.Ordinal);
        var end = page.IndexOf("@* Hidden select for bottom-sheet user dropdown", start, StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        end.Should().BeGreaterThan(start);

        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(page[start..end]))).ToLowerInvariant();

        hash.Should().Be("9d97deff5da7c9a641fbd7b54b58efa0604b496cae2158fc8516971f6ca9e128", "with the switch off the empty-state markup is today's bytes");
    }
}
