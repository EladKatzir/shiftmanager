using FluentAssertions;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// The SQL budget of the Shifts and Chores builders (plan 4.10, 7.7): a build sends a fixed handful of commands whatever the
/// amount of data, and a comparison is exactly two builds. Measured on real SQLite with <see cref="AnnotationQueryCounter"/>
/// attached to the context under test; the figures are pinned to what the builders send today (a query added later fails here
/// and must be argued for). The builders run without a localization service, as in every unit test: the name resolver of
/// production adds at most ONE cached company-override read per (desk, culture) on top, never one per shift type (see the report).
/// </summary>
public class ShiftsChoresQueryBudgetTests
{
    /// <summary>The hard ceiling of plan 4.10 for one build.</summary>
    private const int Ceiling = 10;

    /// <summary>Pinned: molecule, desks, pool, assignments, shift types, job-type options.</summary>
    private const int ShiftsBuildCommands = 6;

    /// <summary>Pinned: area, molecules, desks, people, job types, chores.</summary>
    private const int ChoresBuildCommands = 6;

    private static async Task<int> CountAsync(JusticeB3World world, Func<JusticeB3World, AppDbContext, Task> run)
    {
        var counter = new AnnotationQueryCounter();
        using var db = world.NewDb(counter);
        await run(world, db);
        return counter.Commands.Count;
    }

    private static Task<int> ShiftsPeopleAsync(JusticeB3World world, FairnessPeriod? period = null)
        => CountAsync(world, (w, db) => w.ShiftsBuilder(db).BuildAsync(
            JusticeB3World.ShiftsQuery(period), FairnessAccess.None, default));

    private static Task<int> ShiftsDesksAsync(JusticeB3World world, FairnessPeriod? period = null)
        => CountAsync(world, (w, db) => w.ShiftsBuilder(db).BuildAsync(
            JusticeB3World.ShiftsQuery(period, FairnessRowsMode.Desks), FairnessAccess.None, default));

    private static Task<int> ChoresAsync(JusticeB3World world, ChoresPath? path = null)
        => CountAsync(world, (_, db) => JusticeB3World.ChoresBuilder(db).BuildAsync(
            JusticeB3World.ChoresQuery(path), FairnessAccess.None, default));

    [Fact]
    public async Task ShiftsPeople_SendsTheMeasuredNumberOfCommands()
    {
        using var world = new JusticeB3World();
        world.Golden3();

        var commands = await ShiftsPeopleAsync(world);

        commands.Should().BeLessThanOrEqualTo(Ceiling);
        commands.Should().Be(ShiftsBuildCommands);
    }

    [Fact]
    public async Task ShiftsDesks_SendsTheMeasuredNumberOfCommands()
    {
        using var world = new JusticeB3World();
        world.Golden3();

        var commands = await ShiftsDesksAsync(world);

        commands.Should().BeLessThanOrEqualTo(Ceiling);
        commands.Should().Be(ShiftsBuildCommands);
    }

    [Fact]
    public async Task Chores_SendsTheMeasuredNumberOfCommands_AtEveryLevel()
    {
        using var world = new JusticeB3World();
        world.Multi();

        foreach (var path in new ChoresPath?[] { null, new(1, null, null), new(1, 1, null), new(1, 1, 10) })
        {
            var commands = await ChoresAsync(world, path);
            commands.Should().BeLessThanOrEqualTo(Ceiling, $"path {path}");
            commands.Should().Be(ChoresBuildCommands, $"path {path}");
        }
    }

    [Fact]
    public async Task ACompare_IsExactlyTwiceTheQueriesOfOneBuild()
    {
        using var shifts = new JusticeB3World();
        shifts.Golden3();
        shifts.GoldenThen();
        using var chores = new JusticeB3World();
        chores.Multi();

        var peopleCompare = await CountAsync(shifts, (w, db) => w.Service(db).GetFairnessViewAsync(
            JusticeB3World.ShiftsQuery(compare: JusticeB3World.November), FairnessAccess.None));
        var desksCompare = await CountAsync(shifts, (w, db) => w.Service(db).GetFairnessViewAsync(
            JusticeB3World.ShiftsQuery(rows: FairnessRowsMode.Desks, compare: JusticeB3World.November), FairnessAccess.None));
        var choresCompare = await CountAsync(chores, (w, db) => w.Service(db).GetFairnessViewAsync(
            JusticeB3World.ChoresQuery(compare: JusticeB3World.November), FairnessAccess.None));

        peopleCompare.Should().BeGreaterThan(0, "a comparison does read the database");
        peopleCompare.Should().Be(2 * await ShiftsPeopleAsync(shifts));
        desksCompare.Should().Be(2 * await ShiftsDesksAsync(shifts));
        choresCompare.Should().Be(2 * await ChoresAsync(chores));
    }

