using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 (playtest O6, always on): "Just mine" filters the By Shift view too. <c>BuildShiftBasedCalendarAsync</c> never read
/// <c>JustMine</c> (only the by-person builder did), so the toggle lit up and changed nothing on the default view.
///
/// The page runs for real (<see cref="ShiftsPageKit"/>: real page model, real calendar service, real draft service over real SQLite).
/// World (calendar Molecule 1 / Alhut, the week of <see cref="W.D"/>), three of its shift types: A = AlhutMorning, B = AlhutEvening,
/// C = SharedTactical. The viewer (<see cref="Viewer"/>) is on A on day 1 (next to Bob, already there) and shadows Alice as her trainee
/// on B on day 2; everyone else is on A, B, C (Frank, Carol, Dan, Hana, ...). With Just mine the rows are the shift types that hold a
/// chip of the viewer's (their own, or a chip they shadow) - A and B - and each such cell shows only that chip.
/// </summary>
public sealed class ShiftsJustMineByShiftTests : IDisposable
{
    private const int Viewer = W.PEmployee;
    private static readonly DateOnly D = W.D;

    private readonly CalendarAnnotationWorld _world = W.Create();

    public void Dispose() => _world.Dispose();

    /// <summary>The persona world plus the viewer's assignments: primary on A on day 1, trainee of Alice on B on day 2, and others on C.</summary>
    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        await AssignAsync(W.AlhutMorning, D, Viewer);                         // A, day 1 (Bob is there already)
        await AssignAsync(W.AlhutEvening, D.AddDays(1), W.Alice, traineeId: Viewer); // B, day 2: Alice, shadowed by the viewer
        await AssignAsync(W.SharedTactical, D, W.Carol);                      // C, day 1
        await AssignAsync(W.SharedTactical, D.AddDays(1), W.Dan);             // C, day 2
        _world.Db.ChangeTracker.Clear();
    }

    /// <summary>One assignment on the (type, date) instance of the world: the live instance when there is one, else a new one.</summary>
    private async Task AssignAsync(int shiftTypeId, DateOnly date, int userId, int? traineeId = null)
    {
        var db = _world.Db;
        // SECURITY-AUDITED: test fixture - looks the instance up across desks, no tenant is asked.
        var instance = await db.ShiftInstances.IgnoreQueryFilters()
            .FirstOrDefaultAsync(i => i.ShiftTypeId == shiftTypeId && i.WorkDate == date);
        if (instance is null)
        {
            instance = new ShiftInstance { CompanyId = W.Desk1, ShiftTypeId = shiftTypeId, WorkDate = date, Name = "PT04", StaffingRequired = 2 };
            db.ShiftInstances.Add(instance);
            await db.SaveChangesAsync();
        }
        db.ShiftAssignments.Add(new ShiftAssignment
        {
            ShiftInstanceId = instance.Id,
            CompanyId = instance.CompanyId,
            UserId = userId,
            TraineeUserId = traineeId
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    private static async Task<ShiftsModel> RunAsync(ShiftsModel model)
    {
        var result = await model.OnGetAsync();
        result.Should().BeOfType<PageResult>("the Shifts page renders");
        return model;
    }

    private static List<string> RowIds(ShiftsModel model) => model.CalendarData.Rows.Select(r => r.Id).ToList();

    private static List<ExcelCalendarAssignment> Chips(ShiftsModel model) =>
        model.CalendarData.Rows.SelectMany(r => r.Cells.Values).SelectMany(c => c.Assignments).ToList();

    // ---- Just mine, By Shift ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task JustMine_ByShift_KeepsOnlyViewersChips()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var model = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: true));

        var chips = Chips(model);
        chips.Should().HaveCount(2, "the viewer's own chip on A and the chip they shadow on B");
        chips.Should().OnlyContain(c => c.UserId == Viewer || c.TraineeUserId == Viewer,
            "every chip is the viewer's (as the person on it, or as the trainee shadowing it)");
        chips.Should().Contain(c => c.UserId == W.Alice && c.TraineeUserId == Viewer,
            "a chip the viewer only shadows is theirs too, and keeps its second cube");
    }

    [Fact]
    public async Task JustMine_ByShift_DropsRowsWithoutViewer()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var model = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: true));

        RowIds(model).Should().Equal(new[] { $"shift-{W.AlhutMorning}", $"shift-{W.AlhutEvening}" },
            "the rows are the shift types A and B, in their usual order; C, HOME, OFFLINE and the rest hold nothing of the viewer's");
    }

    [Fact]
    public async Task JustMine_ByShift_DropsEmptyGroups()
    {
        await SeedAsync();
        // A and B belong to category 1, C to category 2; every other row of the calendar is uncategorized (the "Other" group).
        await _world.Db.ShiftTypes.Where(st => st.Id == W.AlhutMorning || st.Id == W.AlhutEvening)
            .ExecuteUpdateAsync(s => s.SetProperty(st => st.CategoryId, 1));
        await _world.Db.ShiftTypes.Where(st => st.Id == W.SharedTactical)
            .ExecuteUpdateAsync(s => s.SetProperty(st => st.CategoryId, 2));
        var categories = new List<ShiftCategory>
        {
            new() { Id = 1, MoleculeId = W.Molecule1, Name = "Cat1", DisplayName = "Cat1", SortOrder = 0 },
            new() { Id = 2, MoleculeId = W.Molecule1, Name = "Cat2", DisplayName = "Cat2", SortOrder = 1 }
        };
        using var page = new ShiftsPageKit(_world, Viewer);

        var all = await RunAsync(page.Model(W.Molecule1, W.Alhut, categories: categories));
        all.CalendarData.Groups!.Select(g => g.Id).Should().Equal(new[] { "category-1", "category-2", "category-other" },
            "without the filter every group has rows");
        page.Db.ChangeTracker.Clear();

        var mine = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: true, categories: categories));

        mine.CalendarData.Groups.Should().NotBeNull();
        mine.CalendarData.Groups!.Select(g => g.Id).Should().Equal(new[] { "category-1" },
            "category 2 and the uncategorized rows hold nothing of the viewer's: their groups are gone, not drawn empty");
        mine.CalendarData.Groups.Single().MemberCount.Should().Be(2);
        mine.CalendarData.Rows.Should().OnlyContain(r => r.GroupId == "category-1");
    }

    [Fact]
    public async Task JustMine_Off_ByShift_Unchanged()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var plain = await RunAsync(page.Model(W.Molecule1, W.Alhut));
        page.Db.ChangeTracker.Clear();
        var explicitOff = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: false));

        RowIds(explicitOff).Should().Equal(RowIds(plain));
        Chips(explicitOff).Should().HaveCount(Chips(plain).Count);
        RowIds(plain).Should().Contain(new[] { $"shift-{W.AlhutMorning}", $"shift-{W.AlhutEvening}", $"shift-{W.SharedTactical}" })
            .And.HaveCountGreaterThan(2, "the unfiltered calendar keeps every row of the calendar");
        Chips(plain).Select(c => c.UserId).Should().Contain(new int?[] { W.Bob, W.Frank, W.Carol, W.Dan, Viewer },
            "and everybody's chips");
    }

    [Fact]
    public async Task JustMine_ByShift_KeepsStagedDraftChipOfViewer()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);
        // The viewer's open Draft: themselves staged into C on day 3 (an empty cell), and Carol staged onto A on day 1.
        var staging = new DraftModeService(page.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IShiftAssignScope>());
        var lifecycle = new DraftLifecycle(page.Db, new IDraftReconciler[] { staging });
        var session = await lifecycle.EnterAsync(Viewer,
            new DraftScope(DraftSurface.Shifts, W.Molecule1, W.Alhut, AreaId: null, WeekStart: D, WeekEnd: D.AddDays(6)));
        await staging.StageAssignAsync(session.Id, W.SharedTactical, D.AddDays(2), Viewer);
        await staging.StageAssignAsync(session.Id, W.AlhutMorning, D, W.Carol);
        page.Db.ChangeTracker.Clear();

        var model = await RunAsync(page.Model(W.Molecule1, W.Alhut, draftMode: true, justMine: true));

        model.ActiveDraftId.Should().Be(session.Id, "the page rendered over the viewer's open Draft");
        Chips(model).Should().OnlyContain(c => c.UserId == Viewer || c.TraineeUserId == Viewer,
            "the filter runs after the Draft overlay: nobody else's chip, staged or live, is left");
        Chips(model).Should().Contain(c => c.UserId == Viewer && c.ShiftTypeId == W.SharedTactical && c.Id < 0,
            "the viewer's own STAGED chip (a synthetic row) is kept");
        Chips(model).Should().NotContain(c => c.UserId == W.Carol, "the chip staged for someone else is not the viewer's");
        RowIds(model).Should().Equal(new[] { $"shift-{W.SharedTactical}", $"shift-{W.AlhutMorning}", $"shift-{W.AlhutEvening}" },
            "C is a row now - the viewer is staged on it - and sorts by start time, as ever");
    }

    [Fact]
    public async Task JustMine_ByShift_CapacityStillCountsEveryone()
    {
        // Capacity mode counts the people on a cell against its staffing need; with Just mine only the viewer's chip is drawn,
        // but the number must stay the cell's real one (A on day 1: Bob and the viewer = 2), not 1 of 2.
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var model = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: true, capacityMode: true));

        var cell = model.CalendarData.Rows.Single(r => r.Id == $"shift-{W.AlhutMorning}").Cells[D];
        cell.Assignments.Should().ContainSingle(c => c.UserId == Viewer);
        cell.Capacity.Should().Be(2, "Bob and the viewer are on the cell, whichever chips are drawn");
    }

    [Fact]
    public async Task JustMine_ByShift_ViewerWithNoShiftThisWeek_HasNoRows()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, W.PMoleculeAdmin); // sees the calendar, is on no shift this week

        var model = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: true));

        model.CalendarData.Rows.Should().BeEmpty("nothing of theirs this week");
        model.CalendarData.Groups.Should().BeNull();
    }

    // ---- By Person (characterization: this view already filtered) ----------------------------------------------------------------

    [Fact]
    public async Task JustMine_ByPerson_StillShowsOnlyTheViewer()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var plain = await RunAsync(page.Model(W.Molecule1, W.Alhut, mode: "user"));
        page.Db.ChangeTracker.Clear();
        var mine = await RunAsync(page.Model(W.Molecule1, W.Alhut, mode: "user", justMine: true));

        mine.CalendarData.Rows.Should().ContainSingle("By Person + Just mine is one row: the viewer");
        plain.CalendarData.Rows.Count.Should().BeGreaterThan(1);
    }
}
