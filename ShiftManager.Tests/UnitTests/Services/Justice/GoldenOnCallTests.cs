using FluentAssertions;
using Moq;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;
using static ShiftManager.Tests.UnitTests.Services.Justice.FairnessTestData;
using static ShiftManager.Tests.UnitTests.Services.Justice.OnCallPoolTestWorld;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// Golden G6 of the Justice plan (7.4): the on-call pool of twelve people, type Hakam, period December 1-31, today Wednesday
/// 2026-12-16, built by the real <c>OnCallFairnessBuilder</c> on real SQLite. The expected figures below are the plan's table,
/// written down before the builder existed and never adjusted to it. Unnamed "created" and "set" stamps are today minus 21 days
/// (2026-11-25).
/// </summary>
public sealed class GoldenOnCallTests : IDisposable
{
    private static readonly DateTime Early = Utc(2026, 11, 25);
    private static readonly string[] NeverShown = { "P1", "P6", "P7" };
    private static readonly FairnessAccess Everyone = new(new HashSet<int>(), new HashSet<int>(), AllPeopleVisible: true);

    private readonly OnCallPoolTestWorld _world = new();
    private readonly Dictionary<string, AppUser> _p = new();

    public void Dispose()
    {
        _world.Dispose();
        GC.SuppressFinalize(this);
    }

    /// <summary>P1-P12 exactly as the G6 table of the plan describes them.</summary>
    private void SeedG6()
    {
        for (var i = 1; i <= 12; i++) _p["P" + i] = _world.User("P" + i);

        _world.Duty(_p["P2"], new DateOnly(2026, 12, 10), Early);                       // P2: assigned Dec 10
        _world.Duty(_p["P3"], new DateOnly(2026, 12, 20), Early);                       // P3: assigned Dec 20 (future)

        _world.Duty(_p["P4"], new DateOnly(2026, 12, 3), Early);                        // P4: assigned Dec 3 ...
        _world.Pool(_p["P4"], 0, OnCallPoolMode.Off, Utc(2026, 12, 5));                 // ... switched off Dec 5

        _world.Pool(_p["P5"], 0, OnCallPoolMode.Off, Utc(2026, 12, 5));                 // P5: off Dec 5 ...
        _world.Duty(_p["P5"], new DateOnly(2026, 12, 12), Utc(2026, 12, 8));            // ... duty CREATED Dec 8 for Dec 12

        _world.Duty(_p["P6"], new DateOnly(2026, 12, 14), Early, canceled: true);       // P6: assigned then cancelled
        _world.StagedDraft(_p["P7"], new DateOnly(2026, 12, 18));                       // P7: only a staged draft
        _world.Pool(_p["P8"], 0, OnCallPoolMode.On, Early);                             // P8: ticked On, never assigned
        _world.Duty(_p["P9"], Today, Early);                                            // P9: today

        _world.Duty(_p["P10"], Today, Early);                                           // P10: today and Dec 28
        _world.Duty(_p["P10"], new DateOnly(2026, 12, 28), Early);

        _world.Pool(_p["P11"], 0, OnCallPoolMode.Off, Utc(2026, 12, 5));                // P11: off Dec 5; duty DATED Dec 20 ...
        _world.Duty(_p["P11"], new DateOnly(2026, 12, 20), Utc(2026, 12, 3));           // ... but CREATED Dec 3

        _world.Pool(_p["P12"], 0, OnCallPoolMode.Off, Utc(2026, 12, 5));                // P12: off Dec 5; duty DATED Dec 2 ...
        _world.Duty(_p["P12"], new DateOnly(2026, 12, 2), Utc(2026, 12, 8));            // ... but CREATED Dec 8 (entered late)
    }

    private OnCallFairnessBuilder Builder(TimeProvider? clock = null)
        => new(_world.Db, clock ?? FixedClock.OnLocalDate(Today), names: null, tenantResolver: null);

