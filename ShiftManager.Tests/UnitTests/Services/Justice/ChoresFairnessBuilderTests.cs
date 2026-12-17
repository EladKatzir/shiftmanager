using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The Chores tab (plan 4.7 Chores steps 0-8, 7.7): the four levels (job types, molecules, desks, people), the basis of the group
/// levels, who counts, which chores count, the A5 locks, the single-child skip, the start path and the breadcrumb. Real SQLite
/// through a tenant-filtered context pinned to desk 10. The multi-level data is <see cref="JusticeB3World.Multi"/>; the one-desk
/// golden data is <see cref="JusticeB3World.Golden5"/>. All figures are chore MINUTES (480 = 8.0 h).
/// </summary>
public class ChoresFairnessBuilderTests
{
    private static readonly int[] PersonIds1And2 = [1, 2];
    private static readonly string[] DeskDomIds10And11 = ["d10", "d11"];

    private static async Task<FairnessView> ViewAsync(JusticeB3World world, FairnessQuery query, FairnessAccess? access = null)
    {
        using var db = world.NewDb();
        return await JusticeB3World.ChoresBuilder(db).BuildAsync(query, access ?? FairnessAccess.None, default);
    }

    private static async Task<FairnessTable> TableAsync(JusticeB3World world, FairnessQuery query, FairnessAccess? access = null)
        => (await ViewAsync(world, query, access)).Tables.Should().ContainSingle().Subject;

    private static FairnessQuery Path(int? jobType, int? molecule = null, int? desk = null, FairnessBasis basis = FairnessBasis.BySize)
        => JusticeB3World.ChoresQuery(new ChoresPath(jobType, molecule, desk), basis);

    private static FairnessRow Row(FairnessTable table, string domId) => table.Rows.Concat(table.NotCounted).Single(r => r.DomId == domId);

    private static string Hours(decimal minutes) => FairnessFormat.Average(minutes, FairnessUnit.Minutes);

    private static string Diff(decimal minutes) => FairnessFormat.SignedDifference(minutes, FairnessUnit.Minutes);

    private static string Pct(FairnessRow row) => FairnessFormat.Percent(row.DifferencePercent);

    private static readonly DateOnly D10 = new(2026, 12, 10);

    // ---------------- basis at each group level ----------------

    [Fact]
    public async Task Basis_AtTheJobTypeLevel_ExpectedBySizeAndEqualShare()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var bySize = await TableAsync(world, JusticeB3World.ChoresQuery());
        bySize.Id.Should().Be("chores-jobtypes");
        bySize.Title.ResourceKey.Should().Be("Justice_Level_JobTypes");
        bySize.RowKind.Should().Be(FairnessRowKind.JobType);
        bySize.BasisApplies.Should().BeTrue();
        bySize.LevelTotal.Should().Be(4320m);
        bySize.CountedPeople.Should().Be(7);
        bySize.GroupsWithPeople.Should().Be(2);
        bySize.FlagsEnabled.Should().BeTrue();
        Hours(Row(bySize, "j1").Expected).Should().Be("41.1");
        Diff(Row(bySize, "j1").Difference).Should().Be("+6.9");
        Pct(Row(bySize, "j1")).Should().Be("+17%");
        Row(bySize, "j1").Flag.Should().Be(FlagDirection.None);
        Hours(Row(bySize, "j2").Expected).Should().Be("30.9");
        Diff(Row(bySize, "j2").Difference).Should().Be("−6.9");
        Pct(Row(bySize, "j2")).Should().Be("−22%");

