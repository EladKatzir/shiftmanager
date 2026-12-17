using FluentAssertions;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The Shifts tab, People mode (plan 4.7 Shifts steps 0-8, 7.7): who is in the pool, which assignments count, done against
/// planned at the LOCAL today, the five buckets, the average and the tags, the job-type options, and compare. Real SQLite, read
/// through a tenant-filtered context pinned to desk 10, so a builder that forgets <c>IgnoreQueryFilters</c> loses other desks'
/// rows and fails. People are numbered from 1 on desk 10 ("Alpha") unless a test says otherwise.
/// </summary>
public class ShiftsFairnessBuilderTests
{
    private static readonly int[] RowIds1To4 = [1, 2, 3, 4];
    private static readonly int[] RowIds31And32 = [31, 32];

    private static async Task<FairnessTable> TableAsync(JusticeB3World world, FairnessQuery? query = null, TimeProvider? clock = null)
    {
        using var db = world.NewDb();
        var view = await world.ShiftsBuilder(db, clock).BuildAsync(query ?? JusticeB3World.ShiftsQuery(), FairnessAccess.None, default);
        return view.Tables.Should().ContainSingle().Subject;
    }

    private static int[] RowIds(FairnessTable table) => table.Rows.Select(r => r.Id).OrderBy(i => i).ToArray();

    private static FairnessRow Person(FairnessTable table, int id) => table.Rows.Single(r => r.Id == id);

    private static DateOnly Dec(int day) => new(2026, 12, day);

    // ---------------- the pool ----------------

    [Fact]
    public async Task Pool_ExcludesPeopleWhoDoNotDoShifts()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.User(91, 10, "Not a shifter", doesShifts: false);
        world.Morning(91, 2);
        world.Save();

        (await TableAsync(world)).Let(RowIds).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Pool_ExcludesGroupUsers()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.User(92, 10, "Group", accountType: AccountType.GroupUser);
        world.Morning(92, 2);
        world.Save();

        (await TableAsync(world)).Let(RowIds).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Pool_ExcludesInactiveUsers()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.User(93, 10, "Gone", active: false);
        world.Morning(93, 2);
        world.Save();

        (await TableAsync(world)).Let(RowIds).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Pool_ExcludesPeopleOfAnotherJobType()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.JobType(2, "Other");
        world.User(94, 10, "Other job type", jobTypeId: 2);
        world.Morning(94, 2);
        world.Save();

        (await TableAsync(world)).Let(RowIds).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Pool_ExcludesPeopleOfHeadquartersDesks()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(99, "HQ", hq: true);
        world.User(95, 99, "HQ person");
        world.Morning(95, 2, instanceDesk: 99);
        world.Save();

        (await TableAsync(world)).Let(RowIds).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Pool_ExcludesPeopleOfSeededTestDesks()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(98, "Seeded", slug: "test-company-full");
        world.User(96, 98, "Seeded person");
        world.Morning(96, 2, instanceDesk: 98);
        world.Save();

