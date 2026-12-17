using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The Shifts tab, Desks mode and the <c>DeskId</c> drill (plan 4.7 step 7b, R10, 7.7). Same pool, same assignments and same
/// buckets as People mode; one row per counted desk of the molecule, attributed to the person's HOME desk. Real SQLite through a
/// tenant-filtered context pinned to desk 10. The G3 data (desks S = 10, L = 20, Z = 30) comes from <see cref="JusticeB3World"/>.
/// </summary>
public class ShiftsDesksModeTests
{
    private static async Task<FairnessTable> DesksAsync(JusticeB3World world, FairnessBasis basis = FairnessBasis.BySize,
        FairnessAccess? access = null, FairnessPeriod? period = null)
    {
        using var db = world.NewDb();
        var view = await world.ShiftsBuilder(db).BuildAsync(
            JusticeB3World.ShiftsQuery(period, FairnessRowsMode.Desks, basis), access ?? FairnessAccess.None, default);
        return view.Tables.Should().ContainSingle().Subject;
    }

    private static FairnessRow Desk(FairnessTable table, int id) => table.Rows.Single(r => r.DomId == $"d{id}");

    private static string Number(decimal value) => FairnessFormat.Average(value, FairnessUnit.Shifts);

    private static string Signed(decimal value) => FairnessFormat.SignedDifference(value, FairnessUnit.Shifts);

    [Fact]
    public async Task HomeDeskAttribution_AShiftOnAnotherDesksInstanceCountsForTheHomeDesk()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(11, "Beta");
        foreach (var id in new[] { 21, 22, 23, 24 }) world.User(id, 11, $"B{id}");
        // User 1 lives on desk 10 and works three shifts that sit on desk 11's instances (both provenance stamps are 11).
        world.Morning(1, 3, instanceDesk: 11);
        world.Save();

        var table = await DesksAsync(world);

