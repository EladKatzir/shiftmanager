using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// R9 — the basis of a group row: "By size" (a group's fair share follows its eligible people) and "Equal share"
/// (every group that has eligible people carries the same). Golden data G3 / G3b / G3c (plan §7.4) and the §4.4
/// worked example, as pure maths. The last nine cases are the ported intents of the retired
/// <c>JusticeServiceFairnessBasisTests</c> (5, the 2 / 4 / 6 fixture) and <c>JusticeServiceSharesAndDrillTests</c> (4).
/// </summary>
public class GroupBasisTests
{
    // G3: desk S 7 people, 35 shifts (30 + 5, Morning 20 / Night 15); desk L 20 people, 73 shifts (60 + 13,
    // Morning 50 / Night 23). One molecule, one job type: level 108 shifts, 27 people, 2 groups.
    private const decimal LevelTotal = 108m;
    private const int LevelPeople = 27;
    private const int Groups = 2;

    // ---- New cases (10) ------------------------------------------------------------------------------------------

    [Fact]
    public void G3_BySize_FairShareFollowsEligiblePeople_RowsAndCells()
    {
        var s = FairnessMath.Expected(FairnessBasis.BySize, LevelTotal, LevelPeople, Groups, 7);
        var l = FairnessMath.Expected(FairnessBasis.BySize, LevelTotal, LevelPeople, Groups, 20);

        s.Should().Be(28.0m);
        l.Should().Be(80.0m);
        (35m - s).Should().Be(7.0m);
        (73m - l).Should().Be(-7.0m);
        FairnessMath.Percent(35m, s).Should().Be(25m);
        FairnessMath.Percent(73m, l)!.Value.Should().Be(-8.75m);
        // S sits exactly on the edge (7 = 25% of 28) and is tagged; L is -9% (7 < 25% of 80), not tagged.
        FairnessMath.GroupFlag(35m, s, FairnessUnit.Shifts, tableFlagsEnabled: true, groupPeople: 7).Should().Be(FlagDirection.Over);
        FairnessMath.GroupFlag(73m, l, FairnessUnit.Shifts, tableFlagsEnabled: true, groupPeople: 20).Should().Be(FlagDirection.None);

        // What the table prints (R12).
        FairnessFormat.Average(s, FairnessUnit.Shifts).Should().Be("28.0");
        FairnessFormat.Average(35m / 7, FairnessUnit.Shifts).Should().Be("5.0");
        FairnessFormat.Average(73m / 20, FairnessUnit.Shifts).Should().Be("3.7");      // 3.65, away from zero
        FairnessFormat.SignedDifference(7m, FairnessUnit.Shifts).Should().Be("+7.0");
        FairnessFormat.Percent(FairnessMath.Percent(73m, l)).Should().Be("−9%");

        // Cells: Night level 38, Morning level 70.
        var nightS = FairnessMath.GroupCell(ShiftBucket.Night, 13, 2, FairnessBasis.BySize, 38m, LevelPeople, Groups, 7, true);
        var nightL = FairnessMath.GroupCell(ShiftBucket.Night, 19, 4, FairnessBasis.BySize, 38m, LevelPeople, Groups, 20, true);
        var morningS = FairnessMath.GroupCell(ShiftBucket.Morning, 17, 3, FairnessBasis.BySize, 70m, LevelPeople, Groups, 7, true);
        var morningL = FairnessMath.GroupCell(ShiftBucket.Morning, 41, 9, FairnessBasis.BySize, 70m, LevelPeople, Groups, 20, true);

        nightS.Expected.Should().BeApproximately(9.85185m, 0.0001m);     // 266/27 -> 9.9
        nightS.Difference.Should().BeApproximately(5.14815m, 0.0001m);   // +5.1, +52%
        nightS.Flag.Should().Be(FlagDirection.Over);
        nightL.Expected.Should().BeApproximately(28.14815m, 0.0001m);    // 28.1
        nightL.Difference.Should().BeApproximately(-5.14815m, 0.0001m);  // -5.1, -18%: under the 25%
        nightL.Flag.Should().Be(FlagDirection.None);
        morningS.Expected.Should().BeApproximately(18.14815m, 0.0001m);  // 18.1, +1.9, +10%
        morningS.Flag.Should().Be(FlagDirection.None);
        morningL.Expected.Should().BeApproximately(51.85185m, 0.0001m);  // 51.9, -1.9, -4%
        morningL.Flag.Should().Be(FlagDirection.None);
        FairnessFormat.Average(nightS.Expected, FairnessUnit.Shifts).Should().Be("9.9");
        FairnessFormat.Average(nightL.Expected, FairnessUnit.Shifts).Should().Be("28.1");
        FairnessFormat.Percent(FairnessMath.Percent(nightS.Total, nightS.Expected)).Should().Be("+52%");
        FairnessFormat.Percent(FairnessMath.Percent(nightL.Total, nightL.Expected)).Should().Be("−18%");
        FairnessFormat.Percent(FairnessMath.Percent(morningS.Total, morningS.Expected)).Should().Be("+10%");
        FairnessFormat.Percent(FairnessMath.Percent(morningL.Total, morningL.Expected)).Should().Be("−4%");
    }