    private static FairnessQuery OnCallQuery(FairnessPeriod? period = null, FairnessCompare? compare = null)
        => Query(FairnessTab.OnCall, period, compare);

    private static FairnessTable TableOf(FairnessView view, int typeValue)
        => view.Tables.Should().ContainSingle(t => t.Id == "oncall-" + typeValue).Subject;

    [Fact]
    public async Task G6_HakamTable_PoolOfSeven_TotalsAverageNoTags_AndTheSwitchedOffSection()
    {
        SeedG6();

        var view = await Builder().BuildAsync(OnCallQuery(), Everyone, CancellationToken.None);
        var hakam = TableOf(view, 0);

        hakam.Title.Should().Be(new FairnessName("Hakam", null, null));
        hakam.Unit.Should().Be(FairnessUnit.Days);
        hakam.RowKind.Should().Be(FairnessRowKind.Person);
        hakam.BasisApplies.Should().BeFalse();
        hakam.EqualShare.Should().BeNull();

        // the pool: P2, P3, P5, P8, P9, P10, P12 - biggest total first, then by name
        hakam.Rows.Select(r => r.Name).Should().Equal("P10", "P12", "P2", "P3", "P5", "P9", "P8");
        var row = hakam.Rows.ToDictionary(r => r.Name);
        (row["P2"].Done, row["P2"].Planned).Should().Be((1m, 0m));
        (row["P3"].Done, row["P3"].Planned).Should().Be((0m, 1m));
        (row["P5"].Done, row["P5"].Planned).Should().Be((1m, 0m));
        (row["P8"].Done, row["P8"].Planned).Should().Be((0m, 0m));
        (row["P9"].Done, row["P9"].Planned).Should().Be((1m, 0m), "today counts as done");
        (row["P10"].Done, row["P10"].Planned).Should().Be((1m, 1m));
        (row["P12"].Done, row["P12"].Planned).Should().Be((1m, 0m));

        hakam.LevelTotal.Should().Be(7m);
        hakam.CountedPeople.Should().Be(7);
        hakam.GroupsWithPeople.Should().Be(7);
        hakam.Average.Should().Be(1.0m);
        hakam.FlagsEnabled.Should().BeTrue("seven counted people");

        hakam.Rows.Should().OnlyContain(r => r.Expected == 1.0m && r.People == 1 && !r.IsLocked && !r.IsDrillable);
        row["P10"].Difference.Should().Be(1.0m);
        row["P10"].DifferencePercent.Should().Be(100m);
        row["P8"].Difference.Should().Be(-1.0m);
        row["P8"].DifferencePercent.Should().Be(-100m);
        foreach (var name in new[] { "P2", "P3", "P5", "P9", "P12" })
        {
            row[name].Difference.Should().Be(0m);
            row[name].DifferencePercent.Should().Be(0m);
        }
        hakam.Rows.Should().OnlyContain(r => r.Flag == FlagDirection.None, "one day of difference is below the two-day floor");
        hakam.Summary.Kind.Should().Be(FairnessSummaryKind.Even);
        FairnessFormat.Average(hakam.Average, FairnessUnit.Days).Should().Be("1.0");

        // the "Switched off" section: P4 and P11, shown with their real counts, not counted
        hakam.NotCountedCollapsed.Should().BeTrue();
        hakam.NotCountedPeople.Should().Be(0, "everyone switched off is named here (all people visible)");
        hakam.NotCounted.Select(r => r.Name).Should().Equal("P11", "P4");
        var off = hakam.NotCounted.ToDictionary(r => r.Name);
        (off["P4"].Done, off["P4"].Planned).Should().Be((1m, 0m));
        (off["P11"].Done, off["P11"].Planned).Should().Be((0m, 1m));
        hakam.NotCounted.Should().OnlyContain(r => r.Expected == 0m && r.Flag == FlagDirection.None && r.DifferencePercent == null);

        // never in the pool: not shown anywhere
        var shown = hakam.Rows.Concat(hakam.NotCounted).Select(r => r.Name).ToList();
        shown.Should().NotContain(NeverShown);
    }

