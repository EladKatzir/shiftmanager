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
/// <c>OnCallFairnessBuilder.BuildAsync</c> (plan 4.7, on-call) on real SQLite: one table per duty type, the pool, the average, the
/// switched-off section, done versus planned, the desks that never count, and the visibility rule (A5) that folds the pool members
/// of a molecule the viewer may not open into one locked row without names. Today is Wednesday 2026-12-16; the period is December.
/// </summary>
public sealed class OnCallFairnessBuilderTests : IDisposable
{
    private static readonly DateTime Early = Utc(2026, 11, 25);
    private static readonly FairnessAccess Everyone = new(new HashSet<int>(), new HashSet<int>(), AllPeopleVisible: true);

    private readonly OnCallPoolTestWorld _world = new();

    public void Dispose()
    {
        _world.Dispose();
        GC.SuppressFinalize(this);
    }

    private OnCallFairnessBuilder Builder() => new(_world.Db, FixedClock.OnLocalDate(Today), names: null, tenantResolver: null);

    private Task<FairnessView> BuildAsync(FairnessAccess access, FairnessQuery? q = null)
        => Builder().BuildAsync(q ?? Query(FairnessTab.OnCall), access, CancellationToken.None);

    private static FairnessAccess OnlyMolecule(params int[] drillable)
        => new(new HashSet<int>(drillable), new HashSet<int>(), AllPeopleVisible: false);

    private static FairnessTable Hakam(FairnessView view) => view.Tables.Single(t => t.Id == "oncall-0");

    /// <summary>One Hakam duty on <paramref name="date"/>, created long before any switch.</summary>
    private OnDuty HakamDuty(AppUser user, DateOnly date) => _world.Duty(user, date, Early);

    [Fact]
    public async Task ThePersonTables_HaveNoBasis_NoBreakdownColumns_AndNoEqualShare_EvenWhenTheQueryAsksForEqualShare()
    {
        var a = _world.User("Dana");
        HakamDuty(a, Today);

        var view = await BuildAsync(Everyone, Query(FairnessTab.OnCall, basis: FairnessBasis.EqualShare));

        view.Tables.Should().NotBeEmpty();
        view.Tables.Should().OnlyContain(t =>
            !t.BasisApplies && t.Basis == FairnessBasis.BySize && t.EqualShare == null && t.BreakdownColumns.Count == 0
            && t.Unit == FairnessUnit.Days && t.RowKind == FairnessRowKind.Person && t.Then == null);
        view.Breadcrumb.Should().BeEmpty();
        view.JobTypeOptions.Should().BeEmpty();
        view.IsTech.Should().BeFalse();
        view.ScopeName.Should().Be(new FairnessName(null, "Area One", null));
    }

    [Fact]
    public async Task ALockedMoleculeRow_HoldsTheRawDays_ThePerPersonFigure_AndExpectsPeopleTimesTheAverage()
    {
        var named = _world.User("Named", DeskA1);
        var b1 = _world.User("B One", DeskB1);
        var b2 = _world.User("B Two", DeskB1);
        var b3 = _world.User("B Three", DeskB1);
        HakamDuty(named, new DateOnly(2026, 12, 2));
        HakamDuty(b1, new DateOnly(2026, 12, 3));
        HakamDuty(b1, new DateOnly(2026, 12, 18));
        HakamDuty(b2, new DateOnly(2026, 12, 4));
        HakamDuty(b3, new DateOnly(2026, 12, 5));

        var table = Hakam(await BuildAsync(OnlyMolecule(MoleculeA)));

        // pool of 4 people and 5 days in all: average 1.25; the three people of molecule B hold 4 days, 4 = 3 + 1
        table.CountedPeople.Should().Be(4);
        table.LevelTotal.Should().Be(5m);
        table.Average.Should().Be(1.25m);
        var locked = table.Rows.Single(r => r.IsLocked);
        locked.DomId.Should().Be("m" + MoleculeB);
        locked.Kind.Should().Be(FairnessRowKind.Molecule);
        locked.Id.Should().Be(MoleculeB);
        locked.ExportKey.Should().Be("Mol B", "the English molecule name");
        locked.Name.Should().Be("Mol B");
        locked.People.Should().Be(3);
        (locked.Done, locked.Planned).Should().Be((3m, 1m), "the molecule's raw days, not per person");
        locked.PerPerson.Should().Be(4m / 3m);
        locked.Expected.Should().Be(3 * 1.25m, "people times the table average");
        locked.Difference.Should().Be(4m - 3.75m);
        locked.IsDrillable.Should().BeFalse();
        locked.Details.Should().BeEmpty();
        locked.Breakdown.Should().BeEmpty();
        locked.Flag.Should().Be(FlagDirection.None, "a group of fewer than four people is never tagged");
    }

