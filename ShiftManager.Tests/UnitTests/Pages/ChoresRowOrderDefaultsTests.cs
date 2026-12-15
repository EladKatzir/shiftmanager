using FluentAssertions;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ShiftManager.Pages.Calendar;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using Xunit;
using H = ShiftManager.Tests.Helpers.AnnotationEndpointHarness;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// PT-04 fix round 2, F-A (D23), Chores: the By Person Chores grid has the same Just mine narrowing as the Shifts By Person grid (the
/// viewer's row only), so its first category reorder with nothing stored would push the categories the filter hides to the end. Like
/// Shifts, a narrowed Chores view publishes the full default order of every group on the grid; a full view publishes nothing.
/// The page runs for real (<see cref="ChoresPageKit"/>, real SQLite); "the full default order" is what the same page builds with no
/// Just mine.
/// </summary>
public sealed class ChoresRowOrderDefaultsTests : IAsyncLifetime
{
    private H _h = null!;
    private W World => _h.World;

    public async Task InitializeAsync() => _h = await H.CreateAsync();

    public Task DisposeAsync()
    {
        _h.Dispose();
        return Task.CompletedTask;
    }

    private static async Task<ChoresModel> RunAsync(ChoresModel model)
    {
        (await model.OnGetAsync()).Should().BeOfType<PageResult>("the Chores page renders");
        return model;
    }

    [Fact]
    public async Task JustMine_PublishesTheFullDefaultOrder_HiddenPeopleAndCategoriesIncluded()
    {
        using var page = new ChoresPageKit(World, W.PMoleculeAdmin);

        var all = await RunAsync(page.Model(W.Molecule1));
        page.Db.ChangeTracker.Clear();
        var minePage = page.Model(W.Molecule1);
        minePage.JustMine = true;
        var mine = await RunAsync(minePage);

        all.CalendarData.Rows.Count.Should().BeGreaterThan(1, "the fixture molecule has several chore participants");
        mine.CalendarData.Rows.Count.Should().BeLessThan(all.CalendarData.Rows.Count, "Just mine narrows the grid");
        mine.CalendarData.RowOrderDefaults.Should().NotBeNull();
        mine.CalendarData.RowOrderDefaults!.Should().BeEquivalentTo(
            CalendarRowOrderDefaults.From(all.CalendarData.Rows, all.CalendarData.Groups), o => o.WithStrictOrdering(),
            "everybody and every group the filter hides keeps its place in the published order");
    }

    [Fact]
    public async Task Unfiltered_PublishesNothing()
    {
        using var page = new ChoresPageKit(World, W.PMoleculeAdmin);

        var all = await RunAsync(page.Model(W.Molecule1));

        all.CalendarData.RowOrderDefaults.Should().BeNull("every row is shown: the grid has nothing to add");
    }
}