        (await TableAsync(world)).Let(RowIds).Should().Equal(1, 2, 3, 4);
    }

    [Fact]
    public async Task Tech_IgnoresTheJobType_AndOffersNoJobTypes()
    {
        using var world = new JusticeB3World();
        world.Hierarchy(moleculeId: 2, MoleculeType.Tech, "Tech");
        world.JobType(1, "One");
        world.JobType(2, "Two");
        world.Desk(20, "Techies", moleculeId: 2);
        world.ShiftType(200, "TECHDAY", 8, 16, moleculeId: 2, jobTypeId: null);
        world.User(1, 20, "A", jobTypeId: 1);
        world.User(2, 20, "B", jobTypeId: 2);
        world.User(3, 20, "C", jobTypeId: null);
        world.User(4, 20, "D", jobTypeId: 1);
        foreach (var id in new[] { 1, 2, 3, 4 }) world.Shift(id, 200, Dec(5), 20);
        world.Save();

        using var db = world.NewDb();
        var view = await world.ShiftsBuilder(db).BuildAsync(
            JusticeB3World.ShiftsQuery(moleculeId: 2, jobTypeId: 1), FairnessAccess.None, default);

        view.IsTech.Should().BeTrue();
        view.JobTypeOptions.Should().BeEmpty();
        var table = view.Tables.Single();
        table.Rows.Select(r => r.Id).Should().BeEquivalentTo(RowIds1To4, "every job type is in a Tech pool");
        table.Rows.Should().OnlyContain(r => r.Total == 1m);
    }

    [Fact]
    public async Task NoJobType_OnANonTechMolecule_PoolsEveryJobType_ButCountsOnlyShiftTypesOfNoJobType()
    {
        using var world = new JusticeB3World();
        world.Basic(people: 3);
        world.JobType(2, "Other");
        world.User(4, 10, "Other job type", jobTypeId: 2);
        world.User(5, 10, "No job type", jobTypeId: null);
        world.ShiftType(102, "GENERIC", 8, 16, jobTypeId: null);
        // Everyone does one job-type shift (100, not counted without a job type) and one generic shift (102, counted).
        foreach (var id in new[] { 1, 2, 3, 4, 5 })
        {
            world.Shift(id, JusticeB3World.MorningType, Dec(3), 10);
            world.Shift(id, 102, Dec(4), 10);
        }
        world.Save();

        var table = await TableAsync(world, JusticeB3World.ShiftsQuery(jobTypeId: null));

        RowIds(table).Should().Equal(1, 2, 3, 4, 5);
        table.Rows.Should().OnlyContain(r => r.Total == 1m, "only the shift type of no job type is counted");
        table.Rows.SelectMany(r => r.Details).Select(d => d.Name).Distinct().Should().Equal("GENERIC");
    }

    // ---------------- which assignments count ----------------

    [Fact]
    public async Task Count_AnAssignmentOnAnotherDesksInstanceOfTheSameMolecule_IsCounted_ForTheHomeDesk()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(11, "Beta");
        world.Shift(1, JusticeB3World.MorningType, Dec(3), instanceDesk: 11, rowDesk: 11);
        world.Shift(1, JusticeB3World.MorningType, Dec(4), instanceDesk: 10);
        world.Save();

        var table = await TableAsync(world);

        Person(table, 1).Total.Should().Be(2m, "provenance (the desk that created the row) never decides whose shift it is");
    }

    [Fact]
    public async Task Count_AnotherMoleculesShiftType_IsNotCounted()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Hierarchy(2, MoleculeType.Workforce, "Other molecule");
        world.ShiftType(110, "ELSEWHERE", 8, 16, moleculeId: 2);
        world.Shift(1, 110, Dec(3), 10);
        world.Shift(1, JusticeB3World.MorningType, Dec(4), 10);
        world.Save();

        Person(await TableAsync(world), 1).Total.Should().Be(1m);
    }

    [Fact]
    public async Task Count_AnAreaOnlyShiftType_IsNotCounted()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.ShiftType(111, "AREAWIDE", 8, 16, moleculeId: null, scope: ShiftScope.Area, areaId: JusticeB3World.AreaId);
        world.Shift(1, 111, Dec(3), 10);
        world.Shift(1, JusticeB3World.MorningType, Dec(4), 10);
        world.Save();

        Person(await TableAsync(world), 1).Total.Should().Be(1m);
    }

    [Fact]
    public async Task Count_ExemptKeys_AreNotCounted()
    {
        using var world = new JusticeB3World();
        world.Basic();
        var id = 120;
        foreach (var key in new[] { "HOME", "HOME_AM", "HOME_PM", "OFFLINE" })
        {
            world.ShiftType(id, key, 8, 16);
            world.Shift(1, id, Dec(3), 10);
            id++;
        }
        world.Shift(1, JusticeB3World.MorningType, Dec(4), 10);
        world.Save();

        Person(await TableAsync(world), 1).Total.Should().Be(1m, "being at home or switched off is not a shift");
    }

    [Fact]
    public async Task Count_ATraineeShadow_IsNotCounted_ForTheTrainee()
    {
        using var world = new JusticeB3World();
        world.Basic();
        var instance = world.EmptyInstance(JusticeB3World.MorningType, Dec(3), 10, staffing: 1);
        world.Seed.ShiftAssignments.Add(new ShiftAssignment { Id = 900001, CompanyId = 10, ShiftInstanceId = instance, UserId = 2, TraineeUserId = 1 });
        world.Save();

        var table = await TableAsync(world);

        Person(table, 2).Total.Should().Be(1m, "the trainer holds the shift");
        Person(table, 1).Total.Should().Be(0m, "the trainee only shadows it");
    }

    // ---------------- done and planned ----------------

    [Fact]
    public async Task DoneAndPlanned_SplitAtTheLocalToday_AndTheEdgesOfThePeriodAreInclusive()
    {
        using var world = new JusticeB3World();
        world.Basic();
        foreach (var date in new[] { new DateOnly(2026, 11, 30), Dec(1), Dec(15), Dec(16), Dec(17), Dec(31), new DateOnly(2027, 1, 1) })
            world.Shift(1, JusticeB3World.MorningType, date, 10);
        world.Save();

        var row = Person(await TableAsync(world), 1);

        row.Done.Should().Be(3m, "Dec 1, Dec 15 and today (Dec 16) are done");
        row.Planned.Should().Be(2m, "Dec 17 and Dec 31 are planned; Nov 30 and Jan 1 are outside the period");
    }

    [Fact]
    public async Task DoneAndPlanned_UseTheLocalDate_WhenUtcIsStillYesterday()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Shift(1, JusticeB3World.MorningType, Dec(15), 10);
        world.Shift(1, JusticeB3World.MorningType, Dec(16), 10);
        world.Shift(1, JusticeB3World.MorningType, Dec(17), 10);
        world.Save();
        // 2026-12-15 22:30 UTC is 2026-12-16 00:30 at +02:00.
        var clock = new FixedClock(new DateTimeOffset(2026, 12, 15, 22, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(2));

        var row = Person(await TableAsync(world, clock: clock), 1);

        row.Done.Should().Be(2m, "Dec 16 is today at the local clock");
        row.Planned.Should().Be(1m);
    }

    // ---------------- buckets and details ----------------

    [Fact]
    public async Task Buckets_PutEachShiftTypeInItsColumn()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.ShiftType(101, "NIGHT", 0, 8);
        world.ShiftType(102, "EVENING", 16, 0);
        world.ShiftType(103, "MIDDAY", 13, 20);
        world.ShiftType(104, "ALLDAY", 0, 0);
        foreach (var type in new[] { 100, 101, 102, 103, 104 }) world.Shift(1, type, Dec(3), 10);
        world.Save();

        var table = await TableAsync(world);
        var row = Person(table, 1);

        table.BreakdownColumns.Should().Equal(ShiftBucket.Morning, ShiftBucket.Afternoon, ShiftBucket.Middle, ShiftBucket.Night, ShiftBucket.Other);
        row.Breakdown.Select(c => c.Bucket).Should().Equal(table.BreakdownColumns);
        row.Breakdown.Select(c => c.Total).Should().Equal(1, 1, 1, 1, 1);
        row.Total.Should().Be(5m);
        row.Breakdown.Should().OnlyContain(c => c.Expected == 0.25m, "each bucket's expected figure is its level total over all four people");
    }

    [Fact]
    public async Task Details_ListEachShiftTypeWithItsName_ByBucketThenName()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.ShiftType(105, "ALPHA", 9, 17, nameEn: "Alpha");
        world.ShiftType(101, "NIGHT", 0, 8, nameEn: "Nite");
        world.Shift(1, JusticeB3World.MorningType, Dec(3), 10);
        world.Shift(1, JusticeB3World.MorningType, Dec(4), 10);
        world.Shift(1, JusticeB3World.MorningType, Dec(20), 10);
        world.Shift(1, 105, Dec(5), 10);
        world.Shift(1, 101, Dec(6), 10);
        world.Save();

        var details = Person(await TableAsync(world), 1).Details;

        details.Select(d => (d.Bucket, d.Name, d.Done, d.Planned)).Should().Equal(
            (ShiftBucket.Morning, "Alpha", 1, 0),
            (ShiftBucket.Morning, "MORNING", 2, 1),
            (ShiftBucket.Night, "Nite", 1, 0));
    }

    // ---------------- average and tags ----------------

    [Fact]
    public async Task Average_AndTags_WithFourPeople()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Morning(1, 10);
        world.Morning(2, 4);
        world.Morning(3, 4);
        world.Morning(4, 2);
        world.Save();

        var table = await TableAsync(world);

        table.CountedPeople.Should().Be(4);
        table.LevelTotal.Should().Be(20m);
        table.Average.Should().Be(5m);
        table.FlagsEnabled.Should().BeTrue();
        Person(table, 1).Flag.Should().Be(FlagDirection.Over);
        Person(table, 4).Flag.Should().Be(FlagDirection.Under);
        Person(table, 2).Flag.Should().Be(FlagDirection.None, "one below the average is under the two-shift floor");
        Person(table, 1).Expected.Should().Be(5m);
        Person(table, 1).Difference.Should().Be(5m);
        table.Summary.Kind.Should().Be(FairnessSummaryKind.Outliers);
        table.Rows.Select(r => r.Id).Should().Equal(RowIds1To4, "ordered by total, then name");
    }

    [Fact]
    public async Task Tags_AreOff_WithThreePeople_ButTheNumbersStay()
    {
        using var world = new JusticeB3World();
        world.Basic(people: 3);
        world.Morning(1, 10);
        world.Morning(2, 4);
        world.Morning(3, 1);
        world.Save();

        var table = await TableAsync(world);

        table.CountedPeople.Should().Be(3);
        table.Average.Should().Be(5m);
        table.FlagsEnabled.Should().BeFalse();
        table.Rows.Should().OnlyContain(r => r.Flag == FlagDirection.None);
        Person(table, 1).Difference.Should().Be(5m);
        table.Summary.Kind.Should().Be(FairnessSummaryKind.TooFew);
    }

    // ---------------- job-type options, missing scope ----------------

    [Fact]
    public async Task JobTypeOptions_EqualWhatGetJobTypesForMoleculeAsyncOffers()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.JobType(2, "Beta", sortOrder: 5);
        world.JobType(3, "Area wide first", sortOrder: -1);
        world.JobType(4, "Retired");
        world.Seed.JobTypes.Find(4)!.IsActive = false;
        world.JobType(5, "Other molecule", moleculeId: 7);
        world.Save();

        using var db = world.NewDb();
        var view = await world.ShiftsBuilder(db).BuildAsync(JusticeB3World.ShiftsQuery(), FairnessAccess.None, default);
        var service = new JobTypeService(db, Mock.Of<IHierarchyService>(), Mock.Of<ILogger<JobTypeService>>(), Mock.Of<IStringLocalizer<SharedResources>>());
        var offered = await service.GetJobTypesForMoleculeAsync(JusticeB3World.MoleculeId);

        view.JobTypeOptions.Select(o => o.Id).Should().Equal(offered.Select(j => j.Id));
        view.JobTypeOptions.Select(o => o.Name).Should().Equal(offered.Select(j => OrgNames.Display(j.Name, j.DisplayName)));
        view.JobTypeOptions.Should().NotBeEmpty();
        view.IsTech.Should().BeFalse();
    }

    [Fact]
    public async Task AMissingMoleculeId_GivesAnEmptyView_AndDoesNotThrow()
    {
        using var world = new JusticeB3World();
        world.Basic();
        using var db = world.NewDb();
        var builder = world.ShiftsBuilder(db);

        var none = await builder.BuildAsync(JusticeB3World.ShiftsQuery(moleculeId: null), FairnessAccess.None, default);
        var unknown = await builder.BuildAsync(JusticeB3World.ShiftsQuery(moleculeId: 999), FairnessAccess.None, default);

        none.Tables.Should().BeEmpty();
        unknown.Tables.Should().BeEmpty();
        unknown.JobTypeOptions.Should().BeEmpty();
    }

    // ---------------- compare ----------------

    [Fact]
    public async Task Compare_BothBuildsGiveTheSameDomIds_EvenWhenOnePeriodIsEmpty()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Morning(1, 3);
        world.Save();
        using var db = world.NewDb();
        var builder = world.ShiftsBuilder(db);

        var now = await builder.BuildAsync(JusticeB3World.ShiftsQuery(), FairnessAccess.None, default);
        var then = await builder.BuildAsync(
            JusticeB3World.ShiftsQuery(period: new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false)),
            FairnessAccess.None, default);

        now.Tables.Single().Id.Should().Be(then.Tables.Single().Id);
        now.Tables.Single().Rows.Select(r => r.DomId).Should().BeEquivalentTo(then.Tables.Single().Rows.Select(r => r.DomId));
        then.Tables.Single().Rows.Should().HaveCount(4, "an empty period still lists the pool");
    }

    [Fact]
    public async Task Compare_APersonWithWorkOnlyInThen_KeepsTheirRow_WithNowZero()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Morning(1, 2);
        world.Shift(2, JusticeB3World.MorningType, new DateOnly(2026, 11, 5), 10);
        world.Save();
        using var db = world.NewDb();

        var view = await world.Service(db).GetFairnessViewAsync(
            JusticeB3World.ShiftsQuery(compare: JusticeB3World.November), FairnessAccess.None);

        var two = Person(view.Tables.Single(), 2);
        two.Total.Should().Be(0m);
        two.Then!.Total.Should().Be(1m);
        two.Then.Change.Should().Be(-1m);
        view.Tables.Single().Then!.Average.Should().Be(0.25m);
    }

    // ---------------- the old roster ----------------

    [Fact]
    public async Task People_SameRosterAsUsersInMolecule()
    {
        // One job type, no test desk: the new pool IS the old UsersInMolecule roster.
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(11, "Beta");
        world.User(21, 11, "Beta one");
        world.User(22, 11, "Beta two");
        world.User(91, 10, "Not a shifter", doesShifts: false);
        world.User(92, 10, "Group", accountType: AccountType.GroupUser);
        world.User(93, 11, "Gone", active: false);
        world.Desk(99, "HQ", hq: true);
        world.User(95, 99, "HQ person");
        world.Save();
        using var db = world.NewDb();
        var service = world.Service(db);
        var old = await service.GetJusticeViewAsync(new JusticeQuery(
            JusticeScope.Molecule, JusticeB3World.MoleculeId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31),
            JusticeWorkType.Shift, ExcludeExemptShifts: false, Level: JusticeLevel.UsersInMolecule));

        var table = (await service.GetFairnessViewAsync(JusticeB3World.ShiftsQuery(), FairnessAccess.None)).Tables.Single();

        old.Rows.Select(r => r.Id).Should().NotBeEmpty();
        RowIds(table).Should().Equal(old.Rows.Select(r => r.Id).OrderBy(i => i));

        // A mixed fixture: a second job type and a seeded test desk. The new roster is a subset of the old one.
        world.JobType(2, "Other");
        world.User(31, 10, "Other job type", jobTypeId: 2);
        world.Desk(98, "Seeded", slug: "test-company-empty");
        world.User(32, 98, "Seeded person");
        world.Save();
        using var db2 = world.NewDb();
        var service2 = world.Service(db2);
        var oldMixed = await service2.GetJusticeViewAsync(new JusticeQuery(
            JusticeScope.Molecule, JusticeB3World.MoleculeId, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31),
            JusticeWorkType.Shift, ExcludeExemptShifts: false, Level: JusticeLevel.UsersInMolecule));
        var newMixed = (await service2.GetFairnessViewAsync(JusticeB3World.ShiftsQuery(), FairnessAccess.None)).Tables.Single();

        oldMixed.Rows.Select(r => r.Id).Should().Contain(RowIds31And32, "the old roster ignores job types and seeded test desks");
        RowIds(newMixed).Should().BeSubsetOf(oldMixed.Rows.Select(r => r.Id));
        RowIds(newMixed).Should().NotContain(RowIds31And32);
    }
}

internal static class ShiftsFairnessBuilderTestExtensions
{
    /// <summary>Reads left to right: <c>(await TableAsync(world)).Let(RowIds)</c>.</summary>
    public static TResult Let<T, TResult>(this T value, Func<T, TResult> selector) => selector(value);
}
