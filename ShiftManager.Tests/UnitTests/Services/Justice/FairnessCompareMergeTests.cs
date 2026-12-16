using FluentAssertions;
using ShiftManager.Services;
using static ShiftManager.Tests.UnitTests.Services.Justice.FairnessTestData;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// R11 — the pure compare merge (plan §4.2): tables matched by <c>Id</c>, rows by <c>DomId</c>
/// (never by order or by name), "then" figures attached to the "now" rows, "a row with nothing in the other
/// period counts 0", a row only in "then" dropped. Golden data G4 / G4b (§7.4). The four "ported" cases keep the
/// intents of the retired <c>GetComparisonViewAsync_*</c> tests.
/// </summary>
public class FairnessCompareMergeTests
{
    private static readonly FairnessCompare Cmp =
        new(FairnessCompareKind.Previous, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

    private static readonly string[] PersonIds = { "p1", "p2", "p3", "p4" };

    private static FairnessView Now(params FairnessTable[] tables) => View(Query(), tables);

    private static FairnessView Then(params FairnessTable[] tables)
        => View(Query(period: new FairnessPeriod(FairnessPeriodKind.Custom, Cmp.From, Cmp.To, false)), tables);

    private static FairnessRow Row(FairnessView v, string domId)
        => v.Tables.SelectMany(t => t.Rows.Concat(t.NotCounted)).Single(r => r.DomId == domId);

    // ---- G4b ---------------------------------------------------------------------------------------------------

    [Fact]
    public void G4b_RowsAreMatchedByDomId_NotByOrderOrName()
    {
        // now: p1 "Dana Cohen" 10, p2 "Avi" 6, p3 "Dana Cohen" 4, p4 "Noa" 4 (average 6.0)
        var now = PersonTable("shifts", FairnessUnit.Shifts, (1, "Dana Cohen", 10m), (2, "Avi", 6m), (3, "Dana Cohen", 4m), (4, "Noa", 4m));
        // then, in its OWN sorted order: p3 9, p2 5, p4 2, p1 0 (average 4.0)
        var then = PersonTable("shifts", FairnessUnit.Shifts, (3, "Dana Cohen", 9m), (2, "Avi", 5m), (4, "Noa", 2m), (1, "Dana Cohen", 0m));

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        var rows = merged.Tables.Single().Rows;
        rows.Select(r => r.DomId).Should().Equal("p1", "p2", "p3", "p4");     // now's order
        (Row(merged, "p1").Then!.Total, Row(merged, "p1").Then!.Change).Should().Be((0m, 10m));
        (Row(merged, "p2").Then!.Total, Row(merged, "p2").Then!.Change).Should().Be((5m, 1m));
        (Row(merged, "p3").Then!.Total, Row(merged, "p3").Then!.Change).Should().Be((9m, -5m));
        (Row(merged, "p4").Then!.Total, Row(merged, "p4").Then!.Change).Should().Be((2m, 2m));
        // Caption: "Average then 4.0 -> now 6.0".
        merged.Tables.Single().Then!.Average.Should().Be(4.0m);
        merged.Tables.Single().Average.Should().Be(6.0m);
    }

    // ---- Ported GetComparisonViewAsync_* intents (4) -------------------------------------------------------------

    [Fact]
    public void Ported_TheChangeIsNowMinusThen_AndZeroWhenBothPeriodsAreEmpty()
    {
        // CompanyA: 3 now, 5 then -> -2. CompanyB: 0 in both -> 0.
        var now = Table("t", FairnessUnit.Shifts, FairnessRowKind.Desk,
            [GroupRow("d1", 1, FairnessRowKind.Desk, "CoA", 3m, 0m, 4, 3m), GroupRow("d2", 2, FairnessRowKind.Desk, "CoB", 0m, 0m, 4, 3m)], true);
        var then = Table("t", FairnessUnit.Shifts, FairnessRowKind.Desk,
            [GroupRow("d1", 1, FairnessRowKind.Desk, "CoA", 5m, 0m, 4, 2.5m), GroupRow("d2", 2, FairnessRowKind.Desk, "CoB", 0m, 0m, 4, 2.5m)], true);

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        Row(merged, "d1").Then!.Change.Should().Be(-2m);
        Row(merged, "d2").Then!.Change.Should().Be(0m);
        Row(merged, "d1").Then!.Total.Should().Be(5m);
    }

    [Fact]
    public void Ported_MergedRowsKeepTheirOrderAndFields_AndTheThenViewIsNotTouched()
    {
        var now = PersonTable("t", FairnessUnit.Shifts, (7, "Zed", 9m), (3, "Amy", 5m), (5, "Kim", 1m), (9, "Lou", 1m));
        var then = PersonTable("t", FairnessUnit.Shifts, (7, "Zed", 1m), (3, "Amy", 1m), (5, "Kim", 1m), (9, "Lou", 1m));
        var nowView = Now(now);
        var thenView = Then(then);

        var merged = FairnessCompareMerge.Merge(nowView, thenView, Cmp);

        var before = now.Rows;
        var after = merged.Tables.Single().Rows;
        after.Select(r => r.DomId).Should().Equal(before.Select(r => r.DomId));          // the same order
        for (var i = 0; i < before.Count; i++)
        {
            after[i].Then.Should().NotBeNull($"row {after[i].DomId} must carry its then figures");
            after[i].Should().BeEquivalentTo(before[i], o => o.Excluding(r => r.Then), "every other field is untouched");
        }
        // The inputs are not mutated: the "now" rows stay without Then, the "then" view is as it came.
        now.Rows.Should().OnlyContain(r => r.Then == null);
        then.Rows.Should().OnlyContain(r => r.Then == null);
        merged.Query.Compare.Should().Be(Cmp);
    }

    [Fact]
    public void Ported_TenNowAgainstSixThen_IsAChangeOfFour()
    {
        var now = PersonTable("t", FairnessUnit.Shifts, (1, "U1", 10m));
        var then = PersonTable("t", FairnessUnit.Shifts, (1, "U1", 6m));

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        Row(merged, "p1").Then!.Change.Should().Be(4m);
        Row(merged, "p1").Then!.Total.Should().Be(6m);
    }

    [Fact]
    public void Ported_ARowWithNoWorkInTheOtherPeriod_GetsThenZero_AndChangeEqualToNow()
    {
        var withCells = PersonRow(2, "Only now", done: 4m, planned: 1m, average: 3m,
            breakdown: [Cell(ShiftBucket.Morning, 3, 1, 2m), Cell(ShiftBucket.Night, 1, 0, 1m)]);
        var now = Table("t", FairnessUnit.Shifts, FairnessRowKind.Person,
            [PersonRow(1, "Both", 2m, 0m, 3m), withCells], isGroupTable: false);
        var then = Table("t", FairnessUnit.Shifts, FairnessRowKind.Person,
            [PersonRow(1, "Both", 2m, 0m, 1m)], isGroupTable: false);

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        var t = Row(merged, "p2").Then!;
        (t.Total, t.Expected, t.Change).Should().Be((0m, 0m, 5m));
        t.Breakdown.Select(c => (c.Bucket, c.Total)).Should().Equal((ShiftBucket.Morning, 0), (ShiftBucket.Night, 0));   // zero cells
    }

    // ---- Where rows are looked up --------------------------------------------------------------------------------

    [Fact]
    public void RowsAreMatchedInBothRowsAndNotCounted()
    {
        // Hours: A is counted, E is greyed (not a chore-doer) in both periods; B moved from NotCounted (then) to Rows (now).
        var now = Table("t", FairnessUnit.Minutes, FairnessRowKind.Person,
            [PersonRow(1, "A", 480m, 0m, 240m), PersonRow(2, "B", 0m, 0m, 240m)], false,
            notCounted: [PersonRow(5, "E", 480m, 0m, 0m)]);
        var then = Table("t", FairnessUnit.Minutes, FairnessRowKind.Person,
            [PersonRow(1, "A", 480m, 0m, 120m)], false,
            notCounted: [PersonRow(5, "E", 0m, 0m, 0m), PersonRow(2, "B", 240m, 0m, 0m)]);

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        Row(merged, "p5").Then!.Change.Should().Be(480m);           // E: then 0.0 -> now 8.0 h, found in NotCounted
        Row(merged, "p5").Then!.Total.Should().Be(0m);
        merged.Tables.Single().NotCounted.Single().Then.Should().NotBeNull();
        Row(merged, "p2").Then!.Total.Should().Be(240m);            // found although it sat in the other list
        Row(merged, "p2").Then!.Change.Should().Be(-240m);
    }

    [Fact]
    public void ARowOnlyInThen_IsDropped()
    {
        var now = PersonTable("t", FairnessUnit.Shifts, (1, "A", 3m), (2, "B", 3m));
        var then = PersonTable("t", FairnessUnit.Shifts, (1, "A", 2m), (2, "B", 2m), (9, "Gone", 40m));

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        merged.Tables.Single().Rows.Select(r => r.DomId).Should().Equal("p1", "p2");
        merged.Tables.Single().NotCounted.Should().BeEmpty();
        // The table still carries then's own level figures.
        merged.Tables.Single().Then!.LevelTotal.Should().Be(44m);
    }

    // ---- Table level ---------------------------------------------------------------------------------------------

    [Fact]
    public void TablesAreMatchedById_AndCarryThenAverageLevelTotalAndEqualShare()
    {
        FairnessTable Desks(string id, decimal s, decimal l) => Table(id, FairnessUnit.Shifts, FairnessRowKind.Desk,
            [GroupRow("d1", 1, FairnessRowKind.Desk, "S", s, 0m, 7, 0m), GroupRow("d2", 2, FairnessRowKind.Desk, "L", l, 0m, 20, 0m)], true);
        var nowA = Desks("a", 35m, 73m);
        var nowB = Desks("b", 10m, 10m);
        var thenA = Desks("a", 20m, 60m);       // level 80, 27 people, 2 groups -> equal share 40
        var thenB = Desks("b", 1m, 1m);

        // then's tables come in the opposite order.
        var merged = FairnessCompareMerge.Merge(Now(nowA, nowB), Then(thenB, thenA), Cmp);

        merged.Tables.Select(t => t.Id).Should().Equal("a", "b");
        var a = merged.Tables[0].Then!;
        a.Period.Should().Be(Cmp);
        a.LevelTotal.Should().Be(80m);
        a.Average.Should().Be(80m / 27m);
        a.EqualShare.Should().Be(40m);
        merged.Tables[1].Then!.LevelTotal.Should().Be(2m);
        merged.Tables[1].Then!.EqualShare.Should().Be(1m);

        // A table the "then" view lacks counts 0 there; an equal share exists only where the now table has one.
        var lone = FairnessCompareMerge.Merge(
            Now(Desks("c", 1m, 1m), PersonTable("d", FairnessUnit.Shifts, (1, "A", 1m))), Then(), Cmp);
        lone.Tables[0].Then.Should().Be(new FairnessTableThen(Cmp, 0m, 0m, 0m));       // group table: equal share 0
        lone.Tables[1].Then.Should().Be(new FairnessTableThen(Cmp, 0m, 0m, null));     // person table: none
    }

    [Fact]
    public void FlagsSummaryAndScale_StayThoseOfTheNowPeriod()
    {
        var now = PersonTable("t", FairnessUnit.Shifts, (1, "Dana", 10m), (2, "Bea", 6m), (3, "Avi", 4m), (4, "Noa", 4m));
        var then = PersonTable("t", FairnessUnit.Shifts, (1, "Dana", 0m), (2, "Bea", 0m), (3, "Avi", 0m), (4, "Noa", 0m));

        var merged = FairnessCompareMerge.Merge(Now(now), Then(then), Cmp);

        var table = merged.Tables.Single();
        table.Rows.Select(r => r.Flag).Should().Equal(now.Rows.Select(r => r.Flag));
        table.Summary.Should().Be(now.Summary);
        table.FlagsEnabled.Should().Be(now.FlagsEnabled);
        table.ScaleMax.Should().Be(now.ScaleMax);
        table.Average.Should().Be(now.Average);
        table.Rows.Select(r => r.Expected).Should().Equal(now.Rows.Select(r => r.Expected));
    }

    // ---- G4: the golden people and desks numbers -----------------------------------------------------------------

    [Fact]
    public void G4_PeopleAndDesks_GiveTheGoldenThenAndChange()
    {
        // People: now 10, 6, 4, 4 (average 6.0); then 7, 6, 5, 0 (average 4.5).
        var nowPeople = PersonTable("shifts", FairnessUnit.Shifts, (1, "A", 10m), (2, "B", 6m), (3, "C", 4m), (4, "D", 4m));
        var thenPeople = PersonTable("shifts", FairnessUnit.Shifts, (1, "A", 7m), (2, "B", 6m), (3, "C", 5m), (4, "D", 0m));

        var people = FairnessCompareMerge.Merge(Now(nowPeople), Then(thenPeople), Cmp);

        PersonIds.Select(id => (Row(people, id).Then!.Total, Row(people, id).Then!.Change))
            .Should().Equal((7m, 3m), (6m, 0m), (5m, -1m), (0m, 4m));
        people.Tables.Single().Then!.Average.Should().Be(4.5m);       // "Average then 4.5 -> now 6.0"
        people.Tables.Single().Average.Should().Be(6.0m);
        people.Tables.Single().Rows.Select(r => r.Flag)               // flags from "now" only (G2a)
            .Should().Equal(FlagDirection.Over, FlagDirection.None, FlagDirection.Under, FlagDirection.Under);

        // Desks, by size: now S 35 (fair share 28.0) and L 73 (80.0); then S 28 (fair share 28.0, difference 0) and L 80.
        var nowDesks = Table("shifts", FairnessUnit.Shifts, FairnessRowKind.Desk,
            [GroupRow("d1", 1, FairnessRowKind.Desk, "S", 30m, 5m, 7, 28m, FlagDirection.Over),
             GroupRow("d2", 2, FairnessRowKind.Desk, "L", 60m, 13m, 20, 80m)], true);
        var thenDesks = Table("shifts", FairnessUnit.Shifts, FairnessRowKind.Desk,
            [GroupRow("d1", 1, FairnessRowKind.Desk, "S", 28m, 0m, 7, 28m),
             GroupRow("d2", 2, FairnessRowKind.Desk, "L", 80m, 0m, 20, 80m)], true);

        var desks = FairnessCompareMerge.Merge(Now(nowDesks), Then(thenDesks), Cmp);

        var s = Row(desks, "d1");
        var l = Row(desks, "d2");
        (s.Then!.Total, s.Then.Expected, s.Then.Change).Should().Be((28m, 28m, 7m));     // "then 28 -> now 35 (+7)"
        (l.Then!.Total, l.Then.Expected, l.Then.Change).Should().Be((80m, 80m, -7m));
        (s.Then.Total / s.People).Should().Be(4.0m);                                     // "then per person" 28 / 7
    }
}
