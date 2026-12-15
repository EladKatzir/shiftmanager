using System.Security.Claims;
using System.Text;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Pages.Api.Calendar;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers; // SqliteDbContextFixture
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-04 fix round 2, F-A (controller decision D23): the FIRST reorder of a user who has no stored order yet, made from a PARTIAL view
/// (Just mine, a calendar tab, a hidden shift type), must not push the rows the view hides to the end.
///
/// D12 (round 1) merges a partial save into the saved order, so hidden rows keep their slots - but with NOTHING saved yet there is no
/// order to merge into: <c>MergeOrder</c> returned just the sent rows, the hidden rows got no stored position, and the grid sorts
/// positioned rows first (CalendarOrderApplier), so on the next render every hidden row had jumped to the end (browser check lane 3:
/// shift-62 between shift-61 and shift-60 ended last after one drag of shift-60 under Just mine).
///
/// Now the page publishes the group's full DEFAULT order (all rows, shown or not) and the client sends it with the save. When nothing
/// is stored for the namespace yet, the service seeds the merge with it: the stored order is the full default order with only the
/// moved visible rows changed. A stored order always wins; a client that sends no default order behaves as before.
///
/// Real SQLite (the unique index of the table takes part in the failure case).
/// </summary>
public class CalendarRowOrderFirstSaveTests
{
    private const string Ctx = "shifts:1:2:shift";

    private static CalendarRowOrderService NewSvc(ShiftManager.Data.AppDbContext db) => new(db);

    private static List<string> OrderOf(Dictionary<(string GroupId, string RowId), int> map, string group) =>
        map.Where(k => k.Key.GroupId == group).OrderBy(k => k.Value).Select(k => k.Key.RowId).ToList();

    [Fact]
    public async Task FirstSave_FromAPartialView_StoresTheFullDefaultOrder_OnlyTheMovedRowChanges()
    {
        // The browser repro: default order 61, 62, 60; Just mine hides 62; the visible 60 is dragged above 61.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        await svc.SaveOrderAsync(1, Ctx, "category-2",
            new[] { "shift-60", "shift-61" },
            defaultOrder: new[] { "shift-61", "shift-62", "shift-60" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "category-2").Should().Equal(
            new[] { "shift-60", "shift-62", "shift-61" },
            "the hidden shift-62 keeps the middle slot it has in the default order; the two visible rows swap theirs");
    }

    [Fact]
    public async Task FirstSave_HiddenRowsAtTheEdges_KeepTheirDefaultSlots()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        // b and d are visible, a / c / e are hidden; d is dragged above b
        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "d", "b" }, defaultOrder: new[] { "a", "b", "c", "d", "e" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "g").Should().Equal(new[] { "a", "d", "c", "b", "e" });
    }

    [Fact]
    public async Task FirstSave_FromAFullView_StoresExactlyTheSentOrder()
    {
        // Nothing is hidden: the default order holds the sent rows and nothing else, so the sent order is the result.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "c", "a", "b" }, defaultOrder: new[] { "a", "b", "c" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "g").Should().Equal(new[] { "c", "a", "b" });
    }

    [Fact]
    public async Task FirstSave_WithoutADefaultOrder_StoresTheSentRowsOnly_AsBefore()
    {
        // A client that predates the default order (or a page that publishes none): the merge has nothing to seed from.
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "e", "c" });
        await svc.SaveOrderAsync(1, Ctx, "h", new[] { "y", "x" }, defaultOrder: null);
        await svc.SaveOrderAsync(1, Ctx, "i", new[] { "q", "p" }, defaultOrder: Array.Empty<string>());

        var map = await svc.GetOrderMapAsync(1, Ctx);
        OrderOf(map, "g").Should().Equal(new[] { "e", "c" });
        OrderOf(map, "h").Should().Equal(new[] { "y", "x" });
        OrderOf(map, "i").Should().Equal(new[] { "q", "p" }, "an empty default order seeds nothing");
    }

    [Fact]
    public async Task AStoredOrder_Wins_TheDefaultOrderIsNotUsed()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "x", "y", "z" });

        // the default order says z, y, x - but the user has an order of their own: it is the one that is merged into
        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "y", "x" }, defaultOrder: new[] { "z", "y", "x" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "g").Should().Equal(new[] { "y", "x", "z" },
            "the visible rows swap their stored slots; z keeps its stored slot, the default order is ignored");
    }

    [Fact]
    public async Task FirstSave_ASentRowMissingFromTheDefaultOrder_TakesANewSlotAtTheEnd()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        // c is new (not in the default order): visible slots are a's slot and a new one after the seeded rows
        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "c", "a" }, defaultOrder: new[] { "a", "b" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "g").Should().Equal(new[] { "c", "b", "a" });
    }

    [Fact]
    public async Task FirstSave_ADefaultOrderWithRepeatedOrEmptyIds_IsReadOnce()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        // a mirrored row (the same person under two categories) repeats in a flat list; the unique index must never see it twice
        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "c", "a" }, defaultOrder: new[] { "a", "b", "a", "", "c" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "g").Should().Equal(new[] { "c", "b", "a" },
            "the first occurrence of an id counts, an empty id is skipped");
    }

    [Fact]
    public async Task FirstSave_OfTheCategoryNamespace_SeedsTheFullCategoryOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        // Just mine shows category-1 and category-other; category-2 is hidden between them. "Other" is dragged above category 1.
        await svc.SaveOrderAsync(1, Ctx, "",
            new[] { "category-other", "category-1" },
            defaultOrder: new[] { "category-1", "category-2", "category-other" });

        OrderOf(await svc.GetOrderMapAsync(1, Ctx), "").Should().Equal(new[] { "category-other", "category-2", "category-1" });
    }

    [Fact]
    public async Task FirstSave_SeedsOnlyItsOwnNamespace_AndOnlyItsOwnUser()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);
        await svc.SaveOrderAsync(1, Ctx, "other-group", new[] { "o1", "o2" });
        await svc.SaveOrderAsync(2, Ctx, "g", new[] { "u2" });

        await svc.SaveOrderAsync(1, Ctx, "g", new[] { "b", "a" }, defaultOrder: new[] { "a", "m", "b" });

        var mine = await svc.GetOrderMapAsync(1, Ctx);
        OrderOf(mine, "g").Should().Equal(new[] { "b", "m", "a" });
        OrderOf(mine, "other-group").Should().Equal(new[] { "o1", "o2" }, "another namespace of the same user is untouched");
        OrderOf(await svc.GetOrderMapAsync(2, Ctx), "g").Should().Equal(new[] { "u2" }, "another user's order is untouched");
    }

    [Fact]
    public async Task FirstSave_IsAtomic_AFailedInsertLeavesNothingBehind()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var svc = NewSvc(f.Db);

        // a repeated sent id breaks the unique index; the seeded rows must not be left half written
        var act = () => svc.SaveOrderAsync(1, Ctx, "g", new[] { "x", "x" }, defaultOrder: new[] { "a", "x" });

        await act.Should().ThrowAsync<Exception>();
        (await svc.GetOrderMapAsync(1, Ctx)).Should().BeEmpty();
    }
}