    [Fact]
    public async Task Compare_KeepsTheSameDomIds_ForPeopleAndLockedRows_SoTheyMatchAcrossThePeriods()
    {
        var named = _world.User("Named", DeskA1);
        var b1 = _world.User("B One", DeskB1);
        var b2 = _world.User("B Two", DeskB1);
        HakamDuty(named, new DateOnly(2026, 12, 2));
        HakamDuty(b1, new DateOnly(2026, 12, 3));
        HakamDuty(b2, new DateOnly(2026, 11, 4));
        HakamDuty(b1, new DateOnly(2026, 11, 6));
        var november = new FairnessCompare(FairnessCompareKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);
        var access = OnlyMolecule(MoleculeA);

        var now = Hakam(await BuildAsync(access));
        var then = Hakam(await BuildAsync(access, Query(FairnessTab.OnCall, new FairnessPeriod(FairnessPeriodKind.Custom, november.From, november.To, false))));

        now.Rows.Select(r => r.DomId).Should().BeEquivalentTo(then.Rows.Select(r => r.DomId));
        now.Rows.Select(r => r.DomId).Should().BeEquivalentTo(new[] { "p" + named.Id, "m" + MoleculeB });

        // and through the façade the locked row really is matched: it carries the November days of molecule B
        var service = new JusticeService(_world.Db, Mock.Of<IShiftAssignmentService>(), Mock.Of<IChoreService>(),
            Mock.Of<IOnDutyService>(), FixedClock.OnLocalDate(Today));
        var merged = Hakam(await service.GetFairnessViewAsync(Query(FairnessTab.OnCall, compare: november), access, CancellationToken.None));
        var locked = merged.Rows.Single(r => r.IsLocked);
        (locked.Then!.Total, locked.Then.Change).Should().Be((2m, -1m), "1 day now against 2 in November");
        merged.Rows.Single(r => !r.IsLocked).Then!.Total.Should().Be(0m);
    }

    [Fact]
    public async Task OneTablePerKnownDutyType_NamedByResourceKeyForTheBuiltInsAndByHeAndEnForTheCustomTypes()
    {
        _world.CustomType(7, "Reserve", "מילואים");
        _world.CustomType(2, "Gate", "שער");
        _world.CustomType(5, "Retired", "פרש", active: false);
        HakamDuty(_world.User("Dana"), Today);

        var view = await BuildAsync(Everyone);

        view.Tables.Select(t => t.Id).Should().Equal("oncall-0", "oncall-1", "oncall-2", "oncall-7");
        view.Tables.Select(t => t.Title).Should().Equal(
            new FairnessName("Hakam", null, null),
            new FairnessName("Lead", null, null),
            new FairnessName(null, "Gate", "שער"),
            new FairnessName(null, "Reserve", "מילואים"));
    }