        Desk(table, 10).Total.Should().Be(3m);
        Desk(table, 11).Total.Should().Be(0m);
    }

    [Fact]
    public async Task Eligible_IsDoesShiftsAndTheJobType_OfTheDesksOwnPeople()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.JobType(2, "Other");
        world.User(5, 10, "Not a shifter", doesShifts: false);
        world.User(6, 10, "Other job type", jobTypeId: 2);
        world.User(7, 10, "Group", accountType: AccountType.GroupUser);
        world.User(8, 10, "Gone", active: false);
        world.Save();

        var desk = Desk(await DesksAsync(world), 10);

        desk.People.Should().Be(4, "U1..U4 only");
    }

    [Fact]
    public async Task SumOfDeskTotals_EqualsTheSumOfThePeopleTotals()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        using var db = world.NewDb();
        var builder = world.ShiftsBuilder(db);

        var people = (await builder.BuildAsync(JusticeB3World.ShiftsQuery(), FairnessAccess.None, default)).Tables.Single();
        var desks = (await builder.BuildAsync(JusticeB3World.ShiftsQuery(rows: FairnessRowsMode.Desks), FairnessAccess.None, default)).Tables.Single();

        desks.LevelTotal.Should().Be(people.LevelTotal).And.Be(108m);
        desks.Rows.Sum(r => r.Total).Should().Be(people.Rows.Sum(r => r.Total));
        desks.CountedPeople.Should().Be(people.CountedPeople).And.Be(27);
        desks.Rows.Sum(r => r.People).Should().Be(27);
        desks.Average.Should().Be(people.Average);
    }

    [Fact]
    public async Task ADeskWithNoEligiblePeople_StaysGreyed_AndOutOfTheEqualShare()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Morning(1, 6);
        world.Desk(11, "Empty desk");
        world.User(21, 11, "Z1", doesShifts: false);
        world.User(22, 11, "Z2", doesShifts: false);
        world.Save();

        var table = await DesksAsync(world, FairnessBasis.EqualShare, JusticeB3World.Access(desks: [10, 11]));

        var empty = Desk(table, 11);
        empty.People.Should().Be(0);
        empty.Total.Should().Be(0m);
        empty.Expected.Should().Be(0m);
        empty.DifferencePercent.Should().BeNull();
        empty.Flag.Should().Be(FlagDirection.None);
        empty.IsDrillable.Should().BeFalse("nobody to look at");
        empty.IsLocked.Should().BeFalse("greyed is not locked");
        table.GroupsWithPeople.Should().Be(1);
        table.EqualShare.Should().Be(6m, "the empty desk is not a divisor");
        Desk(table, 10).Expected.Should().Be(6m);
    }

    [Fact]
    public async Task HeadquartersAndSeededTestDesks_AreNotRows()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(99, "HQ", hq: true);
        world.Desk(98, "Seeded", slug: "multi-test-a");
        world.User(95, 99, "HQ person");
        world.User(96, 98, "Seeded person");
        world.Morning(95, 2, instanceDesk: 99);
        world.Morning(96, 2, instanceDesk: 98);
        world.Save();

        var table = await DesksAsync(world);

        table.Rows.Select(r => r.DomId).Should().Equal("d10");
        table.LevelTotal.Should().Be(0m);
    }

    [Fact]
    public async Task ExportKey_IsTheEnglishCompanyName_InEveryCulture()
    {
        using var world = new JusticeB3World();
        world.Basic();
        var desk = world.Seed.Companies.Find(10)!;
        desk.DisplayName = "Alpha Display";
        desk.NameHe = "אלפא";
        world.Save();

        Desk(await DesksAsync(world), 10).ExportKey.Should().Be("Alpha");
        using (UiCulture.Set("he-IL"))
            Desk(await DesksAsync(world), 10).ExportKey.Should().Be("Alpha");
    }

    [Fact]
    public async Task TheDeskName_FollowsTheUiCulture()
    {
        using var world = new JusticeB3World();
        world.Basic();
        var desk = world.Seed.Companies.Find(10)!;
        desk.DisplayName = "Alpha Display";
        desk.NameHe = "אלפא";
        world.Save();

        Desk(await DesksAsync(world), 10).Name.Should().Be("Alpha Display");
        using (UiCulture.Set("he-IL"))
            Desk(await DesksAsync(world), 10).Name.Should().Be("אלפא");
    }

    [Fact]
    public async Task ALockedDesk_KeepsItsNumbers_ButIsNotDrillable()
    {
        using var world = new JusticeB3World();
        world.Golden3();

        var locked = await DesksAsync(world, access: FairnessAccess.None);
        var open = await DesksAsync(world, access: JusticeB3World.Access(desks: [10]));

        var lockedS = Desk(locked, 10);
        lockedS.IsDrillable.Should().BeFalse();
        lockedS.IsLocked.Should().BeTrue();
        Desk(locked, 20).IsLocked.Should().BeTrue();
        lockedS.Total.Should().Be(35m, "the numbers are shown even when the row is not a link");
        lockedS.People.Should().Be(7);

        Desk(open, 10).IsDrillable.Should().BeTrue();
        Desk(open, 10).IsLocked.Should().BeFalse();
        Desk(open, 20).IsLocked.Should().BeTrue("only S is in the drillable set");
        Desk(open, 10).Total.Should().Be(lockedS.Total);
    }

    [Fact]
    public async Task TheDeskIdDrill_ListsOneDesksPeople_ButKeepsTheMoleculeAverageAndFlags()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        world.AddDeskT();
        using var db = world.NewDb();
        var builder = world.ShiftsBuilder(db);

        var s = (await builder.BuildAsync(JusticeB3World.ShiftsQuery(deskId: JusticeB3World.DeskS), FairnessAccess.None, default)).Tables.Single();
        s.Rows.Should().HaveCount(7).And.OnlyContain(r => r.Id >= 1001 && r.Id <= 1007);
        s.CountedPeople.Should().Be(30, "the whole pool, not the desk");
        s.LevelTotal.Should().Be(129m);
        Number(s.Average).Should().Be("4.3");
        s.FlagsEnabled.Should().BeTrue();

        // T has three people (a table of its own would print no tags): measured against the molecule it still tags them.
        var t = (await builder.BuildAsync(JusticeB3World.ShiftsQuery(deskId: JusticeB3World.DeskT), FairnessAccess.None, default)).Tables.Single();
        t.Rows.Should().HaveCount(3);
        t.CountedPeople.Should().Be(30);
        t.FlagsEnabled.Should().BeTrue();
        Number(t.Rows[0].Expected).Should().Be("4.3");
        t.Rows.Should().OnlyContain(r => r.Flag == FlagDirection.Over, "7 shifts against the molecule's 4.3");
        t.Title.Should().Be(new FairnessName(null, "T", null), "the drilled desk's literal name");
    }

    [Fact]
    public async Task Cells_ExpectedPerBucket_FollowTheBasis()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        var access = JusticeB3World.Access(desks: [10, 20, 30]);

        var equal = await DesksAsync(world, FairnessBasis.EqualShare, access);

        FairnessCell Cell(FairnessRow row, ShiftBucket bucket) => row.Breakdown.Single(c => c.Bucket == bucket);
        Number(equal.EqualShare!.Value).Should().Be("54.0");
        // Night level 38 over two desks = 19.0 each; Morning level 70 = 35.0 each.
        Number(Cell(Desk(equal, 10), ShiftBucket.Night).Expected).Should().Be("19.0");
        Signed(Cell(Desk(equal, 10), ShiftBucket.Night).Difference).Should().Be("−4.0");
        Cell(Desk(equal, 10), ShiftBucket.Night).Flag.Should().Be(FlagDirection.None);
        Number(Cell(Desk(equal, 20), ShiftBucket.Night).Expected).Should().Be("19.0");
        Signed(Cell(Desk(equal, 20), ShiftBucket.Night).Difference).Should().Be("+4.0");
        Number(Cell(Desk(equal, 10), ShiftBucket.Morning).Expected).Should().Be("35.0");
        Signed(Cell(Desk(equal, 10), ShiftBucket.Morning).Difference).Should().Be("−15.0");
        Cell(Desk(equal, 10), ShiftBucket.Morning).Flag.Should().Be(FlagDirection.Under);
        Cell(Desk(equal, 20), ShiftBucket.Morning).Flag.Should().Be(FlagDirection.Over);
        Desk(equal, 10).Breakdown.Select(c => c.Bucket).Should().Equal(equal.BreakdownColumns);

        var bySize = await DesksAsync(world, FairnessBasis.BySize, access);
        Number(Cell(Desk(bySize, 10), ShiftBucket.Night).Expected).Should().Be("9.9");
        Number(Cell(Desk(bySize, 20), ShiftBucket.Morning).Expected).Should().Be("51.9");
    }

    [Fact]
    public async Task ADeskWithFewerThanFourPeople_GetsNoTag_AndOthersAreMeasuredAgainstTheNewLevel()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        world.AddDeskT();

        var table = await DesksAsync(world, FairnessBasis.BySize, JusticeB3World.Access(desks: [10, 20, 30, 40]));

        table.LevelTotal.Should().Be(129m);
        table.CountedPeople.Should().Be(30);
        Number(table.Average).Should().Be("4.3");
        Number(table.EqualShare!.Value).Should().Be("43.0");
        var t = Desk(table, 40);
        t.People.Should().Be(3);
        FairnessFormat.TotalCell(t.Done, t.Planned, FairnessUnit.Shifts).Should().Be("21 = 18 + 3");
        Number(t.Expected).Should().Be("12.9");
        Signed(t.Difference).Should().Be("+8.1");
        FairnessFormat.Percent(t.DifferencePercent).Should().Be("+63%");
        t.Flag.Should().Be(FlagDirection.None, "a desk of three is never tagged");
        Number(Desk(table, 10).Expected).Should().Be("30.1");
        Desk(table, 10).Flag.Should().Be(FlagDirection.None);
        Number(Desk(table, 20).Expected).Should().Be("86.0");
    }

    [Fact]
    public async Task Compare_GivesEachDeskItsThenFigures_TotalAndPerBucket()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        world.GoldenThen();
        using var db = world.NewDb();

        var table = (await world.Service(db).GetFairnessViewAsync(
            JusticeB3World.ShiftsQuery(rows: FairnessRowsMode.Desks, compare: JusticeB3World.November),
            JusticeB3World.Access(desks: [10, 20, 30]))).Tables.Single();

        var s = Desk(table, 10);
        s.Then!.Total.Should().Be(28m);
        Number(s.Then.Expected).Should().Be("28.0");
        var sMorning = s.Then.Breakdown.Single(c => c.Bucket == ShiftBucket.Morning);
        sMorning.Total.Should().Be(28);
        Number(sMorning.Expected).Should().Be("28.0");
        s.Then.Breakdown.Single(c => c.Bucket == ShiftBucket.Night).Total.Should().Be(0);

        var l = Desk(table, 20);
        l.Then!.Total.Should().Be(80m);
        Number(l.Then.Breakdown.Single(c => c.Bucket == ShiftBucket.Morning).Expected).Should().Be("80.0");
        table.Then!.LevelTotal.Should().Be(108m);
    }

    [Fact]
    public async Task BothPeriodsBuildTheSameDomIds()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        var november = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

        var now = await DesksAsync(world);
        var then = await DesksAsync(world, period: november);

        now.Rows.Select(r => r.DomId).Should().BeEquivalentTo(then.Rows.Select(r => r.DomId));
        now.Rows.Select(r => r.DomId).Should().BeEquivalentTo("d10", "d20", "d30");
        then.Rows.Should().OnlyContain(r => r.Total == 0m, "nothing happened in November");
    }

    [Fact]
    public async Task ADeskRow_ListsItsDetails_PerShiftType()
    {
        using var world = new JusticeB3World();
        world.Golden3();

        var s = Desk(await DesksAsync(world), 10);

        s.Details.Select(d => (d.Bucket, d.Name, d.Done, d.Planned)).Should().Equal(
            (ShiftBucket.Morning, "MORNING", 17, 3),
            (ShiftBucket.Night, "NIGHT", 13, 2));

        // One detail per shift TYPE (plan 4.7 step 7b), merged by type id and never by display name: two types that share a name
        // in one bucket stay two details, each with its own counts, in a fixed order (type id breaks the tie).
        using var twins = new JusticeB3World();
        twins.Basic(people: 2);
        twins.ShiftType(105, "MORNING_B", 8, 16, nameEn: "MORNING");
        twins.Shift(1, JusticeB3World.MorningType, new DateOnly(2026, 12, 3), 10);
        twins.Shift(2, 105, new DateOnly(2026, 12, 4), 10);
        twins.Shift(2, 105, new DateOnly(2026, 12, 5), 10);
        twins.Save();

        Desk(await DesksAsync(twins), 10).Details.Select(d => (d.Bucket, d.Name, d.Done, d.Planned)).Should().Equal(
            (ShiftBucket.Morning, "MORNING", 1, 0),
            (ShiftBucket.Morning, "MORNING", 2, 0));
    }
}
