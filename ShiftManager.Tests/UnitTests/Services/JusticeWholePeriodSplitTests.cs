using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using Xunit;

namespace ShiftManager.Tests.UnitTests.Services;

/// <summary>
/// PT-14 (O4d, R166, PD-7, Q17): Justice counts the WHOLE period. Every assigned shift / chore / on-duty day between
/// <c>PeriodStart</c> and <c>PeriodEnd</c> is in <see cref="JusticeRow.Actual"/>; <see cref="JusticeRow.ActualDone"/> is the part up
/// to and including today, <see cref="JusticeRow.ActualPlanned"/> the part after it, and <c>Actual == ActualDone + ActualPlanned</c>.
/// "Today" is the server's LOCAL date (PD-7), read from the injected <see cref="TimeProvider"/>.
///
/// Real SQLite and the real <see cref="JusticeService"/> with a fixed clock in the middle of March 2027 (the real clock is before the
/// period, so a service that still reads the system clock cannot pass by accident).
/// </summary>
public sealed class JusticeWholePeriodSplitTests : IDisposable
{
    private const int AreaId = 1;
    private const int MoleculeId = 1;
    private const int CompanyId = 1;
    private const int Talia = 101;
    private const int Noa = 102;
    private const int WorkTypeId = 1;      // an ordinary shift type
    private const int HomeTypeId = 2;      // exempt (HOME)

    private static readonly DateOnly PeriodStart = new(2027, 3, 1);
    private static readonly DateOnly PeriodEnd = new(2027, 3, 31);
    private static readonly DateOnly Today = new(2027, 3, 15);

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private int _nextId = 1;

    public JusticeWholePeriodSplitTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();

        _db.Areas.Add(new Area { Id = AreaId, ProjectId = 0, Name = "190", DisplayName = "190" });
        _db.Molecules.Add(new Molecule { Id = MoleculeId, AreaId = AreaId, Name = "Oren", DisplayName = "Oren" });
        _db.Companies.Add(new Company { Id = CompanyId, MoleculeId = MoleculeId, Name = "Camps", DisplayName = "Camps" });
        _db.Users.AddRange(
            new AppUser { Id = Talia, Email = "talia@camps.test", DisplayName = "Talia", CompanyId = CompanyId, IsActive = true, Role = UserRole.Employee, DoesShifts = true },
            new AppUser { Id = Noa, Email = "noa@camps.test", DisplayName = "Noa", CompanyId = CompanyId, IsActive = true, Role = UserRole.Employee, DoesShifts = true });
        _db.ShiftTypes.AddRange(
            new ShiftType { Id = WorkTypeId, Key = "CUSTOM_ONE", CompanyId = CompanyId, Scope = ShiftScope.Company },
            new ShiftType { Id = HomeTypeId, Key = ShiftType.KEY_HOME, CompanyId = CompanyId, Scope = ShiftScope.Company });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    /// <summary>A clock that reports a fixed instant and a fixed local zone offset.</summary>
    private sealed class FixedClock : TimeProvider
    {
        private readonly DateTimeOffset _utcNow;
        private readonly TimeZoneInfo _zone;

        public FixedClock(DateTimeOffset utcNow, TimeSpan offset)
        {
            _utcNow = utcNow;
            _zone = TimeZoneInfo.CreateCustomTimeZone("pt14-test", offset, "pt14-test", "pt14-test");
        }

        public override DateTimeOffset GetUtcNow() => _utcNow;
        public override TimeZoneInfo LocalTimeZone => _zone;
    }

    /// <summary>Noon UTC on <see cref="Today"/>, local zone = UTC: UTC date and local date agree.</summary>
    private static TimeProvider MidPeriodClock() =>
        new FixedClock(new DateTimeOffset(2027, 3, 15, 12, 0, 0, TimeSpan.Zero), TimeSpan.Zero);

    private JusticeService Service(TimeProvider clock) =>
        new(_db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(), Mock.Of<IOnDutyService>(), clock);

    private void Assign(int userId, DateOnly date, int shiftTypeId = WorkTypeId, int staffing = 1)
    {
        var instanceId = _nextId++;
        _db.ShiftInstances.Add(new ShiftInstance { Id = instanceId, CompanyId = CompanyId, ShiftTypeId = shiftTypeId, WorkDate = date, StaffingRequired = staffing });
        _db.ShiftAssignments.Add(new ShiftAssignment { Id = instanceId, CompanyId = CompanyId, ShiftInstanceId = instanceId, UserId = userId });
        _db.SaveChanges();
    }

