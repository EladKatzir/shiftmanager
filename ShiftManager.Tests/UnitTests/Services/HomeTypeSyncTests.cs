using System.Text.Json;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// Auto home sync: a user's HOME rows follow their hometype. Generated rows are stamped with
/// <see cref="ShiftAssignment.GeneratedByHomeTypeId"/>; only stamped FUTURE rows are ever removed, so a manual HOME row, a
/// vacation/After row, a row from before the stamp existed and every past row survive a hometype change. Real SQLite,
/// the fixture shape of HomeTypeServiceTests.
/// </summary>
public sealed class HomeTypeSyncTests : IDisposable
{
    private const int MoleculeOne = 1;
    private const int MoleculeTwo = 2;
    private const int CompanyOne = 1;
    private const int CompanyTwo = 2;

    private static readonly DateOnly Today = DateOnly.FromDateTime(DateTime.Today);
    private static readonly DateOnly HorizonEnd = Today.AddMonths(HomeTypeService.HorizonMonths);
    private static readonly DateOnly Monday = new(2026, 1, 5); // a Monday far in the past: the rule's week-1 anchor

    private readonly SqliteConnection _conn;
    private readonly AppDbContext _db;
    private readonly Mock<IShiftBroadcaster> _broadcaster = new();
    private readonly HomeTypeService _service;
    private int _emailSeq;

    public HomeTypeSyncTests()
    {
        _conn = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _conn.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        _service = new HomeTypeService(_db, NullLogger<HomeTypeService>.Instance, _broadcaster.Object);

        _db.Areas.Add(new Area { Id = 1, ProjectId = 1, Name = "A1", DisplayName = "A1" });
        _db.Molecules.AddRange(
            new Molecule { Id = MoleculeOne, AreaId = 1, Name = "M1", DisplayName = "M1" },
            new Molecule { Id = MoleculeTwo, AreaId = 1, Name = "M2", DisplayName = "M2" });
        _db.Companies.AddRange(
            new Company { Id = CompanyOne, MoleculeId = MoleculeOne, Name = "C1", DisplayName = "C1" },
            new Company { Id = CompanyTwo, MoleculeId = MoleculeTwo, Name = "C2", DisplayName = "C2" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    // ---------------------------------------------------------------- helpers

    private static DateOnly Next(DayOfWeek day, int weeksAhead = 0, DateOnly? from = null)
    {
        var start = from ?? Today;
        return start.AddDays(((int)day - (int)start.DayOfWeek + 7) % 7 + 7 * weeksAhead);
    }

    private static int CountDays(DayOfWeek day, DateOnly from, DateOnly to)
    {
        var n = 0;
        for (var d = from; d <= to; d = d.AddDays(1))
            if (d.DayOfWeek == day) n++;
        return n;
    }

    private HomeType AddHomeType(string name, DayOfWeek homeDay, int companyId = CompanyOne, int moleculeId = MoleculeOne, bool active = true)
    {
        var rule = new DerivedRotationRule(1, new List<DayOfWeek> { homeDay }, new List<int> { 0 }, Monday, null, null);
        var ht = new HomeType
        {
            CompanyId = companyId,
            MoleculeId = moleculeId,
            Name = name,
            IsActive = active,
            CreatedBy = 1,
            DerivedRule = JsonSerializer.Serialize(rule)
        };
        _db.HomeTypes.Add(ht);
        _db.SaveChanges();
        return ht;
    }

    private AppUser AddUser(int? homeTypeId, int companyId = CompanyOne, bool active = true)
    {
        var u = new AppUser { CompanyId = companyId, Email = $"u{++_emailSeq}@example.test", DisplayName = $"U{_emailSeq}", HomeTypeId = homeTypeId, IsActive = active };
        _db.Users.Add(u);
        _db.SaveChanges();
        return u;
    }

    private ShiftType EnsureType(string key)
    {
        var st = _db.ShiftTypes.IgnoreQueryFilters().FirstOrDefault(t => t.Key == key && t.MoleculeId == MoleculeOne);
        if (st != null) return st;
        st = new ShiftType { Key = key, MoleculeId = MoleculeOne, Scope = ShiftScope.Molecule, Start = new TimeOnly(0, 0), End = new TimeOnly(23, 59), NameEn = key, NameHe = key, RowColor = "#F8E7B1" };
        _db.ShiftTypes.Add(st);
        _db.SaveChanges();
        return st;
    }

    private int AddRow(AppUser user, DateOnly day, string key = ShiftType.KEY_HOME, int? stampedBy = null, int? timeOffId = null)
    {
        var st = EnsureType(key);
        var inst = _db.ShiftInstances.IgnoreQueryFilters().FirstOrDefault(i => i.ShiftTypeId == st.Id && i.WorkDate == day);
        if (inst == null)
        {
            inst = new ShiftInstance { ShiftTypeId = st.Id, CompanyId = CompanyOne, WorkDate = day, StaffingRequired = 99 };
            _db.ShiftInstances.Add(inst);
            _db.SaveChanges();
        }
        var row = new ShiftAssignment { CompanyId = user.CompanyId, ShiftInstanceId = inst.Id, UserId = user.Id, GeneratedByHomeTypeId = stampedBy, SourceTimeOffRequestId = timeOffId };
        _db.ShiftAssignments.Add(row);
        _db.SaveChanges();
        return row.Id;
    }

    private sealed record Row(int Id, DateOnly Date, int? Stamp, string Key);

    private async Task<List<Row>> RowsAsync(int userId)
    {
        var raw = await _db.ShiftAssignments.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.UserId == userId)
            .Select(a => new { a.Id, a.ShiftInstance.WorkDate, a.GeneratedByHomeTypeId, a.ShiftInstance.ShiftType.Key })
            .ToListAsync();
        return raw.Select(r => new Row(r.Id, r.WorkDate, r.GeneratedByHomeTypeId, r.Key)).OrderBy(r => r.Date).ToList();
    }

    private async Task<AppUser> ReloadUserAsync(int userId)
    {
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        return await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == userId);
    }

    private void SetHomeType(AppUser user, int? homeTypeId)
    {
        _db.Users.IgnoreQueryFilters().Single(u => u.Id == user.Id).HomeTypeId = homeTypeId;
        _db.SaveChanges();
    }

    // ---------------------------------------------------------------- stamping

    [Fact]
    public async Task Generate_StampsEveryCreatedRow_WithTheHomeTypeId()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);