    [Fact]
    public void G3_EqualShare_EveryGroupCarriesTheSame_RowsAndCells()
    {
        var s = FairnessMath.Expected(FairnessBasis.EqualShare, LevelTotal, LevelPeople, Groups, 7);
        var l = FairnessMath.Expected(FairnessBasis.EqualShare, LevelTotal, LevelPeople, Groups, 20);

        s.Should().Be(54.0m);
        l.Should().Be(54.0m);
        (35m - s).Should().Be(-19.0m);
        (73m - l).Should().Be(19.0m);
        FairnessFormat.Percent(FairnessMath.Percent(35m, s)).Should().Be("−35%");
        FairnessFormat.Percent(FairnessMath.Percent(73m, l)).Should().Be("+35%");
        // Both desks have >= 4 people and 19 >= 2 shifts: S is below, L above.
        FairnessMath.GroupFlag(35m, s, FairnessUnit.Shifts, true, 7).Should().Be(FlagDirection.Under);
        FairnessMath.GroupFlag(73m, l, FairnessUnit.Shifts, true, 20).Should().Be(FlagDirection.Over);
        // The table-level equal share is the level total over the groups that have people.
        (LevelTotal / Groups).Should().Be(54.0m);

        // Cells: Night level 38 -> 19 each; Morning level 70 -> 35 each.
        var nightS = FairnessMath.GroupCell(ShiftBucket.Night, 13, 2, FairnessBasis.EqualShare, 38m, LevelPeople, Groups, 7, true);
        var nightL = FairnessMath.GroupCell(ShiftBucket.Night, 19, 4, FairnessBasis.EqualShare, 38m, LevelPeople, Groups, 20, true);
        var morningS = FairnessMath.GroupCell(ShiftBucket.Morning, 17, 3, FairnessBasis.EqualShare, 70m, LevelPeople, Groups, 7, true);
        nightS.Expected.Should().Be(19m);
        nightS.Difference.Should().Be(-4m);
        nightS.Flag.Should().Be(FlagDirection.None);       // -4 is 21% of 19: under the 25%
        nightL.Difference.Should().Be(4m);
        nightL.Flag.Should().Be(FlagDirection.None);
        morningS.Expected.Should().Be(35m);
        morningS.Difference.Should().Be(-15m);
        morningS.Flag.Should().Be(FlagDirection.Under);    // -43%, 15 shifts
    }

    [Theory]
    [InlineData(FairnessBasis.BySize, 12.9, 8.1, "+63%")]
    [InlineData(FairnessBasis.EqualShare, 43.0, -22.0, "−51%")]
    public void G3b_SmallDesk_ShowsItsNumbers_ButNoTagBelowFourPeople(FairnessBasis basis, double fairShare, double difference, string percentText)
    {
        // G3 + desk T (3 eligible, 21 shifts = 18 + 3): level 129 shifts, 30 people, 3 groups; average 4.3; equal share 43.0.
        FairnessFormat.Average(FairnessMath.Average(129m, 30), FairnessUnit.Shifts).Should().Be("4.3");
        (129m / 3).Should().Be(43.0m);

        var expected = FairnessMath.Expected(basis, 129m, 30, 3, 3);

        expected.Should().BeApproximately((decimal)fairShare, 0.0001m);
        (21m - expected).Should().BeApproximately((decimal)difference, 0.0001m);
        FairnessFormat.Percent(FairnessMath.Percent(21m, expected)).Should().Be(percentText);
        // The table is flaggable (30 people, 3 groups) and T's gap is big enough...
        FairnessMath.FlagsEnabled(true, 30, 3).Should().BeTrue();
        // (control: a rule without the group-size test would tag it under By size)
        if (basis == FairnessBasis.BySize)
            FairnessMath.Flag(21m, expected, FairnessUnit.Shifts, true).Should().Be(FlagDirection.Over);
        // ...but T has 3 eligible people: numbers shown, tag withheld.
        FairnessMath.GroupFlag(21m, expected, FairnessUnit.Shifts, tableFlagsEnabled: true, groupPeople: 3)
            .Should().Be(FlagDirection.None);
    }