    [Fact]
    public async Task G6_LeadTable_NobodyIsAssigned_SoThePoolIsEmpty()
    {
        SeedG6();

        var view = await Builder().BuildAsync(OnCallQuery(), Everyone, CancellationToken.None);
        var lead = TableOf(view, 1);

        lead.Title.Should().Be(new FairnessName("Lead", null, null));
        lead.Rows.Should().BeEmpty();
        lead.NotCounted.Should().BeEmpty();
        lead.CountedPeople.Should().Be(0);
        lead.LevelTotal.Should().Be(0m);
        lead.Average.Should().Be(0m);
        lead.Summary.Kind.Should().Be(FairnessSummaryKind.NoPeople);
    }

    [Fact]
    public async Task G6_ClockEdge_LocalUtcPlusTwoJustAfterMidnight_MakesTodaysDutyDone()
    {
        SeedG6();
        // 2026-12-15 22:30 UTC is 2026-12-16 00:30 local in UTC+02:00: P9's duty of Dec 16 is today, so DONE.
        var utcPlusTwo = new FixedClock(new DateTimeOffset(2026, 12, 15, 22, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(2));
        // The same instant on a UTC machine is still Dec 15, so the same duty would be PLANNED: the control that proves the clock matters.
        var utc = new FixedClock(new DateTimeOffset(2026, 12, 15, 22, 30, 0, TimeSpan.Zero), TimeSpan.Zero);

        var edge = await Builder(utcPlusTwo).BuildAsync(OnCallQuery(), Everyone, CancellationToken.None);
        var control = await Builder(utc).BuildAsync(OnCallQuery(), Everyone, CancellationToken.None);

        var p9 = TableOf(edge, 0).Rows.Single(r => r.Name == "P9");
        (p9.Done, p9.Planned).Should().Be((1m, 0m));
        var p9Control = TableOf(control, 0).Rows.Single(r => r.Name == "P9");
        (p9Control.Done, p9Control.Planned).Should().Be((0m, 1m));
    }

    [Fact]
    public async Task G6b_Compare_NovemberThen_PoolOfSevenSumTwo_AverageZeroPointThree_ChangesAgainstNow()
    {
        SeedG6();
        // P2 also has two Hakam duties in November (the "then" period, November 1-30).
        _world.Duty(_p["P2"], new DateOnly(2026, 11, 5), Utc(2026, 10, 20));
        _world.Duty(_p["P2"], new DateOnly(2026, 11, 19), Utc(2026, 10, 21));
        var service = new JusticeService(_world.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(),
            Mock.Of<IOnDutyService>(), FixedClock.OnLocalDate(Today));
        var november = new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);

        var view = await service.GetFairnessViewAsync(OnCallQuery(compare: november), Everyone, CancellationToken.None);
        var hakam = TableOf(view, 0);

        hakam.CountedPeople.Should().Be(7, "the same pool of seven");
        hakam.Average.Should().Be(1.0m);
        hakam.Then.Should().NotBeNull();
        hakam.Then!.Period.Should().Be(november);
        hakam.Then.LevelTotal.Should().Be(2m);
        hakam.Then.Average.Should().Be(2m / 7m);
        FairnessFormat.Average(hakam.Then.Average, FairnessUnit.Days).Should().Be("0.3", "the caption reads: Average then 0.3, now 1.0");
        hakam.Then.EqualShare.Should().BeNull();

        var p2 = hakam.Rows.Single(r => r.Name == "P2");
        (p2.Then!.Total, p2.Then.Change).Should().Be((2m, -1m));
        var p10 = hakam.Rows.Single(r => r.Name == "P10");
        (p10.Then!.Total, p10.Then.Change).Should().Be((0m, 2m));
        var p4 = hakam.NotCounted.Single(r => r.Name == "P4");
        (p4.Then!.Total, p4.Then.Change).Should().Be((0m, 1m), "a switched-off person is matched across the two periods too");
    }
}
