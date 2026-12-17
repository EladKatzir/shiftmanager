using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Models.Validation;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using ShiftManager.Tests.UnitTests.Services.Justice;
using System.Security.Claims;

namespace ShiftManager.Tests.UnitTests.Pages.Justice;

/// <summary>
/// Batch B5, plan 10 section 4.9 / 7.7: the drawer's candidate helper after the re-base. WHO is listed is pinned by
/// <see cref="JusticeReachTests"/>; these cases pin WHAT each candidate is measured against (their own comparison group, built by the
/// same builder as the tab), the ranking, the divider, the three preview formulas and the chore weight. The first four cases are the
/// old <c>JusticeServiceChoreOnDutyEligibilityTests</c>, ported to the new <see cref="HoleSelector"/>: they run the REAL chore and
/// on-duty validation (BusyService), so a vacation or a duplicate duty still shows as a warning, never a hard block.
/// </summary>
public sealed class JusticeHelperRebaseTests
{
    private static readonly DateOnly Today = JusticeB3World.Today;                       // 2026-12-16
    private static readonly FairnessPeriod December = JusticeB3World.December;           // 1 Dec .. 31 Dec
    private static readonly int[] Ids1To5 = [1, 2, 3, 4, 5];
    private static readonly int[] Ids1And2And5 = [1, 2, 5];
    private static readonly int[] Ids3And4 = [3, 4];
    private static readonly int[] Ids1And2 = [1, 2];
    private static readonly int[] Ids1 = [1];

    private static HoleSelector Hole(string kind, int? desk = null, int? reachJobType = null, int? groupJobType = null, int? dutyType = null,
        int? molecule = JusticeB3World.MoleculeId, int? area = JusticeB3World.AreaId, int? shiftInstance = null, DateOnly? date = null,
        FairnessPeriod? period = null)
        => new(kind, shiftInstance, date ?? new DateOnly(2026, 12, 20), desk, reachJobType, groupJobType, dutyType, molecule, area, null, period ?? December);