    [Fact]
    public async Task ThePool_IsTheWholeArea_EveryMoleculeOfIt_AndNeverAnotherArea_WithTheHomeDeskTagAndAvatar()
    {
        var a = _world.User("In A1", DeskA1, avatarFileName: "a.png");
        var b = _world.User("In B1", DeskB1);
        var c = _world.User("In another area", DeskC1);
        HakamDuty(a, Today);
        HakamDuty(b, Today);
        HakamDuty(c, Today);

        var table = Hakam(await BuildAsync(Everyone));

        table.Rows.Select(r => r.Name).Should().BeEquivalentTo("In A1", "In B1");
        table.CountedPeople.Should().Be(2);
        var rowA = table.Rows.Single(r => r.Name == "In A1");
        rowA.DomId.Should().Be("p" + a.Id);
        rowA.Id.Should().Be(a.Id);
        rowA.Kind.Should().Be(FairnessRowKind.Person);
        rowA.ExportKey.Should().BeNull();
        rowA.Tag.Should().Be(new FairnessName(null, "Desk A1", "דסק א1"), "the home desk, localized by the partial");
        rowA.AvatarUrl.Should().Be($"/avatars/{DeskA1}/{a.Id}_thumb.jpg");
        table.Rows.Single(r => r.Name == "In B1").AvatarUrl.Should().BeNull();
        table.Rows.Single(r => r.Name == "In B1").Tag.Should().Be(new FairnessName(null, "Desk B1", null));
    }

    [Fact]
    public async Task TheAverage_IsTheSumOverTheWholePool_DividedByThePoolSize_AndDrivesTheTags()
    {
        var heavy = _world.User("Heavy");
        var one = _world.User("One");
        var onA = _world.User("Ticked A");
        var onB = _world.User("Ticked B");
        foreach (var day in new[] { 2, 3, 4 }) HakamDuty(heavy, new DateOnly(2026, 12, day));
        HakamDuty(one, new DateOnly(2026, 12, 9));
        _world.Pool(onA, 0, OnCallPoolMode.On, Early);
        _world.Pool(onB, 0, OnCallPoolMode.On, Early);

        var table = Hakam(await BuildAsync(Everyone));

        table.LevelTotal.Should().Be(4m);
        table.CountedPeople.Should().Be(4);
        table.GroupsWithPeople.Should().Be(4);
        table.Average.Should().Be(1.0m);
        table.FlagsEnabled.Should().BeTrue();
        table.Rows.Single(r => r.Name == "Heavy").Flag.Should().Be(FlagDirection.Over, "+2 days against an average of 1 passes both thresholds");
        table.Rows.Where(r => r.Name != "Heavy").Should().OnlyContain(r => r.Flag == FlagDirection.None);
        table.Summary.Kind.Should().Be(FairnessSummaryKind.Outliers);
        table.Summary.Over.Should().ContainSingle().Which.Should().Be(new FairnessMention("Heavy", 2m));
        table.ScaleMax.Should().Be(3m);
    }

    [Fact]
    public async Task ExplicitOffPeople_AreInTheCollapsedNotCountedSection_WithTheirCounts_AndOutOfTheAverage()
    {
        var in1 = _world.User("In One");
        var in2 = _world.User("In Two");
        var off = _world.User("Gone");
        HakamDuty(in1, new DateOnly(2026, 12, 2));
        HakamDuty(in2, new DateOnly(2026, 12, 3));
        HakamDuty(off, new DateOnly(2026, 12, 4));
        HakamDuty(off, new DateOnly(2026, 12, 20));
        _world.Pool(off, 0, OnCallPoolMode.Off, Utc(2026, 12, 6));

        var table = Hakam(await BuildAsync(Everyone));

        table.Rows.Select(r => r.Name).Should().BeEquivalentTo("In One", "In Two");
        table.CountedPeople.Should().Be(2);
        table.LevelTotal.Should().Be(2m, "the switched-off person's two days are not part of the level");
        table.Average.Should().Be(1.0m);
        table.NotCountedCollapsed.Should().BeTrue();
        var row = table.NotCounted.Should().ContainSingle().Subject;
        row.DomId.Should().Be("p" + off.Id);
        (row.Name, row.Done, row.Planned, row.Expected, row.Flag, row.DifferencePercent)
            .Should().Be(("Gone", 1m, 1m, 0m, FlagDirection.None, (decimal?)null));
        table.NotCountedPeople.Should().Be(0);
    }