    [Fact]
    public void G3b_SmallGroupCell_IsNeverFlagged()
    {
        // T's Night cell: 14 of its 21 shifts. Night level = 38 + 14 = 52 over 30 people / 3 groups.
        var cell = FairnessMath.GroupCell(ShiftBucket.Night, 12, 2, FairnessBasis.BySize, 52m, 30, 3, groupPeople: 3, tableFlagsEnabled: true);

        cell.Expected.Should().BeApproximately(5.2m, 0.0001m);
        cell.Difference.Should().BeApproximately(8.8m, 0.0001m);     // +169%, far past 25% and 2 shifts
        cell.Flag.Should().Be(FlagDirection.None);                   // ...but the group has only 3 people

        // Control: the same figures for a 4-person group are flagged, so the withholding is the group rule.
        FairnessMath.GroupCell(ShiftBucket.Night, 12, 2, FairnessBasis.BySize, 52m, 30, 3, groupPeople: 4, tableFlagsEnabled: true)
            .Flag.Should().Be(FlagDirection.Over);
    }

    [Fact]
    public void G3c_ADeskWithNoEligiblePeople_ExpectsNothing_UnderBothBases()
    {
        // Desk Z has people but none does shifts: it is in no average and no headcount.
        foreach (var basis in new[] { FairnessBasis.BySize, FairnessBasis.EqualShare })
        {
            var expected = FairnessMath.Expected(basis, LevelTotal, LevelPeople, Groups, groupPeople: 0);

            expected.Should().Be(0m);
            FairnessMath.GroupFlag(0m, expected, FairnessUnit.Shifts, true, 0).Should().Be(FlagDirection.None);
            FairnessMath.Percent(0m, expected).Should().BeNull();
            FairnessFormat.Percent(FairnessMath.Percent(0m, expected)).Should().Be("—");
        }
    }

    [Fact]
    public void EqualShare_LeavesGroupsWithoutPeopleOutOfTheDivision()
    {
        // 3 desks, one of them (Z) without eligible people: groupsWithPeople is 2, so 108 / 2 = 54 (not 108 / 3 = 36).
        FairnessMath.Expected(FairnessBasis.EqualShare, LevelTotal, LevelPeople, groupsWithPeople: 2, groupPeople: 7).Should().Be(54m);
        FairnessMath.Expected(FairnessBasis.EqualShare, LevelTotal, LevelPeople, groupsWithPeople: 2, groupPeople: 20).Should().Be(54m);
        FairnessMath.Expected(FairnessBasis.EqualShare, LevelTotal, LevelPeople, groupsWithPeople: 2, groupPeople: 0).Should().Be(0m);
        // No group with people at all: nothing to share.
        FairnessMath.Expected(FairnessBasis.EqualShare, 0m, 0, 0, 0).Should().Be(0m);
        FairnessMath.Expected(FairnessBasis.BySize, 0m, 0, 0, 0).Should().Be(0m);
    }

    [Fact]
    public void BySize_PercentIsThePerPersonPercent()
    {
        // (group total, group people) against (level total, level people): the % of the fair share equals the
        // % of the per-person figure over the level's per-person average, whatever the data.
        var data = new (decimal Level, int LevelPeople, decimal Total, int People)[]
        {
            (108m, 27, 35m, 7), (108m, 27, 73m, 20), (129m, 30, 21m, 3), (11520m, 12, 5760m, 2),
            (11520m, 12, 2880m, 4), (11520m, 12, 2880m, 6), (97m, 13, 11m, 5), (1m, 40, 1m, 9),
        };

        foreach (var d in data)
        {
            var fair = FairnessMath.Expected(FairnessBasis.BySize, d.Level, d.LevelPeople, 3, d.People);
            var percentOfFairShare = FairnessMath.Percent(d.Total, fair)!.Value;

            var perPerson = d.Total / d.People;
            var average = d.Level / d.LevelPeople;
            var percentPerPerson = (perPerson - average) / average * 100m;

            percentOfFairShare.Should().BeApproximately(percentPerPerson, 0.0000001m, $"{d}");
        }
    }

