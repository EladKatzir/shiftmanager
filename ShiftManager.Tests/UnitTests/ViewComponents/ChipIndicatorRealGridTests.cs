using System.Data.Common;
using System.Text.RegularExpressions;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ShiftManager.Data;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.ViewComponents;

/// <summary>
/// UI-02 fix round 1, review I-1: a chip's contextual indicator (<c>button.cal-ctx-ind</c>) must light on a REAL grid.
/// The grid builder only keeps the cells of the grid's own rows, and a Shifts page draws either shift rows (By Shift) or
/// person rows (By Person), never both — so the anchor a chip LINKS to (a person's day from a By Shift chip, a shift slot
/// from a By Person chip) is never one of the grid's own cells. The earlier render test hid this with a hand-built grid
/// that mixed both row kinds, a shape the builder never returns.
/// <para>These tests drive the real <see cref="CalendarAnnotationGridBuilder"/> over real SQLite (real resolver, real
/// authorizer, real annotation service) and render the real <c>Default.cshtml</c> / <c>_CalendarRow.cshtml</c> with
/// what it returns.</para>
/// </summary>
[Collection(RazorPartialRenderer.CollectionName)]
public sealed class ChipIndicatorRealGridTests : IAsyncLifetime
{
    private static readonly DateOnly D = W.D;

    private readonly RazorPartialRenderer _renderer;
    private H _h = null!;

