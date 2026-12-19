using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Admin.HomeTypes;
using ShiftManager.Resources;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Every event that changes a rotation (rule edit, rename, toggle, per-user override, assign) re-syncs the generated HOME rows
/// of the users on it and tells the open calendars, so the HOME cells and the hometype sub-label follow without a reload.
/// Real SQLite, real HomeTypeService; the page handlers are driven the way HomeTypesIdorTests drives them.
/// </summary>
public sealed class HomeRotationHooksTests : IDisposable
{
    private const int Caller = 100;
    private const int Molecule = 1;
    private const int Company = 1;
    private const string GrantKey = "ManageHomeTypes";

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private static readonly DateOnly Anchor = new(2026, 1, 5); // a Monday far in the past

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IGrantService> _grants = new();
    private readonly Mock<IShiftBroadcaster> _broadcaster = new();
    private int _emailSeq;

    public HomeRotationHooksTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A", DisplayName = "A" });
        _db.Molecules.Add(new Molecule { Id = Molecule, AreaId = 1, Name = "M1", DisplayName = "M1" });
        _db.Companies.Add(new Company { Id = Company, MoleculeId = Molecule, Name = "C1", DisplayName = "C1" });
        _db.SaveChanges();
        _grants.Setup(g => g.GetAccessibleMoleculeIdsForGrantAsync(Caller, GrantKey)).ReturnsAsync(new List<int> { Molecule });
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private IndexModel BuildModel()
    {
        var loc = new Mock<IStringLocalizer<SharedResources>>();
        loc.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        loc.Setup(l => l[It.IsAny<string>(), It.IsAny<object[]>()]).Returns<string, object[]>((k, a) => new LocalizedString(k, k + ":" + string.Join("|", a)));

        var service = new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance, _broadcaster.Object);
        var model = new IndexModel(_db, service, Mock.Of<ICompanyContext>(), NullLogger<IndexModel>.Instance, loc.Object, _grants.Object);
        var http = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity(new[] { new Claim(ClaimTypes.NameIdentifier, Caller.ToString()) }, "test")) };
        model.PageContext = new PageContext { HttpContext = http };
        model.TempData = new TempDataDictionary(http, Mock.Of<ITempDataProvider>());
        return model;
    }

    private HomeType AddHomeType(string name, DayOfWeek day)
    {
        var rule = new DerivedRotationRule(1, new List<DayOfWeek> { day }, new List<int> { 0 }, Anchor, null, null);
        var ht = new HomeType { CompanyId = Company, MoleculeId = Molecule, Name = name, IsActive = true, CreatedBy = Caller, DerivedRule = JsonSerializer.Serialize(rule) };
        _db.HomeTypes.Add(ht);
        _db.SaveChanges();
        return ht;
    }

    private AppUser AddUser(int homeTypeId)
    {
        var u = new AppUser { CompanyId = Company, Email = $"h{++_emailSeq}@example.test", DisplayName = $"H{_emailSeq}", HomeTypeId = homeTypeId };
        _db.Users.Add(u);
        _db.SaveChanges();
        return u;
    }

    private async Task<HomeTypeService> SyncedAsync(HomeType ht, params AppUser[] users)
    {
        var service = new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance, _broadcaster.Object);
        foreach (var u in users)
            await service.SyncUserHomeAsync(u.Id, Caller);
        _broadcaster.Invocations.Clear();
        return service;
    }

    private async Task<List<(DateOnly Date, int? Stamp)>> HomeRowsAsync(int userId)
    {
        var raw = await _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.UserId == userId)
            .Select(a => new { a.ShiftInstance.WorkDate, a.GeneratedByHomeTypeId })
            .ToListAsync();
        return raw.Select(r => (r.WorkDate, r.GeneratedByHomeTypeId)).OrderBy(r => r.WorkDate).ToList();
    }

    private static void SetRule(IndexModel model, DayOfWeek day)
    {
        model.RuleCycleWeeks = 1;
        model.RuleHomeDays = new List<DayOfWeek> { day };
        model.RuleWeekOffsets = new List<int> { 0 };
        model.RuleAnchor = Anchor;
    }

    // ---------------------------------------------------------------- edit

    [Fact]
    public async Task EditRule_ResyncsEveryAssignedUser()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var one = AddUser(a.Id);
        var two = AddUser(a.Id);
        await SyncedAsync(a, one, two);

        var model = BuildModel();
        model.EditId = a.Id;
        model.EditName = "A";
        SetRule(model, DayOfWeek.Monday);
        var result = await model.OnPostEditAsync();

        result.Should().BeOfType<RedirectToPageResult>();
        foreach (var u in new[] { one, two })
        {
            var rows = await HomeRowsAsync(u.Id);
            rows.Should().NotBeEmpty().And.OnlyContain(r => r.Date.DayOfWeek == DayOfWeek.Monday && r.Stamp == a.Id);
        }
        model.TempData["SuccessMessage"].Should().BeOfType<string>().Which.Should().Contain("HomeTypes_SyncSummary");
    }

    [Fact]
    public async Task EditNameOnly_StillBroadcastsSoSubLabelsRefresh()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await SyncedAsync(a, u);

        var model = BuildModel();
        model.EditId = a.Id;
        model.EditName = "A renamed";
        SetRule(model, DayOfWeek.Sunday); // same rule: no HOME row changes
        await model.OnPostEditAsync();

        _broadcaster.Verify(b => b.NotifyPersonAsync(u.Id, It.IsAny<DateOnly>(), ShiftChange.Updated), Times.Once);
        _broadcaster.Verify(b => b.NotifyCompanyCalendarsAsync(Company, ShiftChange.Updated), Times.Once);
    }

    [Fact]
    public async Task EditNameOnly_DoesNotReAddADayThePersonDeletedByHand_M3()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await SyncedAsync(a, u);
        var before = await HomeRowsAsync(u.Id);
        before.Should().HaveCountGreaterThan(2);
        var deletedDay = before[1].Date;
        var doomed = await _db.ShiftAssignments.IgnoreQueryFilters()
            .Where(x => x.UserId == u.Id && x.ShiftInstance.WorkDate == deletedDay).ToListAsync();
        _db.ShiftAssignments.RemoveRange(doomed);
        await _db.SaveChangesAsync();

        var model = BuildModel();
        model.EditId = a.Id;
        model.EditName = "A renamed";
        SetRule(model, DayOfWeek.Sunday); // same rule: only the name changes
        await model.OnPostEditAsync();

        var after = await HomeRowsAsync(u.Id);
        after.Select(r => r.Date).Should().NotContain(deletedDay, "a rename must not bring back a day the person removed by hand");
        after.Should().HaveCount(before.Count - 1);
        model.TempData["SuccessMessage"].Should().BeOfType<string>().Which.Should().NotContain("HomeTypes_SyncSummary");
    }

    [Fact]
    public async Task EditNameOnly_SavesTheName_AndDoesNotRaiseTheRegenerateBanner_M3()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await SyncedAsync(a, u);
        DateTime updatedBefore, generatedBefore;
        using (var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options))
        {
            var row = await db.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == a.Id);
            updatedBefore = row.UpdatedAt;
            generatedBefore = row.LastGeneratedAt!.Value;
        }

        var model = BuildModel();
        model.EditId = a.Id;
        model.EditName = "A renamed";
        SetRule(model, DayOfWeek.Sunday);
        await model.OnPostEditAsync();

        using var after = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        var ht = await after.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == a.Id);
        ht.Name.Should().Be("A renamed");
        ht.UpdatedAt.Should().Be(updatedBefore, "no row changed, so nothing needs regenerating");
        ht.LastGeneratedAt.Should().Be(generatedBefore);
    }

    [Fact]
    public async Task EditWithAStoredLegacyPattern_StillResyncs_AndDropsThePattern_M3()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        a.PatternJson = "[\"2026-01-04\"]";
        await _db.SaveChangesAsync();
        await SyncedAsync(a, u);

        var model = BuildModel();
        model.EditId = a.Id;
        model.EditName = "A";
        SetRule(model, DayOfWeek.Sunday);
        await model.OnPostEditAsync();

        using var after = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        (await after.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == a.Id)).PatternJson.Should().BeNull();
        model.TempData["SuccessMessage"].Should().BeOfType<string>().Which.Should().Contain("HomeTypes_SyncSummary");
    }

    [Fact]
    public async Task EditRule_ClearsTheRegenerateBanner()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        AddUser(a.Id);

        var model = BuildModel();
        model.EditId = a.Id;
        model.EditName = "A";
        SetRule(model, DayOfWeek.Monday);
        await model.OnPostEditAsync();

        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        var ht = await db.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == a.Id);
        ht.LastGeneratedAt.Should().NotBeNull();
        ht.LastGeneratedAt.Should().BeOnOrAfter(ht.UpdatedAt, "the page must not show 'needs regenerate' right after the sync did the work");
    }

    // ---------------------------------------------------------------- toggle

    [Fact]
    public async Task ToggleInactive_RemovesStampedFutureRows_ToggleActive_RegeneratesThem()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await SyncedAsync(a, u);
        (await HomeRowsAsync(u.Id)).Should().NotBeEmpty();

        await BuildModel().OnPostToggleActiveAsync(a.Id);
        (await HomeRowsAsync(u.Id)).Should().BeEmpty("a deactivated rotation behaves as none");

        await BuildModel().OnPostToggleActiveAsync(a.Id);
        (await HomeRowsAsync(u.Id)).Should().NotBeEmpty().And.OnlyContain(r => r.Stamp == a.Id);
    }

    // ---------------------------------------------------------------- override

    [Fact]
    public async Task SaveOverride_ResyncsThatUser_AndOnlyThatUser()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var mine = AddUser(a.Id);
        var other = AddUser(a.Id);
        await SyncedAsync(a, mine, other);
        var otherBefore = (await HomeRowsAsync(other.Id)).Select(r => r.Date).ToList();
        var chosen = Today.AddDays(10);

        var result = await BuildModel().OnPostSaveOverrideAsync(new IndexModel.OverrideRequest(mine.Id, a.Id, new List<string> { chosen.ToString("yyyy-MM-dd") }));

        result.Should().BeOfType<JsonResult>();
        (await HomeRowsAsync(mine.Id)).Select(r => r.Date).Should().Equal(new[] { chosen }, "the override pattern replaces the weekly rule for this user");
        (await HomeRowsAsync(other.Id)).Select(r => r.Date).Should().Equal(otherBefore);
    }

    // ---------------------------------------------------------------- assign / unassign

    [Fact]
    public async Task Assign_GeneratesTheDays_AndClearsTheRegenerateBanner()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = new AppUser { CompanyId = Company, Email = "fresh@example.test", DisplayName = "Fresh" };
        _db.Users.Add(u);
        _db.SaveChanges();

        var model = BuildModel();
        model.AssignHomeTypeId = a.Id;
        model.AssignUserIds = u.Id.ToString();
        await model.OnPostAssignUsersAsync();

        (await HomeRowsAsync(u.Id)).Should().NotBeEmpty().And.OnlyContain(r => r.Stamp == a.Id);
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        var ht = await db.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == a.Id);
        ht.LastGeneratedAt.Should().NotBeNull();
        ht.LastGeneratedAt.Should().BeOnOrAfter(ht.UpdatedAt);
    }

    [Fact]
    public async Task Unassign_RemovesTheRotationDays_AndClearsTheHomeType()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await SyncedAsync(a, u);

        var model = BuildModel();
        model.UnassignHomeTypeId = a.Id;
        model.UnassignUserId = u.Id;
        await model.OnPostUnassignUserAsync();

        (await HomeRowsAsync(u.Id)).Should().BeEmpty();
        (await _db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == u.Id)).HomeTypeId.Should().BeNull();
    }
}