    [Fact]
    public void GroupFlag_TheTwoUnitFloorIsTheRawGap_NotThePerPersonGap()
    {
        // Eight people, fair share 8.0, total 10: raw +2.0 (25%) reaches the floor even though each person is only +0.25.
        FairnessMath.GroupFlag(10m, 8m, FairnessUnit.Shifts, true, groupPeople: 8).Should().Be(FlagDirection.Over);
        // Four people, fair share 4.0, total 5.9: +47%, but a raw gap of 1.9 shifts is under the floor.
        FairnessMath.GroupFlag(5.9m, 4m, FairnessUnit.Shifts, true, groupPeople: 4).Should().Be(FlagDirection.None);
        // A small group never gets a tag, whatever the gap.
        FairnessMath.GroupFlag(40m, 8m, FairnessUnit.Shifts, true, groupPeople: 3).Should().Be(FlagDirection.None);
        // A table where flags are off tags nobody.
        FairnessMath.GroupFlag(40m, 8m, FairnessUnit.Shifts, false, groupPeople: 8).Should().Be(FlagDirection.None);
    }

    [Fact]
    public void PersonRows_IgnoreTheBasis()
    {
        // One person per "group": by size and equal share both collapse to the table average.
        var average = FairnessMath.Average(24m, 4);

        FairnessMath.Expected(FairnessBasis.BySize, 24m, 4, 4, 1).Should().Be(average);
        FairnessMath.Expected(FairnessBasis.EqualShare, 24m, 4, 4, 1).Should().Be(average);
        average.Should().Be(6m);
    }

    // ---- Ported: JusticeServiceFairnessBasisTests (5) — 3 desks, 2 / 4 / 6 chore-doers, 96.0h / 48.0h / 48.0h --------

    private const decimal ChoreLevelMinutes = 11520m;    // 192.0 h
    private const int ChoreLevelPeople = 12;
    private const int ChoreGroups = 3;

    [Fact]
    public void Ported_BySize_FairShareScalesWithHeadcount()
    {
        var a = FairnessMath.Expected(FairnessBasis.BySize, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, 2);
        var b = FairnessMath.Expected(FairnessBasis.BySize, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, 4);
        var c = FairnessMath.Expected(FairnessBasis.BySize, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, 6);

        a.Should().BeLessThan(b);
        b.Should().BeLessThan(c);
        (a / 60m, b / 60m, c / 60m).Should().Be((32.0m, 64.0m, 96.0m));
        // §4.4 worked example, by size: A +64.0h (+200%, no tag: 2 people), B -16.0h (-25%), C -48.0h (-50%).
        (5760m - a).Should().Be(3840m);
        FairnessMath.Percent(5760m, a).Should().Be(200m);
        FairnessMath.GroupFlag(5760m, a, FairnessUnit.Minutes, true, 2).Should().Be(FlagDirection.None);
        FairnessMath.GroupFlag(2880m, b, FairnessUnit.Minutes, true, 4).Should().Be(FlagDirection.Under);
        FairnessMath.GroupFlag(2880m, c, FairnessUnit.Minutes, true, 6).Should().Be(FlagDirection.Under);
        FairnessMath.Percent(2880m, c).Should().Be(-50m);
    }

    [Fact]
    public void Ported_EqualShare_EveryGroupHasTheSameFairShare()
    {
        foreach (var people in new[] { 2, 4, 6 })
        {
            var fair = FairnessMath.Expected(FairnessBasis.EqualShare, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, people);
            (fair / 60m).Should().Be(64.0m, $"{people} people");
        }
    }