    /// <summary>A service over <paramref name="db"/> with validators that allow everyone, except the ids in <paramref name="blocked"/> (a hard error).</summary>
    private static JusticeService Service(AppDbContext db, params int[] blocked)
    {
        var shifts = new Mock<IShiftAssignmentService>();
        shifts.Setup(s => s.ValidateShiftAssignmentAsync(It.IsAny<int>(), It.IsAny<int>()))
            .ReturnsAsync((int userId, int _) => blocked.Contains(userId)
                ? new ShiftAssignmentValidation(false, [new ValidationIssue("blocked", "Blocked for the test", ValidationSeverity.Error, ValidationCategory.JobType)], [])
                : new ShiftAssignmentValidation(true, [], []));
        var chores = new Mock<IChoreService>();
        chores.Setup(s => s.ValidateChoreAssignmentAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<int>(), It.IsAny<int?>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ChoreAssignmentValidation(true, [], []));
        var duties = new Mock<IOnDutyService>();
        duties.Setup(s => s.ValidateOnDutyAssignmentAsync(It.IsAny<int>(), It.IsAny<DateOnly>(), It.IsAny<OnDutyType>(), It.IsAny<int>(), It.IsAny<string?>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new OnDutyAssignmentValidation(true, [], []));
        return new JusticeService(db, shifts.Object, chores.Object, duties.Object, FixedClock.OnLocalDate(Today));
    }

    // ---- worlds -------------------------------------------------------------------------------------------------------

    /// <summary>One molecule, two job types, one desk: pool A (a1 2, a2 4 = avg 3.0), pool B (b1 1, b2 1 = avg 1.0), n1 without a job type (2 untyped shifts).</summary>
    private static JusticeB3World SmallShifts()
    {
        var w = new JusticeB3World();
        w.Hierarchy();
        w.JobType(1, "A"); w.JobType(2, "B");
        w.Desk(10, "D");
        w.User(1, 10, "a1", jobTypeId: 1); w.User(2, 10, "a2", jobTypeId: 1);
        w.User(3, 10, "b1", jobTypeId: 2); w.User(4, 10, "b2", jobTypeId: 2);
        w.User(5, 10, "n1", jobTypeId: null);
        w.ShiftType(100, "TA", 8, 16, jobTypeId: 1); w.ShiftType(101, "TB", 8, 16, jobTypeId: 2); w.ShiftType(102, "TU", 8, 16, jobTypeId: null);
        for (var i = 0; i < 2; i++) w.Shift(1, 100, new DateOnly(2026, 12, 2 + i), 10);
        for (var i = 0; i < 4; i++) w.Shift(2, 100, new DateOnly(2026, 12, 2 + i), 10);
        w.Shift(3, 101, new DateOnly(2026, 12, 2), 10);
        w.Shift(4, 101, new DateOnly(2026, 12, 3), 10);
        w.Shift(5, 102, new DateOnly(2026, 12, 4), 10); w.Shift(5, 102, new DateOnly(2026, 12, 5), 10);
        w.Save();
        return w;
    }

    /// <summary>Chores: job type A has doers c1 (2 chores = 960 min) and c2 (none) and a non-doer x (240); job type B has d1 (4 chores) and d2 (2).</summary>
    private static JusticeB3World ChoreWorld()
    {
        var w = new JusticeB3World();
        w.Hierarchy();
        w.JobType(1, "A"); w.JobType(2, "B");
        w.Desk(10, "D");
        w.User(1, 10, "c1", jobTypeId: 1); w.User(2, 10, "c2", jobTypeId: 1);
        w.User(3, 10, "d1", jobTypeId: 2); w.User(4, 10, "d2", jobTypeId: 2);
        w.User(5, 10, "x", jobTypeId: 1, doesChores: false);
        for (var i = 0; i < 2; i++) w.Chore(1, 10, new DateOnly(2026, 12, 2 + i));
        for (var i = 0; i < 4; i++) w.Chore(3, 10, new DateOnly(2026, 12, 2 + i));
        for (var i = 0; i < 2; i++) w.Chore(4, 10, new DateOnly(2026, 12, 6 + i));
        w.Chore(5, 10, new DateOnly(2026, 12, 9), minutes: 240);
        w.Save();
        return w;
    }

    /// <summary>On-call: p1 has 2 Hakam days and p2 has 4 (the pool = sum 6 over 2 people); p3 has none, so is not in the pool yet.</summary>
    private static JusticeB3World OnCallWorld(bool withDuties = true)
    {
        var w = new JusticeB3World();
        w.Hierarchy();
        w.Desk(10, "D");
        w.User(1, 10, "p1"); w.User(2, 10, "p2"); w.User(3, 10, "p3");
        if (withDuties)
        {
            for (var i = 0; i < 2; i++) w.Seed.OnDuties.Add(new OnDuty { UserId = 1, Date = new DateOnly(2026, 12, 2 + i), Type = OnDutyType.Hakam, CreatedBy = 1, CreatedAt = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc) });
            for (var i = 0; i < 4; i++) w.Seed.OnDuties.Add(new OnDuty { UserId = 2, Date = new DateOnly(2026, 12, 4 + i), Type = OnDutyType.Hakam, CreatedBy = 1, CreatedAt = new DateTime(2026, 11, 1, 8, 0, 0, DateTimeKind.Utc) });
        }
        w.Save();
        return w;
    }

    private static RankedCandidate Find(EligibleCandidatesViewModel result, int userId)
        => result.Candidates.Concat(result.HardBlocked).Single(c => c.UserId == userId);

    // ---- the four ported cases (real BusyService validation) --------------------------------------------------------------

    private sealed class RealWorld : IDisposable
    {
        private readonly SqliteConnection _connection;
        public AppDbContext Db { get; }
        public JusticeService Service { get; }
        public const int MoleculeId = 1;
        public const int CompanyId = 1;

        public RealWorld()
        {
            _connection = new SqliteConnection("DataSource=:memory:;Foreign Keys=False");
            _connection.Open();
            Db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
            Db.Database.EnsureCreated();

            var http = new Mock<IHttpContextAccessor>();
            var ctx = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(new[]
                {
                    new Claim(ClaimTypes.NameIdentifier, "100"),
                    new Claim("CompanyId", CompanyId.ToString(System.Globalization.CultureInfo.InvariantCulture))
                }, "TestAuth"))
            };
            http.Setup(x => x.HttpContext).Returns(ctx);

