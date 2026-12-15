using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Models;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 fix round 2, F-A (D23): a Shifts view that shows fewer rows than the calendar has (Just mine, a tab, a shift type the desk
/// hides) publishes the FULL default order of every group on the grid, so the first reorder a user makes from it - with nothing stored
/// yet - keeps the hidden rows in their default slots (CalendarRowOrderFirstSaveTests). A view that shows everything publishes nothing.
///
/// The page runs for real (<see cref="ShiftsPageKit"/>, real SQLite). "The full default order" is what the SAME page builds with no
/// narrowing at all: every test compares the narrowed view's published order with the rows and groups of the unfiltered render.
/// World: Molecule 1 / Alhut calendar. The viewer (<see cref="Viewer"/>) is on AlhutMorning (A) on day 1 and shadows Alice on
/// AlhutEvening (B) on day 2; C = SharedTactical is on neither.
/// </summary>
public sealed class ShiftsRowOrderDefaultsTests : IDisposable
{
    private const int Viewer = W.PEmployee;
    private static readonly DateOnly D = W.D;

    private readonly W _world = W.Create();

    public void Dispose() => _world.Dispose();

    private async Task SeedAsync()
    {
        await _world.SeedPersonasAsync();
        await AssignAsync(W.AlhutMorning, D, Viewer);
        await AssignAsync(W.AlhutEvening, D.AddDays(1), W.Alice, traineeId: Viewer);
        await AssignAsync(W.SharedTactical, D, W.Carol);
        _world.Db.ChangeTracker.Clear();
    }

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
            ShiftInstanceId = instance.Id, CompanyId = instance.CompanyId, UserId = userId, TraineeUserId = traineeId
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
    }

    /// <summary>A, B and C in one category, so a Just mine view (A and B) hides C inside a group it still shows.</summary>
    private async Task OneCategoryAsync() =>
        await _world.Db.ShiftTypes
            .Where(st => st.Id == W.AlhutMorning || st.Id == W.AlhutEvening || st.Id == W.SharedTactical)
            .ExecuteUpdateAsync(s => s.SetProperty(st => st.CategoryId, 1));

    private static readonly List<ShiftCategory> Categories = new()
    {
        new() { Id = 1, MoleculeId = W.Molecule1, Name = "Cat1", DisplayName = "Cat1", SortOrder = 0 },
        new() { Id = 2, MoleculeId = W.Molecule1, Name = "Cat2", DisplayName = "Cat2", SortOrder = 1 }
    };

    private static async Task<ShiftsModel> RunAsync(ShiftsModel model)
    {
        (await model.OnGetAsync()).Should().BeOfType<PageResult>("the Shifts page renders");
        return model;
    }

    /// <summary>What the page publishes for the rows and groups it would draw with no narrowing at all.</summary>
    private static Dictionary<string, List<string>> FullOf(ShiftsModel unfiltered) =>
        CalendarRowOrderDefaults.From(unfiltered.CalendarData.Rows, unfiltered.CalendarData.Groups);

    // ---- By Shift ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ByShift_JustMine_PublishesTheFullDefaultOrder_HiddenRowsAndGroupsIncluded()
    {
        await SeedAsync();
        await OneCategoryAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var all = await RunAsync(page.Model(W.Molecule1, W.Alhut, categories: Categories));
        page.Db.ChangeTracker.Clear();
        var mine = await RunAsync(page.Model(W.Molecule1, W.Alhut, justMine: true, categories: Categories));

        mine.CalendarData.Rows.Select(r => r.Id).Should().NotContain($"shift-{W.SharedTactical}", "Just mine hides C");
        mine.CalendarData.RowOrderDefaults.Should().NotBeNull("the view is narrower than the calendar");
        mine.CalendarData.RowOrderDefaults!.Should().BeEquivalentTo(FullOf(all), o => o.WithStrictOrdering(),
            "the published order is the unfiltered render's, group by group, in its order");
        mine.CalendarData.RowOrderDefaults["category-1"].Should().Contain(
            new[] { $"shift-{W.AlhutMorning}", $"shift-{W.AlhutEvening}", $"shift-{W.SharedTactical}" },
            "the hidden C is listed in the group, in its default place");
        mine.CalendarData.RowOrderDefaults[""].Should().StartWith(new[] { "category-1" })
            .And.Contain("category-other", "the groups Just mine dropped (the uncategorized rows) are in the category order");
    }

    [Fact]
    public async Task ByShift_Unfiltered_PublishesNothing()
    {
        await SeedAsync();
        await OneCategoryAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var all = await RunAsync(page.Model(W.Molecule1, W.Alhut, categories: Categories));

        all.CalendarData.RowOrderDefaults.Should().BeNull("every row is shown: the grid has nothing to add");
    }

    [Fact]
    public async Task ByShift_ATab_PublishesTheFullDefaultOrder()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var all = await RunAsync(page.Model(W.Molecule1, W.Alhut));
        page.Db.ChangeTracker.Clear();
        var tab = await RunAsync(page.Model(W.Molecule1, W.Alhut, tab: W.TabGeo));

        tab.CalendarData.Rows.Count.Should().BeLessThan(all.CalendarData.Rows.Count, "the Geo tab shows a selection of the calendar's shift types");
        tab.CalendarData.RowOrderDefaults.Should().NotBeNull();
        tab.CalendarData.RowOrderDefaults!.Should().BeEquivalentTo(FullOf(all), o => o.WithStrictOrdering(),
            "the rows the tab leaves out keep their default places in the published order");
    }

    [Fact]
    public async Task ByShift_ADeskHiddenType_PublishesTheFullDefaultOrder()
    {
        using (var control = new ShiftsPageKit(_world, W.Owner, deskHide: true))
        {
            var model = control.Model(W.Molecule1, W.Alhut);
            model.StartDate = D;
            model.EndDate = D.AddDays(6);
            model.CurrentUserId = W.Owner;
            await model.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);
            model.CalendarData.RowOrderDefaults.Should().BeNull("nothing is hidden yet");
        }
        _world.Db.DeskHiddenShiftTypes.Add(new DeskHiddenShiftType
        {
            CompanyId = W.Desk1, ShiftTypeId = W.SharedTactical, HiddenByUserId = W.Owner, HiddenAt = DateTime.UtcNow
        });
        _world.Db.SaveChanges();
        _world.Db.ChangeTracker.Clear();

        using var page = new ShiftsPageKit(_world, W.Owner, deskHide: true);
        var hidden = page.Model(W.Molecule1, W.Alhut);
        hidden.StartDate = D;
        hidden.EndDate = D.AddDays(6);
        hidden.CurrentUserId = W.Owner;
        await hidden.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);

        hidden.CalendarData.Rows.Select(r => r.Id).Should().NotContain($"shift-{W.SharedTactical}");
        hidden.CalendarData.RowOrderDefaults.Should().NotBeNull();
        hidden.CalendarData.RowOrderDefaults![""].Should().Contain($"shift-{W.SharedTactical}",
            "the hidden type keeps its default place: it reappears there in a week where it carries an assignment");
    }

    // ---- By Person ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ByPerson_JustMine_PublishesTheFullDefaultOrder_HiddenPeopleIncluded()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var all = await RunAsync(page.Model(W.Molecule1, W.Alhut, mode: "user"));
        page.Db.ChangeTracker.Clear();
        var mine = await RunAsync(page.Model(W.Molecule1, W.Alhut, mode: "user", justMine: true));

        all.CalendarData.Rows.Count.Should().BeGreaterThan(mine.CalendarData.Rows.Count, "Just mine shows only the viewer's row");
        mine.CalendarData.RowOrderDefaults.Should().NotBeNull();
        mine.CalendarData.RowOrderDefaults!.Should().BeEquivalentTo(FullOf(all), o => o.WithStrictOrdering(),
            "everybody the filter hides keeps their place in the published order");
    }

    [Fact]
    public async Task ByPerson_Unfiltered_PublishesNothing()
    {
        await SeedAsync();
        using var page = new ShiftsPageKit(_world, Viewer);

        var all = await RunAsync(page.Model(W.Molecule1, W.Alhut, mode: "user"));

        all.CalendarData.RowOrderDefaults.Should().BeNull();
    }
}
