using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The hand-computed golden datasets G3, G4 (Shifts) and G5, G5c (Chores) of the Justice plan (section 7.4), built through the
/// real entities on real SQLite and read through the real builders. Every golden number is asserted exactly as the plan prints
/// it, through <see cref="FairnessFormat"/>. The data springs the plan's traps (both provenance stamps on L for one S shift,
/// eligible people with no shifts, a non-DoesShifts person with shifts, an HQ desk and a seeded test desk), and the database
/// context is tenant-filtered (viewed desk S), so a builder that forgets IgnoreQueryFilters loses L's rows and fails.
/// "Today" is Wednesday 2026-12-16; the period is December 2026; the compare period is November 2026.
/// </summary>
public class GoldenShiftsChoresTests
{
    private static readonly int[] ExpectedSTotals = { 7, 0, 7, 6, 6, 6, 3 };
    private static readonly int[] AllDesks = { JusticeB3World.DeskS, JusticeB3World.DeskL, JusticeB3World.DeskZ };

    private static FairnessRow Row(FairnessTable table, string domId) => table.Rows.Concat(table.NotCounted).Single(r => r.DomId == domId);

    private static string Average(decimal value) => FairnessFormat.Average(value, FairnessUnit.Shifts);

    private static string Diff(decimal value) => FairnessFormat.SignedDifference(value, FairnessUnit.Shifts);

    private static FairnessCell Cell(FairnessRow row, ShiftBucket bucket) => row.Breakdown.Single(c => c.Bucket == bucket);

    // ---------------- G3 People mode ----------------

    [Fact]
    public async Task G3_PeopleMode_TwentySevenPeople_AverageFour_SumOneHundredEight()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        using var db = world.NewDb();

        var view = await world.ShiftsBuilder(db).BuildAsync(JusticeB3World.ShiftsQuery(), FairnessAccess.None, default);

        var table = view.Tables.Should().ContainSingle().Subject;
        table.Unit.Should().Be(FairnessUnit.Shifts);
        table.RowKind.Should().Be(FairnessRowKind.Person);
        table.BreakdownColumns.Should().Equal(ShiftBucket.Morning, ShiftBucket.Afternoon, ShiftBucket.Middle, ShiftBucket.Night, ShiftBucket.Other);
        table.Rows.Should().HaveCount(27);
        table.NotCounted.Should().BeEmpty();
        table.CountedPeople.Should().Be(27);
        table.LevelTotal.Should().Be(108m);
        table.Rows.Sum(r => r.Total).Should().Be(108m, "the sum of the people's totals is the sum of the desk totals");
        Average(table.Average).Should().Be("4.0");
        table.FlagsEnabled.Should().BeTrue();
        table.BasisApplies.Should().BeFalse();
        table.EqualShare.Should().BeNull();

        // Every golden person total, by id: S1..S7 = 7, 0, 7, 6, 6, 6, 3; L1 = 5, L2..L18 = 4, L19 and L20 = 0.
        for (var i = 1; i <= 7; i++)
            Row(table, $"p{JusticeB3World.SUserId(i)}").Total.Should().Be(ExpectedSTotals[i - 1], $"S{i}");
        for (var i = 1; i <= 20; i++)
            Row(table, $"p{JusticeB3World.LUserId(i)}").Total.Should().Be(JusticeB3World.LTotal(i), $"L{i}");

        // The trap person S1: 7 = 6 + 1, one of the 6 sits on an instance stamped with L on both columns.
        var s1 = Row(table, $"p{JusticeB3World.SUserId(1)}");
        FairnessFormat.TotalCell(s1.Done, s1.Planned, FairnessUnit.Shifts).Should().Be("7 = 6 + 1");
        s1.Flag.Should().Be(FlagDirection.Over);
        Diff(s1.Difference).Should().Be("+3.0");
        FairnessFormat.Percent(s1.DifferencePercent).Should().Be("+75%");
        Cell(s1, ShiftBucket.Morning).Total.Should().Be(5);
        Cell(s1, ShiftBucket.Night).Total.Should().Be(2);
        Cell(s1, ShiftBucket.Afternoon).Total.Should().Be(0);

        // S2 did nothing: still a row, 0 = 0 + 0, under the average.
        var s2 = Row(table, $"p{JusticeB3World.SUserId(2)}");
        FairnessFormat.TotalCell(s2.Done, s2.Planned, FairnessUnit.Shifts).Should().Be("0 = 0 + 0");
        s2.Flag.Should().Be(FlagDirection.Under);
        FairnessFormat.Percent(s2.DifferencePercent).Should().Be("−100%");

