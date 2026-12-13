using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// SH-01 (P0-06c review I3; 05 §14 "annotation queries per grid render = 2"): the PAGE-level count. One render of the Shifts
/// page — the real page model's <c>OnGetAsync</c>, the mode configuration <c>Shifts.cshtml</c> builds first, and the grid
/// component with its annotation loader (<see cref="ShiftsPageKit"/>) — runs on ONE context that carries
/// <see cref="AnnotationQueryCounter"/>, on real SQLite. (<see cref="Services.Annotations.AnnotationQueryBudgetTests"/> pins
/// the service; this pins everything a page does around it.)
///
/// <para><b>The rule that is pinned.</b> Per render of the Shifts page with the switch on, for a caller who may view the
/// calendar:</para>
/// <list type="bullet">
/// <item><b>Annotation content = exactly 2 commands</b>: one on <c>CalendarFreeTexts</c>, one on <c>CalendarCellNotes</c>,
/// none on the two revision tables — in both views (By Shift, By Person), on the calendar level and on a tab, in the week,
/// two-week and month view, on a calendar without rows, and whatever number of rows or annotations exists.</item>
/// <item><b>The mode preference does NOT count as an annotation query</b> and has its own budget: exactly 1 command on
/// <c>UserCalendarModePreferences</c> (the stored mode of the mode selector, FND-06 / UI-01). It holds no annotation
/// content and is read by the selector, not by the grid.</item>
/// <item><b>Draft reads do NOT count either</b>, and a render without an active draft of the caller sends none: 0 commands
/// on <c>DraftAnnotationChanges</c>. (A render inside the caller's own draft may read the staged changes once; that read
/// belongs to UI-06 and is not part of the "2".)</item>
/// <item>With the switch off, or for a calendar the caller may not view: 0 commands on all six tables.</item>
/// </list>
/// </summary>
public sealed class ShiftsPageAnnotationQueryCountTests : IAsyncLifetime
{
    private const string Preferences = "UserCalendarModePreferences";
    private const string Staged = "DraftAnnotationChanges";

    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static readonly CalendarRef All = CalendarRef.Shifts(W.Molecule1, W.Alhut);
    private static readonly CalendarRef Geo = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabGeo);
    private static readonly CalendarRef Tacti = CalendarRef.Shifts(W.Molecule1, W.Alhut, W.TabTacti);

    /// <summary>Annotations on every kind of anchor and on every level of the Alhut calendar, for <paramref name="days"/> days.</summary>
    private async Task SeedAnnotationsAsync(int days)
    {
        var slots = new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.AreaShared };
        var people = new[] { W.Alice, W.Bob, W.Mila, W.Noa };
        for (var d = 0; d < days; d++)
        {
            var date = W.D.AddDays(d);
            foreach (var level in new[] { All, Geo, Tacti })
            {
                await _h.SaveFreeTextAsync(H.Header(level, date), $"header {d}", 0, W.PMoleculeAdmin);
                await _h.CreateNoteAsync(H.Header(level, date), $"header note {d}", W.PEmployee);
                foreach (var slot in slots)
                {
                    await _h.SaveFreeTextAsync(H.Slot(level, slot, date), $"slot {slot} {d}", 0, W.PMoleculeAdmin);
                    await _h.CreateNoteAsync(H.Slot(level, slot, date), $"slot note {slot} {d}", W.PEmployee);
                }
                foreach (var person in people)
                {
                    await _h.SaveFreeTextAsync(H.Person(level, person, date), $"day {person} {d}", 0, W.PMoleculeAdmin);
                    await _h.CreateNoteAsync(H.Person(level, person, date), $"day note {person} {d}", W.PEmployee);
                }
            }
        }
        // History exists too: an edit leaves a revision row. A render must never read the revision tables.
        await _h.SaveFreeTextAsync(H.Slot(All, W.AlhutMorning), "slot edited", 1, W.PMoleculeAdmin);
    }

    private static void ShouldBeTheBudget(AnnotationQueryCounter counter, string because)
    {
        counter.CountFor("CalendarFreeTexts").Should().Be(1, because);
        counter.CountFor("CalendarCellNotes").Should().Be(1, because);
        counter.CountFor("CalendarFreeTextRevisions").Should().Be(0, "a render never reads history");
        counter.CountFor("CalendarCellNoteRevisions").Should().Be(0, "a render never reads history");
        counter.AnnotationContentCommands.Should().HaveCount(2, because);
        counter.CountFor(Preferences).Should().Be(1, "the stored mode is one read of its own (not an annotation query)");
        counter.CountFor(Staged).Should().Be(0, "no draft is active: nothing staged is read");
    }

    public static TheoryData<int?, string, string> Renders => new()
    {
        { null, "shift", "week" },
        { null, "shift", "2weeks" },
        { null, "shift", "month" },
        { W.TabGeo, "shift", "week" },
        { W.TabTacti, "shift", "2weeks" },
        { null, "user", "week" },
        { null, "user", "month" },
        { W.TabGeo, "user", "2weeks" },
    };

    [Theory]
    [MemberData(nameof(Renders))]
    public async Task OneRender_ReadsTheAnnotationTablesExactlyTwice(int? tab, string mode, string viewMode)
    {
        await SeedAnnotationsAsync(days: 3);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule1, W.Alhut, tab, mode, viewMode);

        drawn.Should().BeTrue();
        model.Tab.Should().Be(tab);
        config!.ScopeKey.Should().Be(CalendarRef.Shifts(W.Molecule1, W.Alhut, tab).ScopeKey);
        model.CalendarData.Rows.Should().NotBeEmpty();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty("the render really drew stored annotations");
        ShouldBeTheBudget(counter, $"one range read per table, whatever the view ({mode}, {viewMode}, tab {tab})");
    }

    [Fact]
    public async Task TheCount_DoesNotGrowWithTheData()
    {
        async Task<(int Content, int Cells, int Total)> RenderAsync()
        {
            var counter = new AnnotationQueryCounter();
            using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);
            var (model, _, _) = await page.RenderAsync(W.Molecule1, W.Alhut, viewMode: "2weeks");
            ShouldBeTheBudget(counter, "the budget is a constant");
            return (counter.AnnotationContentCommands.Count, model.CalendarData.Annotations!.Cells.Count, counter.Commands.Count);
        }

        var empty = await RenderAsync();
        await SeedAnnotationsAsync(days: 14);
        var dense = await RenderAsync();

        empty.Cells.Should().Be(0);
        dense.Cells.Should().BeGreaterThan(80, "14 days of headers and five slot rows are drawn");
        dense.Content.Should().Be(empty.Content).And.Be(2);
        dense.Total.Should().Be(empty.Total, "annotations add no command of any kind to the render: the whole page sends the same number");
    }

    [Fact]
    public async Task AnEmployee_AReader_CostsTheSameTwo()
    {
        await SeedAnnotationsAsync(days: 2);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PEmployee, interceptor: counter);

        var (model, _, _) = await page.RenderAsync(W.Molecule1, W.Alhut);

        model.CanEdit.Should().BeFalse();
        model.CalendarData.Annotations!.Cells.Should().NotBeEmpty();
        ShouldBeTheBudget(counter, "a reader's render is the same two reads");
    }

    [Fact]
    public async Task ATechCalendar_CostsTheSameTwo()
    {
        await _h.SaveFreeTextAsync(H.Slot(CalendarRef.Shifts(W.Molecule6Tech, null), W.TechA), "tech", 0, W.PTechAdmin);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PTechAdmin, interceptor: counter);

        var (model, config, _) = await page.RenderAsync(W.Molecule6Tech, null);

        config!.ScopeKey.Should().Be(CalendarRef.Shifts(W.Molecule6Tech, null).ScopeKey);
        model.CalendarData.Annotations!.Cell(AnnotationAnchorKind.ShiftSlot, W.D, W.TechA)!.Preview.Should().Be("tech");
        ShouldBeTheBudget(counter, "a Tech calendar is one calendar level like any other");
    }

    [Fact]
    public async Task ARowlessCalendar_CostsTheSameTwo()
    {
        await World.Db.ShiftTypes.Where(st => st.Id == W.P2Shift).ExecuteDeleteAsync();
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PP2Manager, interceptor: counter);

        var (model, _, drawn) = await page.RenderAsync(W.Molecule4, W.P2Job);

        model.CalendarData.Rows.Should().BeEmpty();
        drawn.Should().BeTrue();
        ShouldBeTheBudget(counter, "the header grid of a row-less calendar is one render like any other");
    }

    [Fact]
    public async Task WithTheSwitchOff_TheRenderSendsNoAnnotationCommandAtAll()
    {
        await SeedAnnotationsAsync(days: 1);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, switchOn: false, interceptor: counter);

        var (model, config, drawn) = await page.RenderAsync(W.Molecule1, W.Alhut);

        drawn.Should().BeTrue();
        config.Should().BeNull();
        model.CalendarData.Annotations.Should().BeNull();
        counter.Commands.Should().NotBeEmpty("the counter saw the page's own queries");
        counter.AnnotationContentCommands.Should().BeEmpty();
        counter.CountFor(Preferences).Should().Be(0);
        counter.CountFor(Staged).Should().Be(0);
    }

    [Fact]
    public async Task TheCounter_SeesAnExtraRead_SoTwoIsNotVacuous()
    {
        await SeedAnnotationsAsync(days: 1);
        var counter = new AnnotationQueryCounter();
        using var page = new ShiftsPageKit(World, W.PMoleculeAdmin, interceptor: counter);
        await page.RenderAsync(W.Molecule1, W.Alhut);

        // What a per-cell (N+1) read would look like on the request's context.
        _ = await page.Db.CalendarFreeTexts.AsNoTracking().Where(f => f.Date == W.D).ToListAsync();

        counter.AnnotationContentCommands.Should().HaveCount(3);
    }
}