    [Fact]
    public async Task ADutyTypeNobodyIsIn_StillGetsItsTable_WithNoRowsAndTheNoPeopleSummary()
    {
        HakamDuty(_world.User("Dana"), Today);
        _world.CustomType(4, "Gate", "שער");

        var gate = (await BuildAsync(Everyone)).Tables.Single(t => t.Id == "oncall-4");

        gate.Rows.Should().BeEmpty();
        gate.NotCounted.Should().BeEmpty();
        (gate.CountedPeople, gate.GroupsWithPeople, gate.LevelTotal, gate.Average, gate.ScaleMax).Should().Be((0, 0, 0m, 0m, 1m));
        gate.Summary.Kind.Should().Be(FairnessSummaryKind.NoPeople);
        gate.FlagsEnabled.Should().BeFalse();
    }

    [Fact]
    public async Task DoneAndPlanned_SplitOnTodaysLocalDate_TheEdgesOfThePeriodCount_AndCancelledAndOutOfPeriodDutiesDoNot()
    {
        var p = _world.User("Counter");
        HakamDuty(p, new DateOnly(2026, 12, 1));                       // first day of the period: done
        HakamDuty(p, new DateOnly(2026, 12, 15));                      // yesterday: done
        HakamDuty(p, Today);                                           // today: done
        HakamDuty(p, new DateOnly(2026, 12, 17));                      // tomorrow: planned
        HakamDuty(p, new DateOnly(2026, 12, 31));                      // last day of the period: planned
        HakamDuty(p, new DateOnly(2026, 11, 30));                      // before the period: not counted
        HakamDuty(p, new DateOnly(2027, 1, 1));                        // after the period: not counted
        _world.Duty(p, new DateOnly(2026, 12, 20), Early, canceled: true); // cancelled: not counted
        _world.Duty(p, new DateOnly(2026, 12, 21), Early, type: 1);    // another type: not in the Hakam table

        var view = await BuildAsync(Everyone);

        var row = Hakam(view).Rows.Should().ContainSingle().Subject;
        (row.Done, row.Planned).Should().Be((3m, 2m));
        var lead = view.Tables.Single(t => t.Id == "oncall-1").Rows.Should().ContainSingle().Subject;
        (lead.Done, lead.Planned).Should().Be((0m, 1m));
    }

    [Fact]
    public async Task HeadquartersAndTheSeededTestDesks_AreNeverInTheTable()
    {
        var real = _world.User("Real", DeskA1);
        var hq = _world.User("At HQ", DeskHq);
        var test = _world.User("At test desk", DeskTest);
        foreach (var p in new[] { real, hq, test }) HakamDuty(p, Today);

        var table = Hakam(await BuildAsync(Everyone));

        table.Rows.Select(r => r.Name).Should().Equal("Real");
        table.CountedPeople.Should().Be(1);
    }

    [Fact]
    public async Task InactiveUsersAndGroupAccounts_AreNeverInTheTable_ButMilAccountsAre()
    {
        var real = _world.User("Real");
        var mil = _world.User("Mil", accountType: AccountType.Mil);
        var inactive = _world.User("Inactive", active: false);
        var group = _world.User("Group", accountType: AccountType.GroupUser);
        foreach (var p in new[] { real, mil, inactive, group }) HakamDuty(p, Today);

        var table = Hakam(await BuildAsync(Everyone));

        table.Rows.Select(r => r.Name).Should().BeEquivalentTo("Real", "Mil");
    }