    [Fact]
    public void Ported_EqualShare_DifferencesAreRelativeToTheMean_Plus50_Minus25_Minus25()
    {
        var fair = FairnessMath.Expected(FairnessBasis.EqualShare, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, 2);

        FairnessMath.Percent(5760m, fair).Should().Be(50m);
        FairnessMath.Percent(2880m, fair).Should().Be(-25m);
        FairnessMath.Percent(2880m, fair).Should().Be(-25m);
        // A has 2 people (no tag); B and C sit exactly on the 25% edge with 16.0 h gaps: tagged Under.
        FairnessMath.GroupFlag(5760m, fair, FairnessUnit.Minutes, true, 2).Should().Be(FlagDirection.None);
        FairnessMath.GroupFlag(2880m, fair, FairnessUnit.Minutes, true, 4).Should().Be(FlagDirection.Under);
        FairnessMath.GroupFlag(2880m, fair, FairnessUnit.Minutes, true, 6).Should().Be(FlagDirection.Under);
    }

    [Fact]
    public void Ported_TheTwoBases_DifferForUnequalHeadcounts()
    {
        var bySize = FairnessMath.Expected(FairnessBasis.BySize, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, 2);
        var equal = FairnessMath.Expected(FairnessBasis.EqualShare, ChoreLevelMinutes, ChoreLevelPeople, ChoreGroups, 2);

        bySize.Should().Be(1920m);      // 32.0 h
        equal.Should().Be(3840m);       // 64.0 h
        bySize.Should().NotBe(equal);
    }

    [Fact]
    public void Ported_TheDefaultBasis_IsBySize()
    {
        default(FairnessBasis).Should().Be(FairnessBasis.BySize);
        FairnessTestData.Query().Basis.Should().Be(FairnessBasis.BySize);
        new FairnessQuery(FairnessTab.Chores, FairnessTestData.December, null, null, 1, null).Basis
            .Should().Be(FairnessBasis.BySize);
    }

    // ---- Ported: JusticeServiceSharesAndDrillTests (4 basis intents) — 12 / 6 / 6 over 2 / 4 / 6 people -------------

    [Fact]
    public void Ported_EqualShareExpected_IsTheLevelTotalOverTheGroups_ForEveryGroup()
    {
        foreach (var people in new[] { 2, 4, 6 })
            FairnessMath.Expected(FairnessBasis.EqualShare, 24m, 12, 3, people).Should().Be(8m);
    }

    [Fact]
    public void Ported_BySizeExpected_IsTheLevelTotalTimesTheGroupShareOfPeople()
    {
        FairnessMath.Expected(FairnessBasis.BySize, 24m, 12, 3, 2).Should().Be(4m);
        FairnessMath.Expected(FairnessBasis.BySize, 24m, 12, 3, 4).Should().Be(8m);
        FairnessMath.Expected(FairnessBasis.BySize, 24m, 12, 3, 6).Should().Be(12m);
    }

    [Fact]
    public void Ported_TheActiveBasisDrivesTheFlag()
    {
        // Desk X: 5 people, 20 shifts. Desk Y: 15 people, 20 shifts. Level 40 shifts, 20 people, 2 groups.
        var bySizeX = FairnessMath.Expected(FairnessBasis.BySize, 40m, 20, 2, 5);        // 10
        var bySizeY = FairnessMath.Expected(FairnessBasis.BySize, 40m, 20, 2, 15);       // 30
        var equalX = FairnessMath.Expected(FairnessBasis.EqualShare, 40m, 20, 2, 5);     // 20
        var equalY = FairnessMath.Expected(FairnessBasis.EqualShare, 40m, 20, 2, 15);    // 20

        FairnessMath.GroupFlag(20m, bySizeX, FairnessUnit.Shifts, true, 5).Should().Be(FlagDirection.Over);
        FairnessMath.GroupFlag(20m, bySizeY, FairnessUnit.Shifts, true, 15).Should().Be(FlagDirection.Under);
        FairnessMath.GroupFlag(20m, equalX, FairnessUnit.Shifts, true, 5).Should().Be(FlagDirection.None);
        FairnessMath.GroupFlag(20m, equalY, FairnessUnit.Shifts, true, 15).Should().Be(FlagDirection.None);
    }

    [Fact]
    public void Ported_AnUnsetBasisGivesTheBySizeNumbers()
    {
        FairnessBasis unset = default;

        FairnessMath.Expected(unset, 108m, 27, 2, 7).Should().Be(FairnessMath.Expected(FairnessBasis.BySize, 108m, 27, 2, 7));
        FairnessMath.Expected(unset, 108m, 27, 2, 7).Should().Be(28m);
    }
}