        var equal = await TableAsync(world, JusticeB3World.ChoresQuery(basis: FairnessBasis.EqualShare));
        equal.Basis.Should().Be(FairnessBasis.EqualShare);
        Hours(equal.EqualShare!.Value).Should().Be("36.0");
        Hours(Row(equal, "j1").Expected).Should().Be("36.0");
        Diff(Row(equal, "j1").Difference).Should().Be("+12.0");
        Pct(Row(equal, "j1")).Should().Be("+33%");
        Row(equal, "j1").Flag.Should().Be(FlagDirection.Over);
        Diff(Row(equal, "j2").Difference).Should().Be("−12.0");
        Row(equal, "j2").Flag.Should().Be(FlagDirection.None, "a group of three people is never tagged");
    }

    [Fact]
    public async Task Basis_AtTheMoleculeLevel_ExpectedBySizeAndEqualShare()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var bySize = await TableAsync(world, Path(1));
        bySize.Id.Should().Be("chores-molecules");
        bySize.Title.ResourceKey.Should().Be("Justice_Level_Molecules");
        bySize.LevelTotal.Should().Be(2880m);
        bySize.CountedPeople.Should().Be(4);
        Row(bySize, "m1").People.Should().Be(3);
        Row(bySize, "m2").People.Should().Be(1);
        Hours(Row(bySize, "m1").Expected).Should().Be("36.0");
        Diff(Row(bySize, "m1").Difference).Should().Be("−12.0");
        Pct(Row(bySize, "m1")).Should().Be("−33%");
        Hours(Row(bySize, "m2").Expected).Should().Be("12.0");
        Diff(Row(bySize, "m2").Difference).Should().Be("+12.0");
        Pct(Row(bySize, "m2")).Should().Be("+100%");
        bySize.Rows.Should().OnlyContain(r => r.Flag == FlagDirection.None, "neither molecule has four people of this job type");

        var equal = await TableAsync(world, Path(1, basis: FairnessBasis.EqualShare));
        Hours(equal.EqualShare!.Value).Should().Be("24.0");
        Hours(Row(equal, "m1").Expected).Should().Be("24.0");
        Diff(Row(equal, "m1").Difference).Should().Be("0.0");
        Pct(Row(equal, "m2")).Should().Be("0%");
    }

    [Fact]
    public async Task Basis_AtTheDeskLevel_ExpectedBySizeAndEqualShare()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var bySize = await TableAsync(world, Path(1, 1));
        bySize.Id.Should().Be("chores-desks");
        bySize.Title.ResourceKey.Should().Be("Justice_Level_Desks");
        bySize.LevelTotal.Should().Be(1440m);
        bySize.CountedPeople.Should().Be(3);
        bySize.FlagsEnabled.Should().BeFalse("three counted people");
        Hours(Row(bySize, "d10").Expected).Should().Be("16.0");
        Diff(Row(bySize, "d10").Difference).Should().Be("+8.0");
        Pct(Row(bySize, "d10")).Should().Be("+50%");
        Hours(Row(bySize, "d11").Expected).Should().Be("8.0");
        Diff(Row(bySize, "d11").Difference).Should().Be("−8.0");
        Pct(Row(bySize, "d11")).Should().Be("−100%");

        var equal = await TableAsync(world, Path(1, 1, basis: FairnessBasis.EqualShare));
        Hours(equal.EqualShare!.Value).Should().Be("12.0");
        Diff(Row(equal, "d10").Difference).Should().Be("+12.0");
        Diff(Row(equal, "d11").Difference).Should().Be("−12.0");
        equal.Rows.Should().OnlyContain(r => r.Flag == FlagDirection.None);
    }

    [Fact]
    public async Task GroupRows_HoldTheRawMinutes_AndTheChoreCount()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var table = await TableAsync(world, JusticeB3World.ChoresQuery());

        var j1 = Row(table, "j1");
        (j1.Done, j1.Planned, j1.People, j1.ItemCount).Should().Be((2880m, 0m, 4, (int?)6));
        Hours(j1.PerPerson).Should().Be("12.0");
        var j2 = Row(table, "j2");
        (j2.Done, j2.Planned, j2.People, j2.ItemCount).Should().Be((960m, 480m, 3, (int?)3));
        j2.Total.Should().Be(1440m);
        Hours(j2.PerPerson).Should().Be("8.0");
        j1.ExportKey.Should().BeNull("job-type rows have no export key");
    }

    [Fact]
    public async Task ThePeopleLevel_HasNoBasis_AndExpectsTheAverage()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var table = await TableAsync(world, Path(1, 1, 10, FairnessBasis.EqualShare));

        table.Id.Should().Be("chores-people");
        table.Title.Text.Should().Be("D10", "the people level is titled by its desk");
        table.RowKind.Should().Be(FairnessRowKind.Person);
        table.BasisApplies.Should().BeFalse();
        table.EqualShare.Should().BeNull();
        Hours(table.Average).Should().Be("12.0");
        table.Rows.Should().OnlyContain(r => r.Expected == table.Average && r.People == 1);
        Row(table, "p1").Total.Should().Be(960m);
        Row(table, "p2").Total.Should().Be(480m);
    }

    [Fact]
    public async Task Compare_BothPeriodsBuildTheSameDomIds_AtEveryLevel()
    {
        using var world = new JusticeB3World();
        world.Multi();
        var november = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), false);
        var paths = new ChoresPath?[] { null, new(1, null, null), new(1, 1, null), new(1, 1, 10) };

        foreach (var path in paths)
        {
            var now = await TableAsync(world, JusticeB3World.ChoresQuery(path));
            var then = await TableAsync(world, JusticeB3World.ChoresQuery(path, period: november));

            then.Id.Should().Be(now.Id, $"path {path}");
            then.Rows.Concat(then.NotCounted).Select(r => r.DomId).Should()
                .BeEquivalentTo(now.Rows.Concat(now.NotCounted).Select(r => r.DomId), $"path {path}");
            then.Rows.Should().OnlyContain(r => r.Total == 0m, "no chore happened in November");
        }
    }

    // ---------------- which chores count ----------------

    [Fact]
    public async Task Minutes_AreTheChoresWeight()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        world.Chore(JusticeB3World.PersonD, JusticeB3World.ChoreDesk, new DateOnly(2026, 12, 11), minutes: 90);
        world.Chore(JusticeB3World.PersonD, JusticeB3World.ChoreDesk, new DateOnly(2026, 12, 12), minutes: 30);
        world.Save();

        var table = await TableAsync(world, Path(1, 1, JusticeB3World.ChoreDesk));

        var d = Row(table, $"p{JusticeB3World.PersonD}");
        d.Total.Should().Be(120m);
        FairnessFormat.TotalCell(d.Done, d.Planned, FairnessUnit.Minutes).Should().Be("2.0 = 2.0 + 0.0");
        d.ItemCount.Should().Be(2);
    }

    [Fact]
    public async Task ACanceledChore_IsNotCounted()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        world.Chore(JusticeB3World.PersonD, JusticeB3World.ChoreDesk, new DateOnly(2026, 12, 11), canceled: true);
        world.Save();

        var table = await TableAsync(world, Path(1, 1, JusticeB3World.ChoreDesk));

        var d = Row(table, $"p{JusticeB3World.PersonD}");
        d.Total.Should().Be(0m);
        d.ItemCount.Should().Be(0);
        table.LevelTotal.Should().Be(1920m);
    }

    [Fact]
    public async Task ALegacyChoreWithNoMolecule_IsCountedThroughItsDesk()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        world.Chore(JusticeB3World.PersonB, JusticeB3World.ChoreDesk, new DateOnly(2026, 12, 11), moleculeId: null);
        world.Save();

        var table = await TableAsync(world, Path(1, 1, JusticeB3World.ChoreDesk));

        var b = Row(table, $"p{JusticeB3World.PersonB}");
        b.Total.Should().Be(960m, "the legacy chore sits on desk 10, a desk of molecule 1");
        b.ItemCount.Should().Be(2);
    }

    [Fact]
    public async Task AChoreStampedForAnotherAreasMolecule_IsNotCounted()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        world.Seed.Areas.Add(new Area { Id = 2, ProjectId = 0, Name = "Other area", DisplayName = "Other area" });
        world.Seed.Molecules.Add(new Molecule { Id = 7, AreaId = 2, Name = "Far", DisplayName = "Far" });
        world.Seed.Companies.Add(new Company { Id = 70, MoleculeId = 7, Name = "Far desk", DisplayName = "Far desk" });
        world.Chore(JusticeB3World.PersonB, JusticeB3World.ChoreDesk, new DateOnly(2026, 12, 11), moleculeId: 7);
        world.Chore(JusticeB3World.PersonB, 70, new DateOnly(2026, 12, 12), moleculeId: null);
        world.Save();

        var table = await TableAsync(world, Path(1, 1, JusticeB3World.ChoreDesk));

        Row(table, $"p{JusticeB3World.PersonB}").Total.Should().Be(480m, "only the chore of molecule 1 counts");
        table.LevelTotal.Should().Be(1920m);
    }

    [Fact]
    public async Task AWaiverHolder_IsCounted()
    {
        using var world = new JusticeB3World();
        world.Golden5();
        world.Seed.ChoreTypes.Add(new ChoreType { Id = 1, MoleculeId = 1, Name = "Dishes", DisplayName = "Dishes" });
        world.User(JusticeB3World.PersonF, JusticeB3World.ChoreDesk, "F");
        world.Seed.UserChoreExemptions.Add(new UserChoreExemption { UserId = JusticeB3World.PersonF, ChoreTypeId = 1, CreatedBy = 1 });
        world.Chore(JusticeB3World.PersonF, JusticeB3World.ChoreDesk, new DateOnly(2026, 12, 11));
        world.Save();

        var table = await TableAsync(world, Path(1, 1, JusticeB3World.ChoreDesk));

        table.CountedPeople.Should().Be(5, "a waiver blocks one chore type, it does not remove the person");
        table.LevelTotal.Should().Be(2400m);
        Hours(table.Average).Should().Be("8.0");
        table.Rows.Select(r => r.Id).Should().Contain(JusticeB3World.PersonF);
    }

    // ---------------- who counts ----------------

    [Fact]
    public async Task ANonDoer_IsGreyed_AndInNoAverageOrHeadcount_AtEveryLevel()
    {
        using var world = new JusticeB3World();
        world.Multi();
        world.User(8, 10, "P8 not a doer", jobTypeId: 1, doesChores: false);
        world.Chore(8, 10, new DateOnly(2026, 12, 11));
        world.Save();

        var jobTypes = await TableAsync(world, JusticeB3World.ChoresQuery());
        Row(jobTypes, "j1").People.Should().Be(4);
        Row(jobTypes, "j1").Total.Should().Be(2880m);
        jobTypes.CountedPeople.Should().Be(7);
        jobTypes.NotCountedPeople.Should().Be(1);
        jobTypes.NotCounted.Should().BeEmpty("group levels only count the greyed people");

        var molecules = await TableAsync(world, Path(1));
        Row(molecules, "m1").People.Should().Be(3);
        molecules.NotCountedPeople.Should().Be(1);

        var desks = await TableAsync(world, Path(1, 1));
        Row(desks, "d10").People.Should().Be(2);
        Row(desks, "d10").ItemCount.Should().Be(3);
        desks.NotCountedPeople.Should().Be(1);

        var people = await TableAsync(world, Path(1, 1, 10));
        people.CountedPeople.Should().Be(2);
        people.Rows.Select(r => r.Id).Should().BeEquivalentTo(PersonIds1And2);
        var greyed = people.NotCounted.Should().ContainSingle().Subject;
        greyed.Id.Should().Be(8);
        (greyed.People, greyed.Total, greyed.Expected, greyed.Flag).Should().Be((0, 480m, 0m, FlagDirection.None));
        Hours(people.Average).Should().Be("12.0");
    }

    [Fact]
    public async Task ADoerWithNoChores_ShowsZero()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var table = await TableAsync(world, Path(1, 1, 11));

        var p3 = table.Rows.Should().ContainSingle().Subject;
        (p3.Id, p3.Done, p3.Planned, p3.ItemCount).Should().Be((3, 0m, 0m, (int?)0));
        table.NotCounted.Should().BeEmpty();
    }

    [Fact]
    public async Task APersonWithNoJobType_IsTheNoJobTypeGroup()
    {
        using var world = new JusticeB3World();
        world.Multi();
        world.User(8, 10, "P8", jobTypeId: null);
        world.Chore(8, 10, new DateOnly(2026, 12, 11));
        world.Save();

        var table = await TableAsync(world, JusticeB3World.ChoresQuery());

        var none = Row(table, "j0");
        (none.Id, none.Kind, none.Name, none.People, none.ItemCount, none.Total)
            .Should().Be((0, FairnessRowKind.JobType, "No job type", 1, (int?)1, 480m));
        none.IsDrillable.Should().BeTrue();
        table.Rows.Should().HaveCount(3);
        table.GroupsWithPeople.Should().Be(3);
    }

    [Fact]
    public async Task ChoresPathJobTypeZero_IsNoJobType_NotNoPath()
    {
        using var world = new JusticeB3World();
        world.Hierarchy(1, MoleculeType.Workforce, "Alpha M");
        world.Hierarchy(2, MoleculeType.Workforce, "Beta M");
        world.JobType(7, "Seven");
        world.Desk(10, "D10", moleculeId: 1);
        world.Desk(20, "D20", moleculeId: 2);
        world.User(1, 10, "P", jobTypeId: null);
        world.User(2, 20, "Q", jobTypeId: 7);
        world.Chore(1, 10, D10);
        world.Chore(2, 20, D10, moleculeId: 2);
        world.Save();

        var none = await ViewAsync(world, Path(0));
        none.Tables.Single().Rows.Select(r => r.DomId).Should().Equal("m1");
        none.Tables.Single().Rows.Single().People.Should().Be(1);
        none.Breadcrumb.Select(c => (c.Level, c.Id)).Should().Equal(
            (FairnessRowKind.JobType, (int?)null), (FairnessRowKind.JobType, 0));
        none.Breadcrumb[1].Name.ResourceKey.Should().Be("Justice_NoJobType");

        var seven = await TableAsync(world, Path(7));
        seven.Rows.Select(r => r.DomId).Should().Equal("m2");
        seven.Rows.Single().People.Should().Be(1);
    }

    [Fact]
    public async Task APerPersonValue_OfAGroupRow_IsTheAverageOfTheLevelBelow()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var jobTypes = await TableAsync(world, JusticeB3World.ChoresQuery());
        var molecules = await TableAsync(world, Path(1));
        var desks = await TableAsync(world, Path(1, 1));
        var people = await TableAsync(world, Path(1, 1, 10));

        Row(jobTypes, "j1").PerPerson.Should().Be(molecules.Average).And.Be(720m);
        Row(molecules, "m1").PerPerson.Should().Be(desks.Average).And.Be(480m);
        Row(desks, "d10").PerPerson.Should().Be(people.Average).And.Be(720m);
    }

    // ---------------- A5, the skip, groups without doers ----------------

    [Fact]
    public async Task A5_MoleculeAndDeskRows_AreLinksOnlyWhenTheViewerMayDrillThem()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var molecules = await TableAsync(world, Path(1), JusticeB3World.Access(molecules: [1]));
        (Row(molecules, "m1").IsDrillable, Row(molecules, "m1").IsLocked).Should().Be((true, false));
        (Row(molecules, "m2").IsDrillable, Row(molecules, "m2").IsLocked).Should().Be((false, true));
        Row(molecules, "m2").Total.Should().Be(1440m, "a locked row still shows its numbers");

        var desks = await TableAsync(world, Path(1, 1), JusticeB3World.Access(desks: [10]));
        (Row(desks, "d10").IsDrillable, Row(desks, "d10").IsLocked).Should().Be((true, false));
        (Row(desks, "d11").IsDrillable, Row(desks, "d11").IsLocked).Should().Be((false, true));

        var jobTypes = await TableAsync(world, JusticeB3World.ChoresQuery(), FairnessAccess.None);
        jobTypes.Rows.Should().OnlyContain(r => r.IsDrillable && !r.IsLocked, "a job-type row is always a link");
    }

    [Fact]
    public async Task TheSingleChildSkip_DescendsDrillableRows_AndStopsAtALockedOne()
    {
        using var world = new JusticeB3World();
        world.Golden5();

        // Nothing drillable: job type 1 is the only job type (a link), so the view lands on the molecule level, whose one row is locked.
        var none = await ViewAsync(world, JusticeB3World.ChoresQuery());
        none.Tables.Single().RowKind.Should().Be(FairnessRowKind.Molecule);
        none.Breadcrumb.Select(c => (c.Level, c.Id, c.AutoSkipped)).Should().Equal(
            (FairnessRowKind.JobType, (int?)null, false), (FairnessRowKind.JobType, 1, true));

        // The molecule is drillable too: down to the desk level, whose one row is locked.
        var molecule = await ViewAsync(world, JusticeB3World.ChoresQuery(), JusticeB3World.Access(molecules: [1]));
        molecule.Tables.Single().RowKind.Should().Be(FairnessRowKind.Desk);
        molecule.Breadcrumb.Select(c => c.AutoSkipped).Should().Equal(false, true, true);

        // Everything drillable: all the way to the people.
        var all = await ViewAsync(world, JusticeB3World.ChoresQuery(),
            JusticeB3World.Access(molecules: [1], desks: [JusticeB3World.ChoreDesk]));
        all.Tables.Single().RowKind.Should().Be(FairnessRowKind.Person);
        all.Breadcrumb.Select(c => (c.Level, c.Id, c.AutoSkipped)).Should().Equal(
            (FairnessRowKind.JobType, (int?)null, false), (FairnessRowKind.JobType, 1, true),
            (FairnessRowKind.Molecule, 1, true), (FairnessRowKind.Desk, JusticeB3World.ChoreDesk, true));
        all.Tables.Single().Rows.Should().HaveCount(4);
    }

    [Fact]
    public async Task AGroupWithNoDoers_StaysInRows_GreyedAndOutOfTheAverageAndTheTags()
    {
        using var world = new JusticeB3World();
        world.Multi();
        world.JobType(3, "Idle");
        world.User(8, 10, "P8 not a doer", jobTypeId: 3, doesChores: false);
        world.Save();

        var table = await TableAsync(world, JusticeB3World.ChoresQuery());

        var idle = Row(table, "j3");
        table.Rows.Should().Contain(idle);
        table.NotCounted.Should().BeEmpty("NotCounted holds people only");
        (idle.People, idle.Expected, idle.Flag, idle.IsDrillable, idle.IsLocked, idle.Total)
            .Should().Be((0, 0m, FlagDirection.None, false, false, 0m));
        idle.DifferencePercent.Should().BeNull();
        table.GroupsWithPeople.Should().Be(2);
        table.CountedPeople.Should().Be(7);
        Hours(table.EqualShare!.Value).Should().Be("36.0", "the idle group is not a divisor");
        table.FlagsEnabled.Should().BeTrue();
        table.NotCountedPeople.Should().Be(1);
    }

    // ---------------- the start path (step 0) ----------------

    [Fact]
    public async Task StartPath_PicksTheViewersJobType_WhenTheMoleculeHasADoerOfIt()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var view = await ViewAsync(world, JusticeB3World.ChoresQuery(preferredMoleculeId: 1, viewerJobTypeId: 2));

        var table = view.Tables.Single();
        table.RowKind.Should().Be(FairnessRowKind.Desk);
        table.Rows.Select(r => r.DomId).Should().Equal("d11");
        view.Breadcrumb.Select(c => (c.Level, c.Id)).Should().Equal(
            (FairnessRowKind.JobType, (int?)null), (FairnessRowKind.JobType, 2), (FairnessRowKind.Molecule, 1));
    }

    [Fact]
    public async Task StartPath_FallsBackToTheJobTypeWithTheMostDoers_OfTheMolecule()
    {
        using var world = new JusticeB3World();
        world.Multi();

        foreach (var viewerJobType in new int?[] { null, 99 })
        {
            var view = await ViewAsync(world, JusticeB3World.ChoresQuery(preferredMoleculeId: 1, viewerJobTypeId: viewerJobType));

            view.Tables.Single().Rows.Select(r => r.DomId).Should().BeEquivalentTo(DeskDomIds10And11, $"viewer job type {viewerJobType}");
            view.Breadcrumb.Select(c => c.Id).Should().Equal(new int?[] { null, 1, 1 }, "job type 1 has three doers in molecule 1, job type 2 has one");
        }
    }

    [Fact]
    public async Task StartPath_ATieGoesToTheLowerSortOrder_ThenTheLowerId_AndNoJobTypeLast()
    {
        using var world = new JusticeB3World();
        world.Hierarchy(1, MoleculeType.Workforce, "Alpha M");
        world.JobType(5, "Five", sortOrder: 0);
        world.JobType(3, "Three", sortOrder: 0);
        world.JobType(2, "Two", sortOrder: 1);
        world.Desk(10, "D10");
        world.User(1, 10, "J5", jobTypeId: 5);
        world.User(2, 10, "J3", jobTypeId: 3);
        world.User(3, 10, "J2", jobTypeId: 2);
        world.User(4, 10, "None", jobTypeId: null);
        world.Save();

        async Task<int?> ChosenAsync()
            => (await ViewAsync(world, JusticeB3World.ChoresQuery(preferredMoleculeId: 1))).Breadcrumb[1].Id;

        (await ChosenAsync()).Should().Be(3, "sort order 0 for 3 and 5, then the lower id");
        world.Seed.Users.Find(2)!.IsActive = false;
        world.Save();
        (await ChosenAsync()).Should().Be(5);
        world.Seed.Users.Find(1)!.IsActive = false;
        world.Save();
        (await ChosenAsync()).Should().Be(2, "sort order 1, but a real job type beats no job type");
        world.Seed.Users.Find(3)!.IsActive = false;
        world.Save();
        (await ChosenAsync()).Should().Be(0, "no job type is chosen when nothing else has a doer");
    }

    [Fact]
    public async Task StartPath_AMoleculeWithoutDoers_StaysAtTheAreaLevel()
    {
        using var world = new JusticeB3World();
        world.Multi();
        world.Hierarchy(3, MoleculeType.Workforce, "Empty M");
        world.Desk(30, "D30", moleculeId: 3);
        world.User(30, 30, "Idle", jobTypeId: 1, doesChores: false);
        world.Save();

        var view = await ViewAsync(world, JusticeB3World.ChoresQuery(preferredMoleculeId: 3, viewerJobTypeId: 1));

        view.Tables.Single().RowKind.Should().Be(FairnessRowKind.JobType);
        view.Breadcrumb.Should().ContainSingle().Which.AutoSkipped.Should().BeFalse();
    }

    [Fact]
    public async Task StartPath_IsNotUsed_WhenAPartialPathIsAsked()
    {
        using var world = new JusticeB3World();
        world.Multi();

        // Plan step 0: the start path is only for a first load (no path asked for). A half-filled path is normalised, never
        // replaced. The viewer job type 2 would send a start path to desk 11 (see the first start-path fact); it must not.

        // A molecule without a job type above it is dropped: the area level (job types), the root crumb only.
        var moleculeOnly = await ViewAsync(world,
            JusticeB3World.ChoresQuery(new ChoresPath(null, 1, null), preferredMoleculeId: 1, viewerJobTypeId: 2));

        var jobTypes = moleculeOnly.Tables.Single();
        jobTypes.RowKind.Should().Be(FairnessRowKind.JobType);
        jobTypes.Rows.Select(r => r.DomId).Should().BeEquivalentTo("j1", "j2");
        moleculeOnly.Breadcrumb.Should().ContainSingle().Which.Id.Should().BeNull();

        // A desk without a molecule above it is dropped: the molecule level of job type 1, not the start path's job type 2.
        var deskWithoutMolecule = await ViewAsync(world,
            JusticeB3World.ChoresQuery(new ChoresPath(1, null, 10), preferredMoleculeId: 1, viewerJobTypeId: 2));

        var molecules = deskWithoutMolecule.Tables.Single();
        molecules.RowKind.Should().Be(FairnessRowKind.Molecule);
        molecules.Rows.Select(r => r.DomId).Should().BeEquivalentTo("m1", "m2");
        deskWithoutMolecule.Breadcrumb.Select(c => (c.Level, c.Id, c.AutoSkipped)).Should().Equal(
            (FairnessRowKind.JobType, (int?)null, false), (FairnessRowKind.JobType, 1, false));
    }

    [Fact]
    public async Task Breadcrumb_ChosenLevelsAreNotAutoSkipped_ButSkippedOnesAre()
    {
        using var world = new JusticeB3World();
        world.Multi();

        // Start path (viewer job type 2, molecule 1) lands on the desk level, whose only row (desk 11) is drillable.
        var view = await ViewAsync(world, JusticeB3World.ChoresQuery(preferredMoleculeId: 1, viewerJobTypeId: 2),
            JusticeB3World.Access(desks: [11]));

        view.Tables.Single().RowKind.Should().Be(FairnessRowKind.Person);
        view.Tables.Single().Rows.Select(r => r.Id).Should().Equal(4);
        view.Breadcrumb.Select(c => (c.Level, c.Id, c.AutoSkipped)).Should().Equal(
            (FairnessRowKind.JobType, (int?)null, false), (FairnessRowKind.JobType, 2, false),
            (FairnessRowKind.Molecule, 1, false), (FairnessRowKind.Desk, 11, true));
    }

    [Fact]
    public async Task AMissingAreaId_GivesAnEmptyView_AndDoesNotThrow()
    {
        using var world = new JusticeB3World();
        world.Multi();

        var none = await ViewAsync(world, JusticeB3World.ChoresQuery(areaId: null));
        var unknown = await ViewAsync(world, JusticeB3World.ChoresQuery(areaId: 999));

        none.Tables.Should().BeEmpty();
        none.Breadcrumb.Should().BeEmpty();
        unknown.Tables.Should().BeEmpty();
    }
}