    private void Unfilled(DateOnly date)
    {
        var instanceId = _nextId++;
        _db.ShiftInstances.Add(new ShiftInstance { Id = instanceId, CompanyId = CompanyId, ShiftTypeId = WorkTypeId, WorkDate = date, StaffingRequired = 1 });
        _db.SaveChanges();
    }

    private void Chore(int userId, DateOnly date, int minutes)
    {
        _db.Chores.Add(new Chore { Id = _nextId++, CompanyId = CompanyId, MoleculeId = MoleculeId, UserId = userId, Date = date, Title = "c", WeightMinutes = minutes, CreatedAt = DateTime.UtcNow });
        _db.SaveChanges();
    }

    private void Duty(int userId, DateOnly date)
    {
        _db.OnDuties.Add(new OnDuty { Id = _nextId++, UserId = userId, Date = date, Type = OnDutyType.Hakam, CreatedBy = 1 });
        _db.SaveChanges();
    }

    private static JusticeQuery Query(JusticeLevel level, JusticeScope scope, int scopeId, JusticeWorkType workType, bool excludeExempt = true) => new(
        Scope: scope, ScopeId: scopeId, PeriodStart: PeriodStart, PeriodEnd: PeriodEnd,
        WorkType: workType, ExcludeExemptShifts: excludeExempt, Level: level);

    private async Task<JusticeRow> TaliaRowAsync(TimeProvider clock, JusticeWorkType workType, bool excludeExempt = true)
    {
        var view = await Service(clock).GetJusticeViewAsync(Query(JusticeLevel.UsersInCompany, JusticeScope.Company, CompanyId, workType, excludeExempt));
        return view.Rows.Single(r => r.Id == Talia);
    }

    [Fact]
    public async Task Shifts_AreCountedForTheWholePeriod_SplitAtToday()
    {
        Assign(Talia, Today.AddDays(-1));
        Assign(Talia, Today.AddDays(1));
        Assign(Talia, Today.AddDays(2));

        var talia = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.Shift);