/// <summary>
/// F-A (D23), the endpoint: <c>POST /Api/Calendar/SaveRowOrder</c> takes the optional <c>defaultOrder</c> the client sends from the page's
/// published default order, validates it like the sent ids, and hands it to the service.
/// </summary>
public class SaveRowOrderDefaultOrderEndpointTests
{
    private const string Ctx = "shifts:1:2:shift";

    private static (SaveRowOrderModel Page, CalendarRowOrderService Svc) Build(ShiftManager.Data.AppDbContext db, string json)
    {
        var svc = new CalendarRowOrderService(db);
        var page = new SaveRowOrderModel(svc, Mock.Of<IAuditLogService>(), NullLogger<SaveRowOrderModel>.Instance);
        var http = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, "7") }, "test"))
        };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        page.PageContext = new PageContext { HttpContext = http };
        return (page, svc);
    }

    private static List<string> OrderOf(Dictionary<(string GroupId, string RowId), int> map, string group) =>
        map.Where(k => k.Key.GroupId == group).OrderBy(k => k.Value).Select(k => k.Key.RowId).ToList();

    private static int? StatusOf(IActionResult result) => result.Should().BeOfType<JsonResult>().Subject.StatusCode;

    [Fact]
    public async Task Post_WithADefaultOrder_FirstSaveStoresTheFullDefaultOrder()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (page, svc) = Build(f.Db,
            "{\"contextKey\":\"" + Ctx + "\",\"groupId\":\"category-2\",\"itemIds\":[\"shift-60\",\"shift-61\"],"
            + "\"defaultOrder\":[\"shift-61\",\"shift-62\",\"shift-60\"]}");

        var result = await page.OnPostAsync();

        StatusOf(result).Should().BeNull("a successful save answers 200");
        OrderOf(await svc.GetOrderMapAsync(7, Ctx), "category-2").Should().Equal(new[] { "shift-60", "shift-62", "shift-61" });
    }

    [Fact]
    public async Task Post_WithoutADefaultOrder_StillSavesTheSentRows()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (page, svc) = Build(f.Db,
            "{\"contextKey\":\"" + Ctx + "\",\"groupId\":\"g\",\"itemIds\":[\"b\",\"a\"]}");

        var result = await page.OnPostAsync();

        StatusOf(result).Should().BeNull();
        OrderOf(await svc.GetOrderMapAsync(7, Ctx), "g").Should().Equal(new[] { "b", "a" });
    }

    [Theory]
    [InlineData("[\"a\",\"\",\"b\"]")]                                   // an empty id
    [InlineData("[\"a\",null]")]                                         // a null id
    [InlineData("[\"a\",\"0123456789012345678901234567890123456789012345678901234567890123456789\"]")] // 70 chars: over the 64 limit
    public async Task Post_ADefaultOrderWithAnInvalidId_Answers400_AndStoresNothing(string defaultOrder)
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var (page, svc) = Build(f.Db,
            "{\"contextKey\":\"" + Ctx + "\",\"groupId\":\"g\",\"itemIds\":[\"b\",\"a\"],\"defaultOrder\":" + defaultOrder + "}");

        var result = await page.OnPostAsync();

        StatusOf(result).Should().Be(400);
        (await svc.GetOrderMapAsync(7, Ctx)).Should().BeEmpty();
    }

    [Fact]
    public async Task Post_ADefaultOrderOfTooManyIds_Answers400_AndStoresNothing()
    {
        await using var f = await SqliteDbContextFixture.CreateAsync();
        var many = string.Join(",", Enumerable.Range(0, 2001).Select(i => "\"r" + i + "\""));
        var (page, svc) = Build(f.Db,
            "{\"contextKey\":\"" + Ctx + "\",\"groupId\":\"g\",\"itemIds\":[\"r1\",\"r0\"],\"defaultOrder\":[" + many + "]}");

        var result = await page.OnPostAsync();

        StatusOf(result).Should().Be(400);
        (await svc.GetOrderMapAsync(7, Ctx)).Should().BeEmpty();
    }
}
