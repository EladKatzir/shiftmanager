using System.Globalization;
using FluentAssertions;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Average, flag rule, chip text, percent, summary kinds and the bar scale (plan §4.4), on the golden tables
/// G2a-G2e (§7.4). Pure maths: no database.
/// </summary>
public class FairnessMathTests
{
    private static void UnderCultures(string name, Action act)
    {
        var culture = CultureInfo.CurrentCulture;
        var ui = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(name);
            act();
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
            CultureInfo.CurrentUICulture = ui;
        }
    }

    // ---- Average ---------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 0, 0)]    // 0 people -> 0, never a division by zero
    [InlineData(24, 4, 6)]   // G2a: 10 + 6 + 4 + 4 over 4 people
    public void Average_IsTheSumOverThePeople_AndZeroForNoPeople(double sum, int people, double expected)
    {
        FairnessMath.Average((decimal)sum, people).Should().Be((decimal)expected);
    }

    // ---- G2e: person cells -------------------------------------------------------------------------------------

    [Theory]
    [InlineData(5, 1, 3.0, FlagDirection.Over)]    // 6: +3.0, +100%
    [InlineData(3, 0, 0.0, FlagDirection.None)]    // 3: 0.0
    [InlineData(1, 0, -2.0, FlagDirection.Under)]  // 1: -2.0, -67%, 2 >= the 2-shift floor
    [InlineData(2, 0, -1.0, FlagDirection.None)]   // 2: -1.0, -33%, 1 < the 2-shift floor
    public void PersonCell_G2e_AverageIsOverCountedPeople_AndTheCellKeepsTheTwoShiftFloor(
        int done, int planned, double difference, FlagDirection flag)
    {
        // Morning counts 6, 3, 1, 2 of the four G2a people: Σ 12 ÷ 4 counted people = 3.0 (not ÷ the cell holders).
        var cell = FairnessMath.PersonCell(ShiftBucket.Morning, done, planned, bucketLevelTotal: 12m,
            countedPeople: 4, flagsEnabled: true);

        cell.Expected.Should().Be(3.0m);
        cell.Difference.Should().Be((decimal)difference);
        cell.Flag.Should().Be(flag);
        cell.Total.Should().Be(done + planned);
    }

    // ---- The flag rule ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(10, 8, true, FlagDirection.Over)]      // G2b: exactly 25% of 8 and exactly 2 units -> flagged
    [InlineData(6, 8, true, FlagDirection.Under)]      // G2b mirror: -2.0, -25%
    [InlineData(124.9, 100, true, FlagDirection.None)] // 24.9% (>= 2 units) -> not
    [InlineData(22, 20, true, FlagDirection.None)]     // 2 units but only 10% -> not
    [InlineData(5.9, 4, true, FlagDirection.None)]     // 47.5% but 1.9 units -> not
    [InlineData(3, 0, true, FlagDirection.None)]       // expected 0 -> no flag
    [InlineData(10, 8, false, FlagDirection.None)]     // flags switched off for the table -> none
    public void Flag_NeedsQuarterOfExpectedAndTwoShifts(double total, double expected, bool enabled, FlagDirection flag)
    {
        FairnessMath.Flag((decimal)total, (decimal)expected, FairnessUnit.Shifts, enabled).Should().Be(flag);
    }

    [Theory]
    [InlineData(100, 60, FlagDirection.None)]   // +40 min = +67%, but under the 60-minute floor
    [InlineData(120, 60, FlagDirection.Over)]   // +60 min = +100%, exactly the floor
    public void Flag_ChoresUseASixtyMinuteFloor(double totalMinutes, double expectedMinutes, FlagDirection flag)
    {
        FairnessMath.MinUnits(FairnessUnit.Minutes).Should().Be(60m);
        FairnessMath.Flag((decimal)totalMinutes, (decimal)expectedMinutes, FairnessUnit.Minutes, true).Should().Be(flag);
    }

    [Theory]
    [InlineData(3, false)]   // G2d: 3 people -> numbers printed, no tags
    [InlineData(4, true)]
    public void FlagsEnabled_PersonTables_NeedFourPeople(int countedPeople, bool enabled)
    {
        FairnessMath.FlagsEnabled(isGroupTable: false, countedPeople, groupsWithPeople: countedPeople).Should().Be(enabled);
    }

    [Theory]
    [InlineData(4, 2, true)]
    [InlineData(4, 1, false)]   // one group only: nothing to compare it with
    [InlineData(3, 2, false)]
    public void FlagsEnabled_GroupTables_NeedFourPeopleAndTwoGroups(int countedPeople, int groups, bool enabled)
    {
        FairnessMath.FlagsEnabled(isGroupTable: true, countedPeople, groups).Should().Be(enabled);
    }

    // ---- Chip text ---------------------------------------------------------------------------------------------

    [Fact]
    public void ChipText_IsSignedWithAUnicodeMinus_RoundsAwayFromZero_AndUsesHoursForMinutes()
    {
        UnderCultures("en-US", () =>
        {
            FairnessMath.ChipText(4m, FairnessUnit.Shifts).Should().Be("+4");
            FairnessMath.ChipText(-3m, FairnessUnit.Shifts).Should().Be("−3");   // U+2212, not a hyphen
            FairnessMath.ChipText(2.5m, FairnessUnit.Shifts).Should().Be("+3");       // away from zero
            FairnessMath.ChipText(-2.5m, FairnessUnit.Days).Should().Be("−3");
            FairnessMath.ChipText(90m, FairnessUnit.Minutes).Should().Be("+1.5h");
            FairnessMath.ChipText(-90m, FairnessUnit.Minutes).Should().Be("−1.5h");
            FairnessMath.ChipText(480m, FairnessUnit.Minutes).Should().Be("+8h");     // DurationFormat drops ".0"
        });
        UnderCultures("he-IL", () =>
        {
            FairnessMath.ChipText(90m, FairnessUnit.Minutes).Should().Be("+1.5ש׳");   // +1.5ש׳
            FairnessMath.ChipText(4m, FairnessUnit.Shifts).Should().Be("+4");
        });
    }

    // ---- Percent -----------------------------------------------------------------------------------------------

    [Fact]
    public void Percent_IsNullWhenExpectedIsZero_ElseTheSignedShareOfExpected()
    {
        FairnessMath.Percent(5m, 0m).Should().BeNull();
        FairnessMath.Percent(0m, 0m).Should().BeNull();
        FairnessMath.Percent(10m, 6m)!.Value.Should().BeApproximately(66.666666m, 0.0001m);    // G2a Dana +67%
        FairnessMath.Percent(4m, 6m)!.Value.Should().BeApproximately(-33.333333m, 0.0001m);    // G2a -33%
        FairnessMath.Percent(6m, 6m)!.Value.Should().Be(0m);
    }

    // ---- Summary -----------------------------------------------------------------------------------------------

    [Fact]
    public void Summarize_ChecksTheKindsInOrder()
    {
        var four = FairnessTestData.PersonTable("t", FairnessUnit.Shifts,
            (1, "A", 10m), (2, "B", 6m), (3, "C", 4m), (4, "D", 4m)).Rows;
        var flat = FairnessTestData.PersonTable("t", FairnessUnit.Shifts,
            (1, "A", 5m), (2, "B", 5m), (3, "C", 5m), (4, "D", 5m)).Rows;

        // NoPeople wins over everything, even when the level total is 0.
        FairnessMath.Summarize([], 0, 0, 0m, false).Kind.Should().Be(FairnessSummaryKind.NoPeople);
        // NoWork before TooFew: 2 people and nothing done.
        FairnessMath.Summarize([], 2, 2, 0m, false).Kind.Should().Be(FairnessSummaryKind.NoWork);
        // TooFew before OneGroup / Even.
        FairnessMath.Summarize(four, 3, 3, 24m, false).Kind.Should().Be(FairnessSummaryKind.TooFew);
        // OneGroup only on group tables.
        FairnessMath.Summarize(four, 6, 1, 24m, true).Kind.Should().Be(FairnessSummaryKind.OneGroup);
        FairnessMath.Summarize(flat, 4, 4, 20m, false).Kind.Should().Be(FairnessSummaryKind.Even);
        FairnessMath.Summarize(four, 4, 4, 24m, false).Kind.Should().Be(FairnessSummaryKind.Outliers);
    }

    [Fact]
    public void Summarize_G2a_G2c_NamesTheOutliers_AndCutsAtThreeNamesWithAMoreCount()
    {
        // G2a: 10, 6, 4, 4 (average 6.0): "Above the average (6.0): Dana (+4)." / "Below the average (6.0): Avi (-2), Noa (-2)."
        var g2a = FairnessTestData.PersonTable("t", FairnessUnit.Shifts,
            (1, "Dana", 10m), (2, "Bea", 6m), (3, "Avi", 4m), (4, "Noa", 4m));
        var summary = FairnessMath.Summarize(g2a.Rows, g2a.CountedPeople, g2a.GroupsWithPeople, g2a.LevelTotal, false);

        summary.Kind.Should().Be(FairnessSummaryKind.Outliers);
        summary.Over.Select(m => (m.Name, m.Difference)).Should().Equal(("Dana", 4m));
        summary.Under.Select(m => (m.Name, m.Difference)).Should().Equal(("Avi", -2m), ("Noa", -2m));
        (summary.MoreOver, summary.MoreUnder).Should().Be((0, 0));
        FairnessFormat.ValueText(g2a.Average, FairnessUnit.Shifts).Should().Be("6.0");
        FairnessMath.ChipText(summary.Over[0].Difference, FairnessUnit.Shifts).Should().Be("+4");
        FairnessMath.ChipText(summary.Under[0].Difference, FairnessUnit.Shifts).Should().Be("−2");

        // G2c: 5, 3, 3, 3 (average 3.5): everyone is close to the average.
        var g2c = FairnessTestData.PersonTable("t", FairnessUnit.Shifts,
            (1, "A", 5m), (2, "B", 3m), (3, "C", 3m), (4, "D", 3m));
        FairnessMath.Summarize(g2c.Rows, g2c.CountedPeople, g2c.GroupsWithPeople, g2c.LevelTotal, false)
            .Kind.Should().Be(FairnessSummaryKind.Even);
        FairnessFormat.ValueText(g2c.Average, FairnessUnit.Shifts).Should().Be("3.5");

        // The cut: five people at 20 and twenty at 0 (average 4.0) -> five over, twenty under; three names each.
        var people = Enumerable.Range(1, 25)
            .Select(i => (i, $"P{i:00}", i <= 5 ? 20m : 0m)).ToArray();
        var wide = FairnessTestData.PersonTable("t", FairnessUnit.Shifts, people);
        var cut = FairnessMath.Summarize(wide.Rows, wide.CountedPeople, wide.GroupsWithPeople, wide.LevelTotal, false);

        cut.Over.Should().HaveCount(3);
        cut.MoreOver.Should().Be(2);
        cut.Under.Should().HaveCount(3);
        cut.MoreUnder.Should().Be(17);
    }

    // ---- Scale -------------------------------------------------------------------------------------------------

    [Fact]
    public void ScaleMax_HasAFloorOfOne_AndIncludesTheExpectedTick()
    {
        // An all-zero level still draws a bar scale (floor 1).
        var zeros = FairnessTestData.PersonTable("t", FairnessUnit.Shifts, (1, "A", 0m), (2, "B", 0m));
        FairnessMath.ScaleMax(zeros.Rows).Should().Be(1m);

        // The tick can sit beyond every bar: totals 0 and 2 against an expected of 7 -> 7.
        var rows = new[]
        {
            FairnessTestData.PersonRow(1, "A", 2m, 0m, average: 7m),
            FairnessTestData.PersonRow(2, "B", 0m, 0m, average: 7m),
        };
        FairnessMath.ScaleMax(rows).Should().Be(7m);

        // Not-counted rows take part too (they are drawn on the same scale): a 9-shift greyed row stretches it.
        var greyed = FairnessTestData.PersonRow(3, "C", 9m, 0m, average: 7m);
        FairnessMath.ScaleMax(rows.Concat(new[] { greyed })).Should().Be(9m);
    }
}