    [Fact]
    public async Task WithoutAllPeopleVisible_ThePoolOfAnotherMolecule_IsOneLockedRowWithNoNames_ButStillInTheAverageAndTheCount()
    {
        var vera = _world.User("Visible Vera", DeskA1);
        var ben = _world.User("Visible Ben", DeskA1);
        _world.Pool(vera, 0, OnCallPoolMode.On, Early);
        _world.Pool(ben, 0, OnCallPoolMode.On, Early);
        foreach (var name in new[] { "Hidden Hana", "Hidden Hagai", "Hidden Hila", "Hidden Hod" })
        {
            var p = _world.User(name, DeskB1);
            HakamDuty(p, new DateOnly(2026, 12, 3));
            HakamDuty(p, new DateOnly(2026, 12, 4));
            HakamDuty(p, new DateOnly(2026, 12, 18));
        }

        var table = Hakam(await BuildAsync(OnlyMolecule(MoleculeA)));

        table.Rows.Select(r => r.Name).Should().Equal("Mol B", "Visible Ben", "Visible Vera"); // the locked row first (12 days), then the two named people
        table.Rows.Select(r => r.Name).Should().NotContain(n => n.StartsWith("Hidden", StringComparison.Ordinal));
        table.CountedPeople.Should().Be(6, "folded people still count");
        table.LevelTotal.Should().Be(12m);
        table.Average.Should().Be(2m);
        var locked = table.Rows.Single(r => r.IsLocked);
        (locked.People, locked.Done, locked.Planned).Should().Be((4, 8m, 4m));
        locked.Expected.Should().Be(8m);
        locked.Difference.Should().Be(4m);
        locked.Flag.Should().Be(FlagDirection.Over, "four people (the tag threshold) and +4 days on 8 expected");
        locked.IsDrillable.Should().BeFalse();
    }

    [Fact]
    public async Task WithoutAllPeopleVisible_ExplicitOffPeopleOfAnotherMolecule_AreOnlyCounted_NeverNamed()
    {
        var named = _world.User("Visible Vera", DeskA1);
        var offNamed = _world.User("Off Visible", DeskA1);
        var offHidden = _world.User("Off Hidden", DeskB1);
        HakamDuty(named, new DateOnly(2026, 12, 2));
        HakamDuty(offNamed, new DateOnly(2026, 12, 3));
        HakamDuty(offHidden, new DateOnly(2026, 12, 4));
        _world.Pool(offNamed, 0, OnCallPoolMode.Off, Utc(2026, 12, 6));
        _world.Pool(offHidden, 0, OnCallPoolMode.Off, Utc(2026, 12, 6));

        var table = Hakam(await BuildAsync(OnlyMolecule(MoleculeA)));

        table.NotCounted.Select(r => r.Name).Should().Equal("Off Visible");
        table.NotCountedPeople.Should().Be(1, "only the number of the person the viewer may not see");
        table.Rows.Select(r => r.Name).Should().Equal("Visible Vera");
        table.CountedPeople.Should().Be(1);
    }

    [Fact]
    public async Task WithAllPeopleVisible_EveryPoolMemberIsNamed_AndThereIsNoLockedRow()
    {
        var named = _world.User("Visible Vera", DeskA1);
        var other = _world.User("Other Molecule Omer", DeskB1);
        HakamDuty(named, new DateOnly(2026, 12, 2));
        HakamDuty(other, new DateOnly(2026, 12, 3));

        var table = Hakam(await BuildAsync(Everyone));

        table.Rows.Select(r => r.Name).Should().BeEquivalentTo("Visible Vera", "Other Molecule Omer");
        table.Rows.Should().OnlyContain(r => !r.IsLocked && r.Kind == FairnessRowKind.Person);
    }

    [Fact]
    public async Task AMissingAreaOrAnAreaWithNobody_AnswersTheEmptyView_AndNeverThrows()
    {
        HakamDuty(_world.User("Dana"), Today);

        var noArea = Query(FairnessTab.OnCall) with { AreaId = null };
        var unknownArea = Query(FairnessTab.OnCall) with { AreaId = 999 };
        var emptyArea = Query(FairnessTab.OnCall) with { AreaId = OtherAreaId }; // exists, has no people at all

        foreach (var q in new[] { noArea, unknownArea, emptyArea })
        {
            var view = await BuildAsync(Everyone, q);
            var empty = FairnessView.Empty(q);
            view.Query.Should().Be(q);
            view.ScopeName.Should().Be(empty.ScopeName);
            view.Tables.Should().BeEmpty();
            view.Breadcrumb.Should().BeEmpty();
            view.JobTypeOptions.Should().BeEmpty();
            view.IsTech.Should().BeFalse();
        }
    }
}