            var busy = BusyServiceMockFactory.Real(Db);
            var choreService = new ChoreService(Db, Mock.Of<ITenantResolver>(), http.Object, Mock.Of<IDirectorService>(),
                Mock.Of<IGrantService>(), Mock.Of<ILogger<ChoreService>>(), Mock.Of<ICompanyCacheService>(), busy, new EligibilityEvaluator());
            var onDuty = new OnDutyService(Db, http.Object, Mock.Of<IDirectorService>(), Mock.Of<IGrantService>(),
                Mock.Of<ILogger<OnDutyService>>(), Mock.Of<IFeatureFlagService>(), busy);

            // Chore / on-duty eligibility never validates a shift: a strict mock throws if the routing ever changes.
            Service = new JusticeService(Db, new Mock<IShiftAssignmentService>(MockBehavior.Strict).Object, choreService, onDuty);

            Db.Companies.Add(new Company { Id = CompanyId, MoleculeId = MoleculeId, Name = "TestCo", DisplayName = "Test Co" });
            Db.SaveChanges();
        }

        public async Task SeedUserAsync(int userId, int companyId = CompanyId, bool active = true)
        {
            Db.Users.Add(new AppUser { Id = userId, Email = $"u{userId}@t.com", DisplayName = $"U{userId}", CompanyId = companyId, IsActive = active, Role = UserRole.Employee });
            await Db.SaveChangesAsync();
        }

        public void Dispose()
        {
            Db.Dispose();
            _connection.Dispose();
        }
    }

    [Fact]
    public async Task ChoreHole_UserOnVacation_AppearsAsWarning_NotHardBlocked()
    {
        using var world = new RealWorld();
        await world.SeedUserAsync(1);
        var date = new DateOnly(2026, 7, 10);
        world.Db.TimeOffRequests.Add(new TimeOffRequest
        {
            UserId = 1, CompanyId = RealWorld.CompanyId, Status = RequestStatus.Approved, StartDate = date, EndDate = date, Type = TimeOffType.Vacation
        });
        await world.Db.SaveChangesAsync();

        var hole = Hole("chore", desk: RealWorld.CompanyId, molecule: RealWorld.MoleculeId, area: null, date: date);
        var result = await world.Service.GetEligibleCandidatesAsync(hole);

        result.Candidates.Should().Contain(c => c.UserId == 1);
        result.HardBlocked.Should().NotContain(c => c.UserId == 1);
        var u1 = result.Candidates.First(c => c.UserId == 1);
        u1.Eligibility.IsHardBlocked.Should().BeFalse();
        u1.Eligibility.WarningKeys.Should().NotBeEmpty("a vacation is a warning the assigner may override");
    }

    [Fact]
    public async Task ChoreHole_ListsOnlyThePeopleOfTheTargetsDesk_NeverASiblingMolecule()
    {
        using var world = new RealWorld();
        world.Db.Companies.Add(new Company { Id = 2, MoleculeId = 99, Name = "OtherCo", DisplayName = "Other Co" });
        await world.SeedUserAsync(1, companyId: RealWorld.CompanyId);
        await world.SeedUserAsync(2, companyId: 2);

        var result = await world.Service.GetEligibleCandidatesAsync(Hole("chore", desk: RealWorld.CompanyId, molecule: RealWorld.MoleculeId, area: null, date: new DateOnly(2026, 7, 10)));

        result.Candidates.Concat(result.HardBlocked).Select(c => c.UserId).Should().Equal(Ids1, "a person of another molecule's desk is not on the target's desk");
        result.Candidates.Single().Eligibility.IsHardBlocked.Should().BeFalse();
    }

    [Fact]
    public async Task OnDutyHole_InactiveUser_FilteredOutBeforeRanking()
    {
        using var world = new RealWorld();
        await world.SeedUserAsync(1, active: true);
        await world.SeedUserAsync(2, active: false);

        var result = await world.Service.GetEligibleCandidatesAsync(
            Hole("onduty", dutyType: (int)OnDutyType.Hakam, molecule: RealWorld.MoleculeId, area: null, date: new DateOnly(2026, 7, 10)));

        result.Candidates.Should().NotContain(c => c.UserId == 2);
        result.HardBlocked.Should().NotContain(c => c.UserId == 2);
        result.Candidates.Should().Contain(c => c.UserId == 1);
    }

    [Fact]
    public async Task OnDutyHole_DuplicateAssignment_AppearsAsWarning_NotHardBlocked()
    {
        using var world = new RealWorld();
        await world.SeedUserAsync(1);
        var date = new DateOnly(2026, 7, 10);
        world.Db.OnDuties.Add(new OnDuty { UserId = 1, Date = date, Type = OnDutyType.Hakam, CreatedBy = 100 });
        await world.Db.SaveChangesAsync();

        var result = await world.Service.GetEligibleCandidatesAsync(
            Hole("onduty", dutyType: (int)OnDutyType.Hakam, molecule: RealWorld.MoleculeId, area: null, date: date));

        result.Candidates.Should().Contain(c => c.UserId == 1);
        var u1 = result.Candidates.First(c => c.UserId == 1);
        u1.Eligibility.IsHardBlocked.Should().BeFalse();
        u1.Eligibility.WarningKeys.Should().NotBeEmpty();
    }

    // ---- the comparison group ------------------------------------------------------------------------------------------

    [Fact]
    public async Task GroupJobTypeId_AnUntypedShiftComparesAgainstTheCalendarsJobType_ATypedOneAgainstItsOwn()
    {
        using var w = SmallShifts();
        using var db = w.NewDb();
        var service = Service(db);

        // An untyped shift type (no reach cut) on a calendar that shows job type B: everyone is measured against pool B (average 1.0).
        var untyped = await service.GetEligibleCandidatesAsync(Hole("shift", desk: 10, reachJobType: null, groupJobType: 2, shiftInstance: 900));
        untyped.Candidates.Select(c => c.UserId).Should().BeEquivalentTo(Ids1To5);
        untyped.Candidates.Should().OnlyContain(c => c.Average == 1m);
        untyped.Candidates.Where(c => c.InPool).Select(c => c.UserId).Should().BeEquivalentTo(Ids3And4, "only job type B people are in pool B");

        // A typed shift type (job type A: reach cut to A and untyped people) is measured against pool A (average 3.0).
        var typed = await service.GetEligibleCandidatesAsync(Hole("shift", desk: 10, reachJobType: 1, groupJobType: 1, shiftInstance: 900));
        typed.Candidates.Select(c => c.UserId).Should().BeEquivalentTo(Ids1And2And5);
        typed.Candidates.Should().OnlyContain(c => c.Average == 3m);
        typed.Candidates.Where(c => c.InPool).Select(c => c.UserId).Should().BeEquivalentTo(Ids1And2);
    }

    [Fact]
    public async Task Ranking_InGroupFirst_ThenFewestAgainstTheAverage_ThenName_AndTheDividerPeopleAreLast()
    {
        using var w = SmallShifts();
        using var db = w.NewDb();
        var result = await Service(db).GetEligibleCandidatesAsync(Hole("shift", desk: 10, groupJobType: 1, shiftInstance: 900));

        // pool A average 3.0: a1 (2, -1) and a2 (4, +1) are the group; b1, b2 (nothing in A) and n1 (2 untyped shifts) are outside it.
        result.Candidates.Select(c => c.UserId).Should().Equal(1, 2, 3, 4, 5);
        result.Candidates.Select(c => c.InPool).Should().Equal(true, true, false, false, false);
        var a1 = Find(result, 1);
        (a1.Total, a1.Average, a1.Difference, a1.Unit).Should().Be((2m, 3m, -1m, FairnessUnit.Shifts));
        Find(result, 2).Difference.Should().Be(1m);
        Find(result, 3).Difference.Should().Be(-3m, "outside the group a person is still shown against its average, last");
        Find(result, 5).Total.Should().Be(2m, "an untyped shift counts for any job type");
        result.Candidates.Where(c => !c.InPool).Should().OnlyContain(c => c.Flag == FlagDirection.None);
    }

    [Fact]
    public async Task EachCandidate_IsMeasuredAgainstTheirOwnGroup_ChoresSameJobTypeAndDesk_AndANonDoerIsListedLast()
    {
        using var w = ChoreWorld();
        using var db = w.NewDb();
        var result = await Service(db).GetEligibleCandidatesAsync(Hole("chore", desk: 10));

        // job type A doers c1 (960) and c2 (0): average 480; job type B doers d1 (1920) and d2 (960): average 1440 (minutes).
        (Find(result, 1).Total, Find(result, 1).Average).Should().Be((960m, 480m));
        (Find(result, 2).Total, Find(result, 2).Average).Should().Be((0m, 480m));
        (Find(result, 3).Total, Find(result, 3).Average).Should().Be((1920m, 1440m));
        (Find(result, 4).Total, Find(result, 4).Average).Should().Be((960m, 1440m));
        Find(result, 1).Unit.Should().Be(FairnessUnit.Minutes);

        // x does no chores: outside the average, listed after the divider with their own 240 minutes against group A's 480.
        var x = Find(result, 5);
        (x.InPool, x.Total, x.Average, x.Difference).Should().Be((false, 240m, 480m, -240m));
        result.Candidates.Select(c => c.UserId).Should().Equal(2, 4, 1, 3, 5);
    }

    [Fact]
    public async Task HardBlocked_StaysInItsOwnList_WithItsFigures()
    {
        using var w = SmallShifts();
        using var db = w.NewDb();
        var result = await Service(db, blocked: 2).GetEligibleCandidatesAsync(Hole("shift", desk: 10, groupJobType: 1, shiftInstance: 900));

        result.Candidates.Should().NotContain(c => c.UserId == 2);
        var blocked = result.HardBlocked.Should().ContainSingle().Subject;
        blocked.UserId.Should().Be(2);
        blocked.Eligibility.HardBlockReason.Should().Be("Blocked for the test");
        (blocked.InPool, blocked.Total).Should().Be((true, 4m));
        result.Candidates.Select(c => c.UserId).Should().Equal(1, 3, 4, 5);
    }

    // ---- previews -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Preview_InPool_TheGroupSumGrowsByOne_AndTheSizeStays()
    {
        using var w = new JusticeB3World();
        w.Golden3();
        using var db = w.NewDb();
        // S1 (done 5 + planned 2 = 7) in the whole-molecule pool: 27 people, 108 shifts, average 4.0.
        var hole = Hole("shift", desk: JusticeB3World.DeskS, groupJobType: JusticeB3World.JobTypeId, shiftInstance: 900);

        var p = await Service(db).PreviewImpactAsync(new SimulatedAssignment(JusticeB3World.SUserId(1), hole, null));

        p.InPool.Should().BeTrue();
        (p.TotalBefore, p.TotalAfter, p.AverageBefore).Should().Be((7m, 8m, 4m));
        p.AverageAfter.Should().Be(109m / 27m);
        (p.FlagBefore, p.FlagAfter).Should().Be((FlagDirection.Over, FlagDirection.Over));
        p.DifferenceAfter.Should().Be(8m - 109m / 27m);
        p.Unit.Should().Be(FairnessUnit.Shifts);
    }

    [Fact]
    public async Task Preview_OnCall_NotInPool_TheDutyPutsThemInTheGroup_SoTheSizeIsNPlusOne()
    {
        using var w = OnCallWorld();
        using var db = w.NewDb();
        var hole = Hole("onduty", dutyType: (int)OnDutyType.Hakam);

        var p = await Service(db).PreviewImpactAsync(new SimulatedAssignment(3, hole, null));

        p.InPool.Should().BeFalse("p3 has no duty of this type yet: the pool starts at the first assignment");
        (p.TotalBefore, p.TotalAfter, p.AverageBefore).Should().Be((0m, 1m, 3m));
        p.AverageAfter.Should().Be(7m / 3m, "(6 + 0 + 1) over 2 + 1 people");
        p.FlagBefore.Should().Be(FlagDirection.None);
        p.Unit.Should().Be(FairnessUnit.Days);
    }

    [Fact]
    public async Task Preview_ShiftOutsideTheGroup_TheirWorkDoesNotCount_SoTheAverageAndTheFlagStay()
    {
        using var w = SmallShifts();
        using var db = w.NewDb();
        // n1 has no job type, so is outside pool A: 2 untyped shifts today, one more makes 3; the average of A stays 3.0.
        var p = await Service(db).PreviewImpactAsync(new SimulatedAssignment(5, Hole("shift", desk: 10, groupJobType: 1, shiftInstance: 900), null));

        p.InPool.Should().BeFalse();
        (p.TotalBefore, p.TotalAfter, p.AverageBefore, p.AverageAfter).Should().Be((2m, 3m, 3m, 3m));
        (p.FlagBefore, p.FlagAfter).Should().Be((FlagDirection.None, FlagDirection.None));
        p.DifferenceAfter.Should().Be(0m);
    }

    [Fact]
    public async Task Preview_ChoreOutsideTheGroup_ANonDoer_KeepsTheAverageAndGetsNoTag()
    {
        using var w = ChoreWorld();
        using var db = w.NewDb();

        // x does no chores: their 240 minutes are not in group A's 480-minute average, and neither will the new chore be.
        var p = await Service(db).PreviewImpactAsync(new SimulatedAssignment(5, Hole("chore"), null));

        p.InPool.Should().BeFalse();
        (p.TotalBefore, p.TotalAfter, p.AverageBefore, p.AverageAfter).Should().Be((240m, 720m, 480m, 480m));
        (p.FlagBefore, p.FlagAfter).Should().Be((FlagDirection.None, FlagDirection.None));
    }

    [Fact]
    public async Task Preview_ChoreWeight_ComesFromTheChoreType_OrIs480_AndAForeignTypeIsIgnored()
    {
        using var w = ChoreWorld();
        w.Seed.ChoreTypes.Add(new ChoreType { Id = 7, MoleculeId = 1, Name = "Cleaning", DisplayName = "Cleaning", DefaultWeightMinutes = 120 });
        w.Seed.ChoreTypes.Add(new ChoreType { Id = 8, MoleculeId = 2, Name = "Foreign", DisplayName = "Foreign", DefaultWeightMinutes = 60 });
        w.Seed.Molecules.Add(new Molecule { Id = 2, AreaId = 1, Name = "Mol2", DisplayName = "Mol2" });
        w.Save();
        using var db = w.NewDb();
        var service = Service(db);
        var hole = Hole("chore");

        var typed = await service.PreviewImpactAsync(new SimulatedAssignment(1, hole, 7));
        var untyped = await service.PreviewImpactAsync(new SimulatedAssignment(1, hole, null));
        var foreign = await service.PreviewImpactAsync(new SimulatedAssignment(1, hole, 8));

        (typed.TotalBefore, typed.TotalAfter).Should().Be((960m, 1080m), "the type's default weight, 120 minutes");
        (untyped.TotalBefore, untyped.TotalAfter).Should().Be((960m, 1440m), "no type: the 480-minute default");
        foreign.TotalAfter.Should().Be(1440m, "a chore type of another molecule is ignored");
        typed.AverageAfter.Should().Be((960m + 120m) / 2m, "c1 is a doer of group A (c1, c2): the sum grows by the weight, the size stays");
        typed.Unit.Should().Be(FairnessUnit.Minutes);
    }

    // ---- D2 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OnCall_ADutyTypeWithAnEmptyPool_StillOffersTodaysReach_AllOutsideTheAverage()
    {
        using var w = OnCallWorld(withDuties: false);
        using var db = w.NewDb();
        var result = await Service(db).GetEligibleCandidatesAsync(Hole("onduty", dutyType: (int)OnDutyType.Hakam));

        result.Candidates.Select(c => c.UserId).Should().Equal(1, 2, 3);
        result.Candidates.Should().OnlyContain(c => !c.InPool && c.Total == 0m && c.Average == 0m,
            "the pool starts at the first assignment, so the first person has to be offerable");

        var preview = await Service(db).PreviewImpactAsync(new SimulatedAssignment(1, Hole("onduty", dutyType: (int)OnDutyType.Hakam), null));
        (preview.TotalAfter, preview.AverageAfter).Should().Be((1m, 1m));
    }
}