        talia.Actual.Should().Be(3m, "every assigned shift of the period counts, not only those up to today");
        talia.ActualDone.Should().Be(1m, "yesterday is done");
        talia.ActualPlanned.Should().Be(2m, "tomorrow and the day after are planned");
    }

    [Fact]
    public async Task TodayItself_CountsAsDone()
    {
        Assign(Talia, Today);

        var talia = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.Shift);

        talia.ActualDone.Should().Be(1m);
        talia.ActualPlanned.Should().Be(0m);
    }

    [Fact]
    public async Task Today_IsTheServerLocalDate_NotTheUtcDate()
    {
        // 22:30 UTC on 14 March is 00:30 on 15 March in a UTC+2 zone: the server's local date is the 15th, the UTC date the 14th.
        var clock = new FixedClock(new DateTimeOffset(2027, 3, 14, 22, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(2));
        Assign(Talia, new DateOnly(2027, 3, 14));
        Assign(Talia, new DateOnly(2027, 3, 15));
        Assign(Talia, new DateOnly(2027, 3, 16));

        var talia = await TaliaRowAsync(clock, JusticeWorkType.Shift);

        talia.ActualDone.Should().Be(2m, "the 14th and the 15th are on or before the local 'today' (the 15th)");
        talia.ActualPlanned.Should().Be(1m, "only the 16th is after it; the UTC date would have made the 15th planned");
    }

    [Fact]
    public async Task Chores_SplitByMinutes()
    {
        Chore(Talia, Today.AddDays(-5), 480);
        Chore(Talia, Today.AddDays(5), 240);

        var talia = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.Chore);

        talia.Actual.Should().Be(720m);
        talia.ActualDone.Should().Be(480m);
        talia.ActualPlanned.Should().Be(240m);
    }

    [Fact]
    public async Task OnDuty_SplitByDays()
    {
        Duty(Talia, Today.AddDays(-3));
        Duty(Talia, Today.AddDays(3));
        Duty(Talia, Today.AddDays(4));

        var talia = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.OnDuty);

        talia.Actual.Should().Be(3m);
        talia.ActualDone.Should().Be(1m);
        talia.ActualPlanned.Should().Be(2m);
    }

    [Fact]
    public async Task AllWorkTypes_AddUpInBothParts()
    {
        Assign(Talia, Today.AddDays(-1));
        Assign(Talia, Today.AddDays(1));
        Chore(Talia, Today.AddDays(2), 240);
        Duty(Talia, Today.AddDays(-2));

        var talia = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.All);

        talia.ActualDone.Should().Be(2m, "one shift + one duty day");
        talia.ActualPlanned.Should().Be(241m, "one shift + 240 chore minutes");
        talia.Actual.Should().Be(talia.ActualDone + talia.ActualPlanned);
    }

    [Fact]
    public async Task ExemptShifts_StayOutOfBothParts_WhenTheyAreExcluded()
    {
        Assign(Talia, Today.AddDays(-1));
        Assign(Talia, Today.AddDays(1), HomeTypeId);

        var excluded = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.Shift, excludeExempt: true);
        var included = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.Shift, excludeExempt: false);

        excluded.ActualPlanned.Should().Be(0m, "a planned HOME day is exempt, as a done one is");
        excluded.Actual.Should().Be(1m);
        included.ActualPlanned.Should().Be(1m);
    }

    [Fact]
    public async Task Band_IsComputedOnTheWholePeriod_SoAPlannedPersonIsNotUnder()
    {
        // Four unit slots in the period, two people: Expected = 2 each. Talia holds two of them, one done and one planned.
        Assign(Talia, Today.AddDays(-4));
        Assign(Talia, Today.AddDays(6));
        Assign(Noa, Today.AddDays(-3));
        Assign(Noa, Today.AddDays(7));

        var talia = await TaliaRowAsync(MidPeriodClock(), JusticeWorkType.Shift);

        talia.Expected.Should().Be(2m);
        talia.Actual.Should().Be(2m);
        talia.Band.Should().Be(DeviationBand.Balanced, "on the done part alone (1 of 2) she would read Under");
    }

    [Theory]
    [InlineData(JusticeLevel.UsersInCompany, JusticeScope.Company, CompanyId)]
    [InlineData(JusticeLevel.UsersInMolecule, JusticeScope.Molecule, MoleculeId)]
    [InlineData(JusticeLevel.CompaniesInMolecule, JusticeScope.Molecule, MoleculeId)]
    [InlineData(JusticeLevel.MoleculesInArea, JusticeScope.Area, AreaId)]
    public async Task EveryLevel_CarriesTheSplit(JusticeLevel level, JusticeScope scope, int scopeId)
    {
        Assign(Talia, Today.AddDays(-1));
        Assign(Talia, Today.AddDays(1));
        Assign(Talia, Today.AddDays(2));

        var view = await Service(MidPeriodClock()).GetJusticeViewAsync(Query(level, scope, scopeId, JusticeWorkType.Shift));

        view.Rows.Sum(r => r.Actual).Should().Be(3m);
        view.Rows.Sum(r => r.ActualDone).Should().Be(1m);
        view.Rows.Sum(r => r.ActualPlanned).Should().Be(2m);
    }

    [Fact]
    public async Task Sparkline_LastBucket_IncludesTheFutureDatesOfThePeriod()
    {
        Assign(Talia, Today.AddDays(-1));
        Assign(Talia, Today.AddDays(1));
        Assign(Talia, Today.AddDays(2));

        var series = await Service(MidPeriodClock()).GetSparklineSeriesAsync(
            Query(JusticeLevel.UsersInCompany, JusticeScope.Company, CompanyId, JusticeWorkType.Shift), buckets: 3);

        series[Talia].Last().Should().Be(3m, "the month's bucket counts the planned days as well, like the table's Actual");
    }

    [Fact]
    public async Task WhereToFocus_LooksFromTheLocalToday()
    {
        Unfilled(Today.AddDays(-5));   // already past: not a hole to focus on
        Unfilled(Today.AddDays(1));

        var view = await Service(MidPeriodClock()).GetInContextViewAsync(
            Query(JusticeLevel.UsersInCompany, JusticeScope.Company, CompanyId, JusticeWorkType.Shift));

        view.WhereToFocus.Select(h => h.Date).Should().Equal(new[] { Today.AddDays(1) }, "holes are searched from today forward, on the same clock");
    }
}