    public ChipIndicatorRealGridTests(RazorPartialRenderer renderer) => _renderer = renderer;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private sealed class QueryCounter : DbCommandInterceptor
    {
        public int AnnotationQueries { get; private set; }

        private void Count(DbCommand command)
        {
            if (command.CommandText.Contains("CalendarFreeText", StringComparison.Ordinal)
                || command.CommandText.Contains("CalendarCellNote", StringComparison.Ordinal))
                AnnotationQueries++;
        }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return new ValueTask<InterceptionResult<DbDataReader>>(result);
        }
    }

    private static AnnotationConfig Config()
    {
        var config = AnnotationConfig.ForShifts(W.Molecule1, W.Alhut, null)!;
        config.Enabled = true;
        return config;
    }

    /// <summary>What the grid component's loader returns for these rows, as <paramref name="userId"/>.</summary>
    private async Task<CalendarAnnotationGrid> BuildAsync(int userId, QueryCounter? counter, params string[] rowIds)
    {
        using var caller = _h.World.As(userId);
        var db = counter is null
            ? caller.Db
            : new AppDbContext(new DbContextOptionsBuilder<AppDbContext>(_h.World.Options).AddInterceptors(counter).Options, caller.Tenant);
        try
        {
            var builder = new CalendarAnnotationGridBuilder(W.Resolver(caller), W.Authorizer(caller),
                new CalendarAnnotationService(db, new W.FixedTime(D)), new W.FixedTime(D));
            var grid = await builder.BuildAsync(Config(), userId, D, D.AddDays(6), rowIds);
            grid.Should().NotBeNull("the caller may view the calendar");
            return grid!;
        }
        finally
        {
            if (counter is not null)
                db.Dispose();
        }
    }

    private Task<string> RenderAsync(CalendarAnnotationGrid grid, params ExcelCalendarRow[] rows)
    {
        var model = new ExcelCalendarTableViewModel
        {
            StartDate = D,
            EndDate = D.AddDays(6),
            ViewMode = "week",
            CalendarType = "shifts",
            Rows = rows.ToList(),
            TotalRows = rows.Length + 1,
            AnnotationConfig = Config(),
            Annotations = grid
        };
        return _renderer.RenderAsync(CalendarGridSwitchOffPinTests.GridView, model);
    }

    /// <summary>The markup of the chip carrying <paramref name="attribute"/> (a chip has no nested div).</summary>
    private static string Chip(string html, string attribute)
    {
        var m = Regex.Match(html, "<div class=\"excel-calendar__assignment[^\"]*\"[^>]*" + Regex.Escape(attribute) + "[^>]*>.*?</div>", RegexOptions.Singleline);
        m.Success.Should().BeTrue("a chip with {0} must render", attribute);
        return m.Value;
    }

    private static bool IndicatorShown(string chip)
    {
        chip.Should().Contain("cal-ctx-ind", "every shift chip of a Shifts grid carries a contextual indicator");
        return chip.Contains("class=\"cal-ctx-ind\" aria-label", StringComparison.Ordinal)
            && !chip.Contains("class=\"cal-ctx-ind\" hidden", StringComparison.Ordinal);
    }

    private static ExcelCalendarRow ByShiftRow(int shiftTypeId, DateOnly day, params int[] userIds)
    {
        var cell = new ExcelCalendarCell();
        var id = 100;
        foreach (var userId in userIds)
            cell.Assignments.Add(new ExcelCalendarAssignment { Id = ++id, Name = "Person" + userId, UserId = userId, ShiftTypeId = shiftTypeId });
        var row = new ExcelCalendarRow { Id = $"shift-{shiftTypeId}", Label = "Shift " + shiftTypeId };
        row.Cells[day] = cell;
        return row;
    }

    private static ExcelCalendarRow ByPersonRow(int userId, DateOnly day, params int[] shiftTypeIds)
    {
        var cell = new ExcelCalendarCell();
        var id = 200;
        foreach (var shiftTypeId in shiftTypeIds)
            cell.Assignments.Add(new ExcelCalendarAssignment { Id = ++id, Name = "Type" + shiftTypeId, UserId = userId, ShiftTypeId = shiftTypeId });
        var row = new ExcelCalendarRow { Id = $"user-{userId}", Label = "User " + userId };
        row.Cells[day] = cell;
        return row;
    }

    // ---- By Shift: the linked anchor is the person's day ----------------------------------------------------------------

    [Fact]
    public async Task ByShift_APersonDaysFreeText_LightsThatPersonsChip_AndNoOtherChip()
    {
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.PEmployee), "Out in the afternoon", 0, W.PEmployee);
        var row = ByShiftRow(W.AlhutMorning, D, W.PEmployee, W.PLead);
        var grid = await BuildAsync(W.PMoleculeAdmin, null, row.Id);

        var html = await RenderAsync(grid, row);

        IndicatorShown(Chip(html, $"data-user-id=\"{W.PEmployee}\"")).Should().BeTrue("that person's day has a Free Text");
        IndicatorShown(Chip(html, $"data-user-id=\"{W.PLead}\"")).Should().BeFalse("nothing is written on the lead's day");
    }

    [Fact]
    public async Task ByShift_APersonDaysNote_LightsThatPersonsChip_OnThatDayOnly()
    {
        await _h.CreateNoteAsync(H.Person(H.ShiftsM1, W.PLead, D.AddDays(1)), "bring the keys", W.PEmployee);
        var row = ByShiftRow(W.AlhutMorning, D, W.PLead);
        row.Cells[D.AddDays(1)] = ByShiftRow(W.AlhutMorning, D, W.PLead).Cells[D];
        var grid = await BuildAsync(W.PMoleculeAdmin, null, row.Id);

        var html = await RenderAsync(grid, row);

        var chips = Regex.Matches(html, "<div class=\"excel-calendar__assignment[^\"]*\"[^>]*data-user-id=\"" + W.PLead + "\"[^>]*>.*?</div>", RegexOptions.Singleline)
            .Select(m => m.Value).ToList();
        chips.Should().HaveCount(2);
        // The note is on D+1: the second chip (D+1) is lit, the first (D) is not.
        IndicatorShown(chips[0]).Should().BeFalse();
        IndicatorShown(chips[1]).Should().BeTrue();
    }

    // ---- By Person: the linked anchor is the shift slot -----------------------------------------------------------------

    [Fact]
    public async Task ByPerson_AShiftSlotsFreeText_LightsTheChipOfThatShiftType_AndNoOtherChip()
    {
        await _h.SaveFreeTextAsync(H.Slot(H.ShiftsM1, W.AlhutMorning), "Gate closed", 0, W.PMoleculeAdmin);
        var row = ByPersonRow(W.PEmployee, D, W.AlhutMorning, W.AlhutEvening);
        var grid = await BuildAsync(W.PMoleculeAdmin, null, row.Id);

        var html = await RenderAsync(grid, row);

        IndicatorShown(Chip(html, $"data-shift-type-id=\"{W.AlhutMorning}\"")).Should().BeTrue("the Morning slot has a Free Text");
        IndicatorShown(Chip(html, $"data-shift-type-id=\"{W.AlhutEvening}\"")).Should().BeFalse("nothing is written on the Evening slot");
    }

    [Fact]
    public async Task ByPerson_AShiftSlotsNote_LightsTheChip()
    {
        await _h.CreateNoteAsync(H.Slot(H.ShiftsM1, W.AlhutEvening), "short staffed", W.PLead);
        var row = ByPersonRow(W.PEmployee, D, W.AlhutMorning, W.AlhutEvening);
        var grid = await BuildAsync(W.PMoleculeAdmin, null, row.Id);

        var html = await RenderAsync(grid, row);

        IndicatorShown(Chip(html, $"data-shift-type-id=\"{W.AlhutEvening}\"")).Should().BeTrue();
        IndicatorShown(Chip(html, $"data-shift-type-id=\"{W.AlhutMorning}\"")).Should().BeFalse();
    }

    // ---- what does not light it -----------------------------------------------------------------------------------------

    [Fact]
    public async Task ADeletedNote_AndAClearedText_LightNothing_AndTheLinkedAnchorsAreNotOwnCells()
    {
        var noteId = await _h.CreateNoteAsync(H.Person(H.ShiftsM1, W.PEmployee), "gone soon", W.PEmployee);
        await _h.DeleteNoteAsync(noteId, W.PEmployee, asModerator: false);
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.PLead), "temp", 0, W.PLead);
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.PLead), "", 1, W.PLead);
        var row = ByShiftRow(W.AlhutMorning, D, W.PEmployee, W.PLead);
        var grid = await BuildAsync(W.PMoleculeAdmin, null, row.Id);

        var html = await RenderAsync(grid, row);

        IndicatorShown(Chip(html, $"data-user-id=\"{W.PEmployee}\"")).Should().BeFalse("a deleted note is not annotation content (R106)");
        IndicatorShown(Chip(html, $"data-user-id=\"{W.PLead}\"")).Should().BeFalse("a cleared Free Text is no content");
        grid.Cells.Should().BeEmpty("a By Shift grid still draws no person-day layer of its own");
    }

    // ---- the budget stays: two annotation queries per render ------------------------------------------------------------

    [Fact]
    public async Task TheLinkedAnchors_AddNoQuery_TwoAnnotationReadsPerRender()
    {
        await _h.SaveFreeTextAsync(H.Person(H.ShiftsM1, W.PEmployee), "a person's day", 0, W.PEmployee);
        await _h.CreateNoteAsync(H.Slot(H.ShiftsM1, W.AlhutMorning), "a slot note", W.PLead);
        var counter = new QueryCounter();

        var grid = await BuildAsync(W.PMoleculeAdmin, counter, $"shift-{W.AlhutMorning}");

        counter.AnnotationQueries.Should().Be(2, "one read of the free texts and one of the notes, whatever the grid shows");
        grid.HasAnnotations(AnnotationAnchorKind.ShiftSlot, D, W.AlhutMorning).Should().BeTrue("the displayed row's own cell");
        grid.HasAnnotations(AnnotationAnchorKind.PersonDay, D, W.PEmployee).Should().BeTrue("the linked anchor of a By Shift chip");
    }
}