        // L1: +1.0 and +25% but under the two-shift floor, so no tag.
        var l1 = Row(table, $"p{JusticeB3World.LUserId(1)}");
        Diff(l1.Difference).Should().Be("+1.0");
        l1.Flag.Should().Be(FlagDirection.None);

        // Never in a table: S's non-DoesShifts person, Z's people, the HQ person, the seeded test-desk person.
        table.Rows.Select(r => r.Id).Should().NotContain(new[] { JusticeB3World.SNonDoerId, 3001, 3002, 9901, 9801 });
    }

    // ---------------- G3 Desks mode, both bases ----------------

    [Fact]
    public async Task G3_DesksMode_BySize_GivesTheGoldenNumbers_RowsAndCells()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        using var db = world.NewDb();

        var view = await world.ShiftsBuilder(db).BuildAsync(
            JusticeB3World.ShiftsQuery(rows: FairnessRowsMode.Desks, basis: FairnessBasis.BySize),
            JusticeB3World.Access(desks: AllDesks), default);

        var table = view.Tables.Should().ContainSingle().Subject;
        table.RowKind.Should().Be(FairnessRowKind.Desk);
        table.BasisApplies.Should().BeTrue();
        table.Basis.Should().Be(FairnessBasis.BySize);
        table.LevelTotal.Should().Be(108m);
        table.CountedPeople.Should().Be(27);
        table.GroupsWithPeople.Should().Be(2);
        Average(table.Average).Should().Be("4.0");
        Average(table.EqualShare!.Value).Should().Be("54.0");
        table.FlagsEnabled.Should().BeTrue();
        table.Rows.Select(r => r.DomId).Should().BeEquivalentTo("d10", "d20", "d30");

        var s = Row(table, "d10");
        s.People.Should().Be(7);
        FairnessFormat.TotalCell(s.Done, s.Planned, FairnessUnit.Shifts).Should().Be("35 = 30 + 5");
        Average(s.PerPerson).Should().Be("5.0");
        Average(s.Expected).Should().Be("28.0");
        Diff(s.Difference).Should().Be("+7.0");
        FairnessFormat.Percent(s.DifferencePercent).Should().Be("+25%");
        s.Flag.Should().Be(FlagDirection.Over, "the edge: 7 is exactly 25% of 28");

        var l = Row(table, "d20");
        l.People.Should().Be(20);
        FairnessFormat.TotalCell(l.Done, l.Planned, FairnessUnit.Shifts).Should().Be("73 = 60 + 13");
        Average(l.PerPerson).Should().Be("3.7");
        Average(l.Expected).Should().Be("80.0");
        Diff(l.Difference).Should().Be("−7.0");
        FairnessFormat.Percent(l.DifferencePercent).Should().Be("−9%");
        l.Flag.Should().Be(FlagDirection.None, "7 is less than 25% of 80");

        // Z: people but nobody eligible. Greyed, in no average.
        var z = Row(table, "d30");
        z.People.Should().Be(0);
        z.Total.Should().Be(0m);
        z.Expected.Should().Be(0m);
        z.DifferencePercent.Should().BeNull();
        z.Flag.Should().Be(FlagDirection.None);
        z.IsDrillable.Should().BeFalse();
        z.IsLocked.Should().BeFalse("a greyed row is not a locked one");

        // Cells, by size: Night S 9.9 / +5.1 / +52% over; Night L 28.1 / -5.1 / -18%; Morning S 18.1 / +1.9 / +10%; Morning L 51.9 / -1.9 / -4%.
        AssertCell(Cell(s, ShiftBucket.Night), 15, "9.9", "+5.1", "+52%", FlagDirection.Over);
        AssertCell(Cell(l, ShiftBucket.Night), 23, "28.1", "−5.1", "−18%", FlagDirection.None);
        AssertCell(Cell(s, ShiftBucket.Morning), 20, "18.1", "+1.9", "+10%", FlagDirection.None);
        AssertCell(Cell(l, ShiftBucket.Morning), 50, "51.9", "−1.9", "−4%", FlagDirection.None);
    }

    [Fact]
    public async Task G3_DesksMode_EqualShare_EveryDeskExpectsFiftyFour()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        using var db = world.NewDb();

        var view = await world.ShiftsBuilder(db).BuildAsync(
            JusticeB3World.ShiftsQuery(rows: FairnessRowsMode.Desks, basis: FairnessBasis.EqualShare),
            JusticeB3World.Access(desks: AllDesks), default);

        var table = view.Tables.Single();
        table.Basis.Should().Be(FairnessBasis.EqualShare);
        table.LevelTotal.Should().Be(108m, "the basis changes arithmetic, never the totals");

        var s = Row(table, "d10");
        FairnessFormat.TotalCell(s.Done, s.Planned, FairnessUnit.Shifts).Should().Be("35 = 30 + 5");
        Average(s.Expected).Should().Be("54.0");
        Diff(s.Difference).Should().Be("−19.0");
        FairnessFormat.Percent(s.DifferencePercent).Should().Be("−35%");
        s.Flag.Should().Be(FlagDirection.Under);

        var l = Row(table, "d20");
        FairnessFormat.TotalCell(l.Done, l.Planned, FairnessUnit.Shifts).Should().Be("73 = 60 + 13");
        Average(l.Expected).Should().Be("54.0");
        Diff(l.Difference).Should().Be("+19.0");
        FairnessFormat.Percent(l.DifferencePercent).Should().Be("+35%");
        l.Flag.Should().Be(FlagDirection.Over);

        Row(table, "d30").Expected.Should().Be(0m, "an empty desk is left out of the division");
    }

    // ---------------- G3 / G4 compare ----------------

    [Fact]
    public async Task G3_G4_Compare_GivesThenAndChange_PerDesk_AndPerPerson()
    {
        using var world = new JusticeB3World();
        world.Golden3();
        world.GoldenThen();
        using var db = world.NewDb();
        var service = world.Service(db);

        var desks = await service.GetFairnessViewAsync(
            JusticeB3World.ShiftsQuery(rows: FairnessRowsMode.Desks, compare: JusticeB3World.November),
            JusticeB3World.Access(desks: AllDesks));

        var table = desks.Tables.Single();
        table.Then.Should().NotBeNull();
        table.Then!.LevelTotal.Should().Be(108m);
        Average(table.Then.Average).Should().Be("4.0");
        Average(table.Then.EqualShare!.Value).Should().Be("54.0");

        var s = Row(table, "d10");
        s.Then!.Total.Should().Be(28m);
        s.Then.Change.Should().Be(7m);
        Average(s.Then.Expected).Should().Be("28.0", "by size, S's fair share then was 28.0 as well");
        var l = Row(table, "d20");
        l.Then!.Total.Should().Be(80m);
        l.Then.Change.Should().Be(-7m);
        Row(table, "d30").Then!.Total.Should().Be(0m);

        var people = await service.GetFairnessViewAsync(
            JusticeB3World.ShiftsQuery(compare: JusticeB3World.November), FairnessAccess.None);
        var peopleTable = people.Tables.Single();
        Average(peopleTable.Then!.Average).Should().Be("4.0");
        var s1 = Row(peopleTable, $"p{JusticeB3World.SUserId(1)}");
        s1.Then!.Total.Should().Be(4m);
        s1.Then.Change.Should().Be(3m, "7 now, 4 then");
        var s2 = Row(peopleTable, $"p{JusticeB3World.SUserId(2)}");
        s2.Then!.Total.Should().Be(4m);
        s2.Then.Change.Should().Be(-4m, "0 now, 4 then");
        var l1 = Row(peopleTable, $"p{JusticeB3World.LUserId(1)}");
        l1.Then!.Change.Should().Be(1m);
        Row(peopleTable, $"p{JusticeB3World.LUserId(19)}").Then!.Change.Should().Be(-4m);

        // Flags and the summary come from "now" only: S1 is still over the NOW average.
        s1.Flag.Should().Be(FlagDirection.Over);
    }

    // ---------------- G5 Chores: not doing chores ----------------

    private static string Hours(decimal minutes) => FairnessFormat.Average(minutes, FairnessUnit.Minutes);

    private static string HoursDiff(decimal minutes) => FairnessFormat.SignedDifference(minutes, FairnessUnit.Minutes);

    [Fact]
    public async Task G5_ChoresPeopleLevel_FourCounted_EGreyedOutOfTheAverage()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        using var db = world.NewDb();

        var view = await JusticeB3World.ChoresBuilder(db).BuildAsync(
            JusticeB3World.ChoresQuery(new ChoresPath(1, 1, JusticeB3World.ChoreDesk)), FairnessAccess.None, default);

        var table = view.Tables.Should().ContainSingle().Subject;
        table.RowKind.Should().Be(FairnessRowKind.Person);
        table.Unit.Should().Be(FairnessUnit.Minutes);
        table.BasisApplies.Should().BeFalse();
        table.NotCountedCollapsed.Should().BeFalse();
        table.Rows.Select(r => r.Id).Should().BeEquivalentTo(new[] { JusticeB3World.PersonA, JusticeB3World.PersonB, JusticeB3World.PersonC, JusticeB3World.PersonD });
        table.LevelTotal.Should().Be(1920m);
        table.CountedPeople.Should().Be(4);
        Hours(table.Average).Should().Be("8.0");
        table.FlagsEnabled.Should().BeTrue();

        var a = Row(table, $"p{JusticeB3World.PersonA}");
        FairnessFormat.TotalCell(a.Done, a.Planned, FairnessUnit.Minutes).Should().Be("16.0 = 16.0 + 0.0");
        a.ItemCount.Should().Be(2);
        HoursDiff(a.Difference).Should().Be("+8.0");
        FairnessFormat.Percent(a.DifferencePercent).Should().Be("+100%");
        a.Flag.Should().Be(FlagDirection.Over);

        var d = Row(table, $"p{JusticeB3World.PersonD}");
        FairnessFormat.TotalCell(d.Done, d.Planned, FairnessUnit.Minutes).Should().Be("0.0 = 0.0 + 0.0");
        d.ItemCount.Should().Be(0);
        HoursDiff(d.Difference).Should().Be("−8.0");
        FairnessFormat.Percent(d.DifferencePercent).Should().Be("−100%");
        d.Flag.Should().Be(FlagDirection.Under);

        foreach (var id in new[] { JusticeB3World.PersonB, JusticeB3World.PersonC })
        {
            var row = Row(table, $"p{id}");
            FairnessFormat.TotalCell(row.Done, row.Planned, FairnessUnit.Minutes).Should().Be("8.0 = 8.0 + 0.0");
            HoursDiff(row.Difference).Should().Be("0.0");
            FairnessFormat.Percent(row.DifferencePercent).Should().Be("0%");
            row.Flag.Should().Be(FlagDirection.None);
        }

        // E: not a chore-doer. Greyed, 8.0 h and one chore shown, nothing expected, out of the average.
        var e = table.NotCounted.Should().ContainSingle().Subject;
        e.Id.Should().Be(JusticeB3World.PersonE);
        FairnessFormat.TotalCell(e.Done, e.Planned, FairnessUnit.Minutes).Should().Be("8.0 = 8.0 + 0.0");
        e.ItemCount.Should().Be(1);
        e.People.Should().Be(0);
        e.Expected.Should().Be(0m);
        e.DifferencePercent.Should().BeNull();
        e.Flag.Should().Be(FlagDirection.None);

        // The sentence data: A is over (+8h), D is under (-8h).
        table.Summary.Kind.Should().Be(FairnessSummaryKind.Outliers);
        table.Summary.Over.Should().ContainSingle().Which.Should().Be(new FairnessMention("A", 480m));
        table.Summary.Under.Should().ContainSingle().Which.Should().Be(new FairnessMention("D", -480m));
    }

    [Fact]
    public async Task G5_ChoresDeskLevel_PeopleFour_ThirtyTwoHours_ItemCountFour_NotCountedPeopleOne()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        using var db = world.NewDb();

        var view = await JusticeB3World.ChoresBuilder(db).BuildAsync(
            JusticeB3World.ChoresQuery(new ChoresPath(1, 1, null)), FairnessAccess.None, default);

        var table = view.Tables.Should().ContainSingle().Subject;
        table.RowKind.Should().Be(FairnessRowKind.Desk);
        table.BasisApplies.Should().BeTrue();
        table.NotCountedPeople.Should().Be(1, "E holds a chore but does not do chores");
        table.LevelTotal.Should().Be(1920m, "E's 8.0 h is not in the level");
        table.CountedPeople.Should().Be(4);

        var desk = table.Rows.Should().ContainSingle().Subject;
        desk.DomId.Should().Be($"d{JusticeB3World.ChoreDesk}");
        desk.ExportKey.Should().Be("S");
        desk.People.Should().Be(4, "not 5");
        FairnessFormat.TotalCell(desk.Done, desk.Planned, FairnessUnit.Minutes).Should().Be("32.0 = 32.0 + 0.0");
        Hours(desk.PerPerson).Should().Be("8.0");
        desk.ItemCount.Should().Be(4, "A 2 + B 1 + C 1 + D 0; E's chore is not counted");
        desk.IsLocked.Should().BeTrue("the viewer holds no drill right on this desk");
        desk.IsDrillable.Should().BeFalse();
    }

    [Fact]
    public async Task G5_ChoresMoleculeAndJobTypeRows_ThirtyTwoHours_PeopleFour_ItemCountFour_EExcludedAtEveryLevel()
    {
        using var world = new JusticeB3World();
        world.Golden5(secondJobType: true);
        using var db = world.NewDb();
        var builder = JusticeB3World.ChoresBuilder(db);

        // Job-type level: Alhut = the golden group; "Second" has one doer with no chores (keeps the level from collapsing).
        var jobTypes = (await builder.BuildAsync(JusticeB3World.ChoresQuery(), FairnessAccess.None, default)).Tables.Single();
        jobTypes.RowKind.Should().Be(FairnessRowKind.JobType);
        jobTypes.NotCountedPeople.Should().Be(1);
        var jobType = Row(jobTypes, "j1");
        jobType.People.Should().Be(4);
        FairnessFormat.TotalCell(jobType.Done, jobType.Planned, FairnessUnit.Minutes).Should().Be("32.0 = 32.0 + 0.0", "not 40.0");
        Hours(jobType.PerPerson).Should().Be("8.0");
        jobType.ItemCount.Should().Be(4);
        jobType.IsDrillable.Should().BeTrue("a job-type row is always a link");

        // Molecule level of that job type.
        var molecules = (await builder.BuildAsync(JusticeB3World.ChoresQuery(new ChoresPath(1, null, null)), FairnessAccess.None, default)).Tables.Single();
        molecules.RowKind.Should().Be(FairnessRowKind.Molecule);
        molecules.NotCountedPeople.Should().Be(1);
        var molecule = molecules.Rows.Should().ContainSingle().Subject;
        molecule.DomId.Should().Be("m1");
        molecule.ExportKey.Should().Be("Golden A");
        molecule.People.Should().Be(4);
        FairnessFormat.TotalCell(molecule.Done, molecule.Planned, FairnessUnit.Minutes).Should().Be("32.0 = 32.0 + 0.0");
        Hours(molecule.PerPerson).Should().Be("8.0");
        molecule.ItemCount.Should().Be(4);
        molecule.IsLocked.Should().BeTrue();
    }

    [Fact]
    public async Task G5c_ChoresCompare_ThenOnlyAHadOneChore()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        world.Golden5Then();
        using var db = world.NewDb();
        var service = world.Service(db);

        var people = (await service.GetFairnessViewAsync(
            JusticeB3World.ChoresQuery(new ChoresPath(1, 1, JusticeB3World.ChoreDesk), compare: JusticeB3World.November),
            FairnessAccess.None)).Tables.Single();

        Hours(people.Then!.Average).Should().Be("2.0", "caption: average then 2.0 now 8.0");
        Hours(people.Average).Should().Be("8.0");
        var a = Row(people, $"p{JusticeB3World.PersonA}");
        Hours(a.Then!.Total).Should().Be("8.0");
        FairnessFormat.SignedChange(a.Then.Change, FairnessUnit.Minutes).Should().Be("+8.0");
        foreach (var id in new[] { JusticeB3World.PersonB, JusticeB3World.PersonC })
        {
            var row = Row(people, $"p{id}");
            Hours(row.Then!.Total).Should().Be("0.0");
            FairnessFormat.SignedChange(row.Then.Change, FairnessUnit.Minutes).Should().Be("+8.0");
        }
        var d = Row(people, $"p{JusticeB3World.PersonD}");
        Hours(d.Then!.Total).Should().Be("0.0");
        FairnessFormat.SignedChange(d.Then.Change, FairnessUnit.Minutes).Should().Be("0.0");
        var e = Row(people, $"p{JusticeB3World.PersonE}");
        Hours(e.Then!.Total).Should().Be("0.0", "E's greyed row compares too");
        FairnessFormat.SignedChange(e.Then.Change, FairnessUnit.Minutes).Should().Be("+8.0");
        a.Flag.Should().Be(FlagDirection.Over, "flags come from now only");

        var desk = (await service.GetFairnessViewAsync(
            JusticeB3World.ChoresQuery(new ChoresPath(1, 1, null), compare: JusticeB3World.November),
            FairnessAccess.None)).Tables.Single().Rows.Single();
        Hours(desk.Then!.Total).Should().Be("8.0");
        FairnessFormat.SignedChange(desk.Then.Change, FairnessUnit.Minutes).Should().Be("+24.0");
        Hours(desk.Then.Total / desk.People).Should().Be("2.0", "then per person");
    }

    private static void AssertCell(FairnessCell cell, int total, string expected, string difference, string percent, FlagDirection flag)
    {
        cell.Total.Should().Be(total);
        Average(cell.Expected).Should().Be(expected);
        Diff(cell.Difference).Should().Be(difference);
        FairnessFormat.Percent(FairnessMath.Percent(cell.Total, cell.Expected)).Should().Be(percent);
        cell.Flag.Should().Be(flag);
    }
}
