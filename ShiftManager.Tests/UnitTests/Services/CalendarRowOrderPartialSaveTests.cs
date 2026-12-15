using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using ShiftManager.Data;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers; // SqliteDbContextFixture
using ShiftManager.ViewComponents;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-04 fix round 1, M-3 (controller decision D12): saving a row order from a filtered or partial view MERGES into the saved order.
///
/// <c>calendar-row-reorder.js</c> sends the rows that are in the DOM. With Just mine on (By Shift), a calendar tab selected, or a
/// distribution-list filter, that is a subset of the rows; the service used to replace the whole (user, context, group) order with
/// it, so one drag wiped the saved positions of every hidden row (they fell back to the default order). Now the hidden rows keep
/// their saved positions relative to each other: the sent rows take the slots the visible rows held in the saved order, in the order
/// they were sent; a sent row with no saved slot yet takes a new slot after the saved ones. A view that shows every saved row
/// gets exactly the order it sent.
///
/// Real SQLite (the unique index of the table takes part in the failure case).
/// </summary>
public class CalendarRowOrderPartialSaveTests
{
    private static CalendarRowOrderService NewSvc(AppDbContext db) => new(db);

    private static List<string> OrderOf(Dictionary<(string GroupId, string RowId), int> map, string group) =>
        map.Where(k => k.Key.GroupId == group).OrderBy(k => k.Value).Select(k => k.Key.RowId).ToList();

    [Fact]
    public async Task PartialSave_MovesOnlyTheVisibleRows_HiddenRowsKeepTheirRelativeOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "shifts:1:2:shift", "g", new[] { "a", "b", "c", "d", "e", "f" });

        // Just mine shows c and e only; the user drags e above c
        await svc.SaveOrderAsync(1, "shifts:1:2:shift", "g", new[] { "e", "c" });

        var order = OrderOf(await svc.GetOrderMapAsync(1, "shifts:1:2:shift"), "g");
        order.Should().Equal(new[] { "a", "b", "e", "d", "c", "f" },
            "e and c swap the two slots they held; a, b, d, f (hidden) keep their places relative to each other");
        order.Where(id => id is "a" or "b" or "d" or "f").Should().Equal(new[] { "a", "b", "d", "f" });
    }

    [Fact]
    public async Task PartialSave_NeverDropsAHiddenRow()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "b", "c", "d" });

        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "d" });

        var map = await svc.GetOrderMapAsync(1, "ctx");
        map.Keys.Select(k => k.Item2).Should().BeEquivalentTo(new[] { "a", "b", "c", "d" }, "the three hidden rows keep their saved positions");
    }

    [Fact]
    public async Task FullViewSave_StoresExactlyTheSentOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "b", "c" });

        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "c", "a", "b" });

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g").Should().Equal(new[] { "c", "a", "b" },
            "a view that shows every saved row gets exactly the order it sent (nothing is hidden, nothing to merge)");
    }

    [Fact]
    public async Task FullViewSave_WithANewRow_StoresExactlyTheSentOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "b", "c" });

        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "x", "c", "a", "b" });

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g").Should().Equal(new[] { "x", "c", "a", "b" });
    }

    [Fact]
    public async Task RowWithNoSavedSlot_TakesANewSlotAfterTheSavedOnes_InTheSentOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "b" });

        // the view shows c (never positioned) and b; c was dragged above b
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "c", "b" });

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g").Should().Equal(new[] { "a", "c", "b" },
            "the sent order c < b holds; hidden a stays first");
    }

    [Fact]
    public async Task AStaleSavedRow_KeepsItsSlot_AndTheVisibleRowsKeepTheSentOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "z", "b" });   // z has since been deleted from the calendar

        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "b", "a" });

        var order = OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g");
        order.Where(id => id != "z").Should().Equal(new[] { "b", "a" }, "what the user sees is the order that was sent");
    }

    [Fact]
    public async Task FirstSave_StoresTheSentOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "c", "a", "b" });

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g").Should().Equal(new[] { "c", "a", "b" });
    }

    [Fact]
    public async Task AfterAPartialSave_SortOrders_AreContiguousFromZero()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "b", "c", "d", "e" });

        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "d", "b" });

        var map = await svc.GetOrderMapAsync(1, "ctx");
        map.Values.OrderBy(v => v).Should().Equal(new[] { 0, 1, 2, 3, 4 });
    }

    [Fact]
    public async Task PartialSave_TouchesOnlyItsOwnUserContextAndGroup()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g1", new[] { "a", "b", "c" });
        await svc.SaveOrderAsync(1, "ctx", "g2", new[] { "a", "b", "c" });
        await svc.SaveOrderAsync(1, "other", "g1", new[] { "a", "b", "c" });
        await svc.SaveOrderAsync(2, "ctx", "g1", new[] { "a", "b", "c" });

        await svc.SaveOrderAsync(1, "ctx", "g1", new[] { "c", "a" });

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g1").Should().Equal(new[] { "c", "b", "a" });
        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g2").Should().Equal(new[] { "a", "b", "c" });
        OrderOf(await svc.GetOrderMapAsync(1, "other"), "g1").Should().Equal(new[] { "a", "b", "c" });
        OrderOf(await svc.GetOrderMapAsync(2, "ctx"), "g1").Should().Equal(new[] { "a", "b", "c" });
    }

    [Fact]
    public async Task CategoryOrder_PartialSave_MergesToo()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "", new[] { "category-1", "category-2", "category-3" });

        // a Tab or Just mine hides category-2's rows, so its header is not in the DOM
        await svc.SaveOrderAsync(1, "ctx", "", new[] { "category-3", "category-1" });

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "").Should().Equal(new[] { "category-3", "category-2", "category-1" });
    }

    [Fact]
    public async Task AFailedMergedInsert_PreservesTheExistingOrder()
    {
        // The merge is delete + insert in one transaction, as before: a send that violates the unique index (a duplicate row id)
        // must leave the user's order exactly as it was.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "b", "c" });

        await Assert.ThrowsAnyAsync<DbUpdateException>(() => svc.SaveOrderAsync(1, "ctx", "g", new[] { "a", "a" }));

        OrderOf(await svc.GetOrderMapAsync(1, "ctx"), "g").Should().Equal(new[] { "a", "b", "c" });
    }

    [Fact]
    public async Task HiddenRows_ComeBackWhereTheyWere_WhenTheFullViewIsDrawnAgain()
    {
        // End to end with the order the grid applies (CalendarOrderApplier): the Just mine drag must not have disturbed the rest.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, "shifts:1:2:shift", "g", new[] { "a", "b", "c", "d", "e", "f" });
        await svc.SaveOrderAsync(1, "shifts:1:2:shift", "g", new[] { "e", "c" });

        var rows = new[] { "a", "b", "c", "d", "e", "f" }.Select(id => new ExcelCalendarRow { Id = id, GroupId = "g" }).ToList();
        CalendarOrderApplier.Apply(rows, null, await svc.GetOrderMapAsync(1, "shifts:1:2:shift"));

        rows.Select(r => r.Id).Should().Equal(new[] { "a", "b", "e", "d", "c", "f" });
    }
}