        var result = await _service.GenerateHomeShiftsAsync(a.Id, Today, Today.AddDays(28), new List<int> { u.Id }, 1);

        result.Created.Should().BeGreaterThan(0);
        var rows = await RowsAsync(u.Id);
        rows.Should().HaveCount(result.Created);
        rows.Should().OnlyContain(r => r.Stamp == a.Id, "a generated row must be provably ours");
    }

    // ---------------------------------------------------------------- sync

    [Fact]
    public async Task Sync_ChangingHomeType_RemovesOldStampedFutureRows_KeepsManualPastAndTimeOffRows_AndCreatesNewStampedRows()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var b = AddHomeType("B", DayOfWeek.Monday);
        var u = AddUser(a.Id);
        await _service.SyncUserHomeAsync(u.Id, 1);
        var oldStamped = (await RowsAsync(u.Id)).Where(r => r.Stamp == a.Id).Select(r => r.Id).ToList();
        oldStamped.Should().NotBeEmpty();

        var pastStamped = AddRow(u, Next(DayOfWeek.Sunday, from: Today.AddDays(-30)), stampedBy: a.Id);
        var manualFuture = AddRow(u, Next(DayOfWeek.Wednesday, 1));
        var vacation = AddRow(u, Next(DayOfWeek.Thursday, 1), timeOffId: 999);

        SetHomeType(u, b.Id);
        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Removed.Should().Be(oldStamped.Count);
        result.Created.Should().Be(CountDays(DayOfWeek.Monday, Today, HorizonEnd));
        var rows = await RowsAsync(u.Id);
        rows.Select(r => r.Id).Should().NotContain(oldStamped);
        rows.Select(r => r.Id).Should().Contain(new[] { pastStamped, manualFuture, vacation });
        var fresh = rows.Where(r => r.Stamp == b.Id).ToList();
        fresh.Should().NotBeEmpty().And.OnlyContain(r => r.Date.DayOfWeek == DayOfWeek.Monday && r.Date >= Today);
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().Be(HorizonEnd);
    }

    [Fact]
    public async Task Sync_NullHomeType_RemovesStampedFutureRows_AndClearsHomeGeneratedThrough()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await _service.SyncUserHomeAsync(u.Id, 1);
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().NotBeNull();

        SetHomeType(u, null);
        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Removed.Should().BeGreaterThan(0);
        result.Created.Should().Be(0);
        (await RowsAsync(u.Id)).Should().BeEmpty();
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().BeNull();
    }

    [Fact]
    public async Task Sync_InactiveHomeType_BehavesAsNone()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await _service.SyncUserHomeAsync(u.Id, 1);

        _db.HomeTypes.IgnoreQueryFilters().Single(h => h.Id == a.Id).IsActive = false;
        _db.SaveChanges();
        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Removed.Should().BeGreaterThan(0);
        result.Created.Should().Be(0);
        (await RowsAsync(u.Id)).Should().BeEmpty();
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().BeNull();
    }

    [Fact]
    public async Task Sync_HomeTypeThatNoLongerExists_BehavesAsNone_AndDoesNotThrow()
    {
        var u = AddUser(9999);

        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Created.Should().Be(0);
        (await RowsAsync(u.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Sync_HomeTypeOfAnotherMolecule_GeneratesNothing()
    {
        var foreign = AddHomeType("Foreign", DayOfWeek.Sunday, CompanyTwo, MoleculeTwo);
        var u = AddUser(foreign.Id, CompanyOne);

        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Created.Should().Be(0);
        (await RowsAsync(u.Id)).Should().BeEmpty();
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().BeNull();
    }

    [Theory]
    [InlineData("{\"marker\":1}")]
    [InlineData("{\"CycleWeeks\":0,\"HomeDays\":[0],\"WeekOffsets\":[0]}")]
    [InlineData("not json at all")]
    public async Task Sync_HomeTypeWithAMalformedRule_GeneratesNothing_AndDoesNotThrow(string rule)
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        a.DerivedRule = rule;
        _db.SaveChanges();
        var u = AddUser(a.Id);

        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Created.Should().Be(0);
        (await RowsAsync(u.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task Sync_LegacyUnstampedHomeRow_IsTreatedAsManual()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var sunday = Next(DayOfWeek.Sunday, 1);
        var legacy = AddRow(u, sunday); // a HOME row from before the stamp existed

        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        var onThatDay = (await RowsAsync(u.Id)).Where(r => r.Date == sunday).ToList();
        onThatDay.Should().ContainSingle("the day is skipped, not duplicated").Which.Id.Should().Be(legacy);
        onThatDay[0].Stamp.Should().BeNull("a row we cannot prove we made is never claimed");
        result.Skipped.Should().BeGreaterThanOrEqualTo(1);
    }

    [Fact]
    public async Task Sync_DayWithRealShiftOrChore_IsSkippedAndReportedAsConflict()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var shiftDay = Next(DayOfWeek.Sunday, 1);
        var choreDay = Next(DayOfWeek.Sunday, 2);
        AddRow(u, shiftDay, "MORNING");
        _db.Chores.Add(new Chore { CompanyId = CompanyOne, MoleculeId = MoleculeOne, UserId = u.Id, Date = choreDay, Title = "Kitchen", WeightMinutes = 60, CreatedBy = u.Id, CreatedAt = DateTime.UtcNow });
        _db.SaveChanges();

        var result = await _service.SyncUserHomeAsync(u.Id, 1);

        result.Conflicts.Should().HaveCount(2);
        result.Conflicts.Select(c => c.Reason).Should().BeEquivalentTo(new[] { "Has shift assignment", "Has chore" });
        var homeDays = (await RowsAsync(u.Id)).Where(r => r.Key == ShiftType.KEY_HOME).Select(r => r.Date).ToList();
        homeDays.Should().NotContain(new[] { shiftDay, choreDay });
        result.Created.Should().Be(CountDays(DayOfWeek.Sunday, Today, HorizonEnd) - 2);
    }

    [Fact]
    public async Task Sync_NeverTouchesAnotherUsersRows()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var b = AddHomeType("B", DayOfWeek.Monday);
        var mine = AddUser(a.Id);
        var other = AddUser(a.Id);
        await _service.SyncUserHomeAsync(other.Id, 1);
        var otherBefore = (await RowsAsync(other.Id)).Select(r => r.Id).ToList();

        SetHomeType(mine, b.Id);
        await _service.SyncUserHomeAsync(mine.Id, 1);

        (await RowsAsync(other.Id)).Select(r => r.Id).Should().Equal(otherBefore);
    }

    [Fact]
    public async Task Sync_UnknownUser_ReturnsAnEmptyResult()
    {
        var result = await _service.SyncUserHomeAsync(424242, 1);

        result.Should().BeEquivalentTo(new HomeSyncResult(0, 0, 0, new List<GenerationConflict>()));
    }

    [Fact]
    public async Task Sync_AlwaysBroadcasts_EvenWhenNoRowChanged()
    {
        var u = AddUser(null); // no hometype, no rows: nothing to change, yet the sub-label may have changed

        await _service.SyncUserHomeAsync(u.Id, 1);

        _broadcaster.Verify(b => b.NotifyPersonAsync(u.Id, It.IsAny<DateOnly>(), ShiftChange.Updated), Times.Once);
        _broadcaster.Verify(b => b.NotifyCompanyCalendarsAsync(CompanyOne, ShiftChange.Updated), Times.Once);
    }

    [Fact]
    public async Task Sync_StampsTheHomeTypesLastGeneratedAt_SoTheRegenerateBannerClears()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        _db.HomeTypes.IgnoreQueryFilters().Single(h => h.Id == a.Id).LastGeneratedAt.Should().BeNull();

        await _service.SyncUserHomeAsync(u.Id, 1);

        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_conn).Options);
        var ht = await db.HomeTypes.IgnoreQueryFilters().SingleAsync(h => h.Id == a.Id);
        ht.LastGeneratedAt.Should().NotBeNull();
        ht.LastGeneratedAt.Should().BeOnOrAfter(ht.UpdatedAt);
    }

    // ---------------------------------------------------------------- remove

    [Fact]
    public async Task RemoveGenerated_RemovesOnlyStampedRowsFromTheDateOnward_AndReturnsTheCount()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var past = AddRow(u, Today.AddDays(-5), stampedBy: a.Id);
        var futureStamped = AddRow(u, Today.AddDays(5), stampedBy: a.Id);
        var futureManual = AddRow(u, Today.AddDays(6));
        var futureVacation = AddRow(u, Today.AddDays(7), timeOffId: 5);

        var removed = await _service.RemoveGeneratedHomeAsync(u.Id, Today);

        removed.Should().Be(1);
        (await RowsAsync(u.Id)).Select(r => r.Id).Should().BeEquivalentTo(new[] { past, futureManual, futureVacation });
        (await RowsAsync(u.Id)).Select(r => r.Id).Should().NotContain(futureStamped);
    }

    [Fact]
    public async Task RemoveGenerated_NeverDeletesAStampedRowThatIsNoLongerOnAHomeShift()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        // a generated row that someone moved onto a real shift keeps its stamp but is a real shift now
        var moved = AddRow(u, Today.AddDays(5), "MORNING", stampedBy: a.Id);

        var removed = await _service.RemoveGeneratedHomeAsync(u.Id, Today);

        removed.Should().Be(0);
        (await RowsAsync(u.Id)).Select(r => r.Id).Should().Contain(moved);
    }

    [Fact]
    public async Task RemoveGenerated_KeepsAGeneratedDayThatCarriesANote_AsAManualRow()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var annotated = AddRow(u, Today.AddDays(5), stampedBy: a.Id);
        var plain = AddRow(u, Today.AddDays(12), stampedBy: a.Id);
        _db.ShiftAssignments.IgnoreQueryFilters().Single(r => r.Id == annotated).Note = "arrives at 13";
        _db.SaveChanges();

        var removed = await _service.RemoveGeneratedHomeAsync(u.Id, Today);

        removed.Should().Be(1, "only the plain generated day is removed");
        var rows = await RowsAsync(u.Id);
        rows.Select(r => r.Id).Should().Equal(annotated);
        rows[0].Stamp.Should().BeNull("a day someone wrote a note on is theirs now: the next sync treats it as manual");
    }

    // ---------------------------------------------------------------- sync of a whole hometype

    [Fact]
    public async Task SyncHomeTypeUsers_ResyncsEveryActiveUserOfTheHomeType_AndSkipsInactiveUsers()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var one = AddUser(a.Id);
        var two = AddUser(a.Id);
        var gone = AddUser(a.Id, active: false);

        var result = await _service.SyncHomeTypeUsersAsync(a.Id, 1);

        var perUser = CountDays(DayOfWeek.Sunday, Today, HorizonEnd);
        result.Created.Should().Be(2 * perUser);
        (await RowsAsync(one.Id)).Should().HaveCount(perUser);
        (await RowsAsync(two.Id)).Should().HaveCount(perUser);
        (await RowsAsync(gone.Id)).Should().BeEmpty();
        _broadcaster.Verify(b => b.NotifyPersonAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), ShiftChange.Updated), Times.Exactly(2));
        _broadcaster.Verify(b => b.NotifyCompanyCalendarsAsync(CompanyOne, ShiftChange.Updated), Times.Once, "one calendar refresh per desk, not per person");
    }

    // ---------------------------------------------------------------- assign / unassign / delete

    [Fact]
    public async Task AssignUsersAsync_SyncsAssignedUsers()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(null);

        await _service.AssignUsersAsync(a.Id, new List<int> { u.Id });

        var rows = await RowsAsync(u.Id);
        rows.Should().HaveCount(CountDays(DayOfWeek.Sunday, Today, HorizonEnd));
        rows.Should().OnlyContain(r => r.Stamp == a.Id);
    }

    [Fact]
    public async Task UnassignUserAsync_RemovesStampedFutureRows_AndKeepsTheManualOnes()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(null);
        await _service.AssignUsersAsync(a.Id, new List<int> { u.Id });
        var manual = AddRow(u, Next(DayOfWeek.Wednesday, 1));

        await _service.UnassignUserAsync(a.Id, u.Id);

        (await RowsAsync(u.Id)).Select(r => r.Id).Should().Equal(manual);
        var reloaded = await ReloadUserAsync(u.Id);
        reloaded.HomeTypeId.Should().BeNull();
        reloaded.HomeGeneratedThrough.Should().BeNull();
    }

    [Fact]
    public async Task DeleteHomeTypeAsync_RemovesItsUsersStampedFutureRows()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(null);
        await _service.AssignUsersAsync(a.Id, new List<int> { u.Id });
        var manual = AddRow(u, Next(DayOfWeek.Wednesday, 1));

        var deleted = await _service.DeleteHomeTypeAsync(a.Id);

        deleted.Should().BeTrue();
        (await RowsAsync(u.Id)).Select(r => r.Id).Should().Equal(manual);
        (await ReloadUserAsync(u.Id)).HomeTypeId.Should().BeNull();
    }

    // ---------------------------------------------------------------- daily top-up

    [Fact]
    public async Task TopUp_FillsOnlyBeyondHomeGeneratedThrough_AndDoesNotRecreateAManuallyDeletedRow()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var through = Today.AddDays(30);
        await _service.GenerateHomeShiftsAsync(a.Id, Today, through, new List<int> { u.Id }, 1);
        _db.Users.IgnoreQueryFilters().Single(x => x.Id == u.Id).HomeGeneratedThrough = through;
        _db.SaveChanges();
        var deletedByHand = (await RowsAsync(u.Id)).First();
        _db.ShiftAssignments.Remove(_db.ShiftAssignments.IgnoreQueryFilters().Single(r => r.Id == deletedByHand.Id));
        _db.SaveChanges();

        var created = await _service.TopUpHorizonAsync(Today);

        created.Should().Be(CountDays(DayOfWeek.Sunday, through.AddDays(1), HorizonEnd));
        (await RowsAsync(u.Id)).Select(r => r.Date).Should().NotContain(deletedByHand.Date, "a day the owner removed is not resurrected");
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().Be(HorizonEnd);
    }

    [Fact]
    public async Task TopUp_UserWithAHomeTypeButNoHomeGeneratedThrough_IsGeneratedFromToday()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id); // assigned before the sync existed

        var created = await _service.TopUpHorizonAsync(Today);

        created.Should().Be(CountDays(DayOfWeek.Sunday, Today, HorizonEnd));
        (await ReloadUserAsync(u.Id)).HomeGeneratedThrough.Should().Be(HorizonEnd);
    }

    [Fact]
    public async Task TopUp_UserAlreadyGeneratedThroughTheHorizon_IsLeftAlone()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        await _service.SyncUserHomeAsync(u.Id, 1);
        var before = (await RowsAsync(u.Id)).Select(r => r.Id).ToList();

        var created = await _service.TopUpHorizonAsync(Today);

        created.Should().Be(0);
        (await RowsAsync(u.Id)).Select(r => r.Id).Should().Equal(before);
    }

    [Fact]
    public async Task TopUp_IgnoresUsersWhoseHomeTypeIsInactiveOrFromAnotherMolecule()
    {
        var inactive = AddHomeType("Off", DayOfWeek.Sunday, active: false);
        var foreign = AddHomeType("Foreign", DayOfWeek.Sunday, CompanyTwo, MoleculeTwo);
        var one = AddUser(inactive.Id);
        var two = AddUser(foreign.Id, CompanyOne);

        var created = await _service.TopUpHorizonAsync(Today);

        created.Should().Be(0);
        (await RowsAsync(one.Id)).Should().BeEmpty();
        (await RowsAsync(two.Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task TopUp_AFailingRotation_DoesNotLoseTheHorizonOfTheRotationsAfterIt()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var b = AddHomeType("B", DayOfWeek.Monday);
        var ua = AddUser(a.Id);   // first group: its announce throws
        var ub = AddUser(b.Id);   // second group: must still be recorded as generated
        _broadcaster.SetupSequence(x => x.NotifyShiftTypeAsync(It.IsAny<int>(), It.IsAny<string>()))
            .ThrowsAsync(new InvalidOperationException("boom"))
            .Returns(Task.CompletedTask);

        await _service.TopUpHorizonAsync(Today);

        (await ReloadUserAsync(ub.Id)).HomeGeneratedThrough.Should().Be(HorizonEnd,
            "the failure of an earlier rotation must not detach the people of the later ones: their horizon is written, so a day the owner " +
            "deletes by hand is not generated again by the next run");
        (await ReloadUserAsync(ua.Id)).HomeGeneratedThrough.Should().BeNull("the failed rotation is picked up again by the next run");
    }

    [Fact]
    public async Task TopUp_AUserWhoseDeskMovedToAnotherMolecule_GetsNothingFromTheRotationTheyWereLeftOn()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);          // molecule 1
        var stays = AddUser(a.Id, CompanyOne);
        var moved = AddUser(a.Id, CompanyTwo);                // primary desk now in molecule 2, HomeTypeId untouched

        await _service.TopUpHorizonAsync(Today);

        (await RowsAsync(stays.Id)).Should().NotBeEmpty();
        (await RowsAsync(moved.Id)).Should().BeEmpty("the sync and the top-up check the rotation against EACH person's desk, not against the first person who fits");
        (await ReloadUserAsync(moved.Id)).HomeGeneratedThrough.Should().BeNull();
    }

    [Fact]
    public async Task Sync_AUserWhoseDeskMovedToAnotherMolecule_GetsNothingFromTheRotationTheyWereLeftOn()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var stays = AddUser(a.Id, CompanyOne);
        var moved = AddUser(a.Id, CompanyTwo);

        await _service.SyncHomeTypeUsersAsync(a.Id, 1);

        (await RowsAsync(stays.Id)).Should().NotBeEmpty();
        (await RowsAsync(moved.Id)).Should().BeEmpty();
        (await ReloadUserAsync(moved.Id)).HomeGeneratedThrough.Should().BeNull();
    }

    [Fact]
    public async Task Generate_TwoHomeInstancesOnTheSameDay_DoesNotThrow_AndUsesTheOlderOne()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var sunday = Next(DayOfWeek.Sunday, 1);
        var st = EnsureType(ShiftType.KEY_HOME);
        var older = new ShiftInstance { ShiftTypeId = st.Id, CompanyId = CompanyOne, WorkDate = sunday, StaffingRequired = 99 };
        var newer = new ShiftInstance { ShiftTypeId = st.Id, CompanyId = CompanyOne, WorkDate = sunday, StaffingRequired = 99 };
        _db.ShiftInstances.AddRange(older, newer);
        _db.SaveChanges();

        var act = async () => await _service.GenerateHomeShiftsAsync(a.Id, Today, Today.AddDays(28), new List<int> { u.Id }, 1);

        await act.Should().NotThrowAsync("a duplicate HOME instance used to make every assign, edit and daily top-up throw");
        var onThatDay = _db.ShiftAssignments.IgnoreQueryFilters().Where(r => r.UserId == u.Id && r.ShiftInstance.WorkDate == sunday).ToList();
        onThatDay.Should().ContainSingle().Which.ShiftInstanceId.Should().Be(older.Id);
    }

    [Fact]
    public async Task Generate_OverwriteAll_KeepsTheRowsOfAnApprovedTimeOffRequest_ButReplacesManualOnes()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        var u = AddUser(a.Id);
        var manual = AddRow(u, Next(DayOfWeek.Wednesday, 1));
        var vacation = AddRow(u, Next(DayOfWeek.Thursday, 1), timeOffId: 4242);

        await _service.GenerateHomeShiftsAsync(a.Id, Today, Today.AddDays(60), new List<int> { u.Id }, 1, RegenerationMode.OverwriteAll);

        var ids = (await RowsAsync(u.Id)).Select(r => r.Id).ToList();
        ids.Should().Contain(vacation, "a row from an approved vacation / After request is the request's own calendar day");
        ids.Should().NotContain(manual, "overwrite means overwrite: the hand-added day is replaced (the page warns before it happens)");
    }

    [Fact]
    public async Task TopUp_BroadcastsOncePerDeskThatChanged()
    {
        var a = AddHomeType("A", DayOfWeek.Sunday);
        AddUser(a.Id);
        AddUser(a.Id);

        await _service.TopUpHorizonAsync(Today);

        _broadcaster.Verify(b => b.NotifyCompanyCalendarsAsync(CompanyOne, ShiftChange.Updated), Times.Once);
    }
}