    [Fact]
    public async Task TheShiftsCommandCount_DoesNotGrowWithTheData()
    {
        using var small = new JusticeB3World();
        small.Basic(people: 6);
        small.Desk(11, "Beta");
        small.ShiftType(101, "NIGHT", 0, 8);
        small.ShiftType(102, "EVENING", 16, 0);
        for (var i = 1; i <= 6; i++) small.Shift(i, 100 + i % 3, new DateOnly(2026, 12, 10 + i), 10);
        small.User(21, 11, "B1");
        small.Save();
        var week = new FairnessPeriod(FairnessPeriodKind.Week, new DateOnly(2026, 12, 13), new DateOnly(2026, 12, 19), false);

        using var large = new JusticeB3World();
        large.Basic(people: 60);
        for (var d = 11; d <= 17; d++) large.Desk(d, $"Desk {d}");
        var typeIds = new List<int> { JusticeB3World.MorningType };
        for (var t = 1; t <= 11; t++) { large.ShiftType(200 + t, $"TYPE{t}", t % 24, (t + 8) % 24); typeIds.Add(200 + t); }
        var userId = 100;
        for (var d = 11; d <= 17; d++)
            for (var p = 0; p < 4; p++) large.User(++userId, d, $"U{userId}");
        for (var day = 0; day < 92; day++)
        {
            var date = new DateOnly(2026, 10, 1).AddDays(day);
            large.Shift(1 + day % 60, typeIds[day % typeIds.Count], date, 10);
        }
        large.Save();
        var ninetyTwo = new FairnessPeriod(FairnessPeriodKind.Custom, new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31), false);

        (await ShiftsPeopleAsync(large, ninetyTwo)).Should().Be(await ShiftsPeopleAsync(small, week));
        (await ShiftsDesksAsync(large, ninetyTwo)).Should().Be(await ShiftsDesksAsync(small, week));
        (await ShiftsPeopleAsync(small, week)).Should().Be(ShiftsBuildCommands);
    }

    [Fact]
    public async Task TheChoresCommandCount_DoesNotGrowWithTheData()
    {
        // 6 people, one molecule, one job type, one desk ...
        using var small = new JusticeB3World();
        small.Basic(people: 6);
        for (var i = 1; i <= 6; i++) small.Chore(i, 10, new DateOnly(2026, 12, i));
        small.Save();

        // ... against 60 people over 4 molecules, 5 job types and 4 desks.
        using var large = new JusticeB3World();
        large.Hierarchy(1, MoleculeType.Workforce, "M1");
        for (var m = 2; m <= 4; m++) large.Hierarchy(m, MoleculeType.Workforce, $"M{m}");
        for (var j = 1; j <= 5; j++) large.JobType(j, $"Job {j}", sortOrder: j);
        var userId = 0;
        for (var m = 1; m <= 4; m++)
        {
            large.Desk(10 * m, $"Desk {m}", moleculeId: m);
            for (var j = 1; j <= 5; j++)
            {
                for (var p = 0; p < 3; p++)
                {
                    large.User(++userId, 10 * m, $"U{userId}", jobTypeId: j);
                    large.Chore(userId, 10 * m, new DateOnly(2026, 12, 1 + j + p), moleculeId: m);
                }
            }
        }
        large.Save();
        userId.Should().Be(60, "the large world is the 60 people of plan 7.7");

        var smallRoot = await ChoresAsync(small);
        (await ChoresAsync(large)).Should().Be(smallRoot);
        (await ChoresAsync(large, new ChoresPath(3, 2, null))).Should().Be(await ChoresAsync(small, new ChoresPath(1, 1, null)));
        (await ChoresAsync(large, new ChoresPath(3, 2, 20))).Should().Be(await ChoresAsync(small, new ChoresPath(1, 1, 10)));
        smallRoot.Should().Be(ChoresBuildCommands);
    }
}
