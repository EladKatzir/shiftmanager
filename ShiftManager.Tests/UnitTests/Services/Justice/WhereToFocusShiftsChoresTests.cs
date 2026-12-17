using FluentAssertions;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Services;
using ShiftManager.Tests.Helpers;

namespace ShiftManager.Tests.UnitTests.Services.Justice;

/// <summary>
/// "Where to focus" of the Shifts and Chores builders (plan 4.8, 7.7): at most five items, in the tab's own order. Shifts: the
/// holes of any counted desk of the molecule, by date then the larger deficit; Chores: doers below their own group's average,
/// each on their next free date. Real SQLite through a tenant-filtered context pinned to desk 10; today is 2026-12-16.
/// </summary>
public class WhereToFocusShiftsChoresTests
{
    private static async Task<IReadOnlyList<FocusItem>> ShiftFocusAsync(JusticeB3World world, FairnessQuery? query = null,
        int? host = JusticeB3World.MoleculeId, ICompanyLocalizationService? names = null)
    {
        using var db = world.NewDb();
        return await world.ShiftsBuilder(db, names: names, withTenant: names is not null)
            .FocusAsync(query ?? JusticeB3World.ShiftsQuery(), host, default);
    }

    private static DateOnly Dec(int day) => new(2026, 12, day);

    [Fact]
    public async Task ShiftHoles_OnAnyDeskOfTheMolecule_AreListed_ByDate()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(11, "Beta");
        var a = world.EmptyInstance(JusticeB3World.MorningType, Dec(17), instanceDesk: 10, staffing: 2);
        var b = world.EmptyInstance(JusticeB3World.MorningType, Dec(18), instanceDesk: 11, staffing: 1);
        world.EmptyInstance(JusticeB3World.MorningType, Dec(19), instanceDesk: 11, staffing: 2);
        world.Shift(1, JusticeB3World.MorningType, Dec(19), instanceDesk: 11);   // a full instance of its own, not a hole
        world.EmptyInstance(JusticeB3World.MorningType, Dec(20), instanceDesk: 10, staffing: 0);   // nobody required
        world.Save();

        var items = await ShiftFocusAsync(world);

        items.Select(i => i.Hole.Date).Should().Equal(Dec(17), Dec(18), Dec(19));
        items.Select(i => i.Hole.Kind).Should().OnlyContain(k => k == "shift");
        items.Select(i => i.Hole.ShiftInstanceId).Should().StartWith(new int?[] { a, b });
        items.Select(i => i.Hole.CompanyId).Should().Equal(new int?[] { 10, 11, 11 }, "the desk of the instance");
        items.Select(i => i.Hole.Deficit).Should().Equal(2, 1, 2);
        items.Should().OnlyContain(i => i.Hole.JobTypeId == JusticeB3World.JobTypeId);
    }

    [Fact]
    public async Task AnAreaOverlayShiftType_GivesNoHole()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.ShiftType(111, "AREAWIDE", 8, 16, moleculeId: null, scope: ShiftScope.Area, areaId: JusticeB3World.AreaId);
        world.EmptyInstance(111, Dec(17), instanceDesk: 10, staffing: 3);
        world.EmptyInstance(JusticeB3World.MorningType, Dec(18), instanceDesk: 10, staffing: 1);
        world.Save();

        var items = await ShiftFocusAsync(world);

        items.Select(i => i.Hole.Date).Should().Equal(Dec(18));
    }

    [Fact]
    public async Task AHoleOnAnHqOrSeededTestDesk_IsNotListed()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Desk(99, "HQ", hq: true);
        world.Desk(98, "Seeded", slug: "test-company-full");
        world.EmptyInstance(JusticeB3World.MorningType, Dec(17), instanceDesk: 99, staffing: 2);
        world.EmptyInstance(JusticeB3World.MorningType, Dec(18), instanceDesk: 98, staffing: 2);
        world.EmptyInstance(JusticeB3World.MorningType, Dec(19), instanceDesk: 10, staffing: 1);
        world.Save();

        var items = await ShiftFocusAsync(world);

        items.Select(i => i.Hole.Date).Should().Equal(Dec(19));
    }

    [Fact]
    public async Task TheJobTypeCut_KeepsTheJobTypesOwnTypesAndTheSharedOnes()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.JobType(2, "Other");
        world.ShiftType(101, "OTHERJOB", 8, 16, jobTypeId: 2);
        world.ShiftType(102, "SHARED", 8, 16, jobTypeId: null);
        world.EmptyInstance(JusticeB3World.MorningType, Dec(17), instanceDesk: 10, staffing: 1);
        world.EmptyInstance(101, Dec(18), instanceDesk: 10, staffing: 1);
        world.EmptyInstance(102, Dec(19), instanceDesk: 10, staffing: 1);
        world.Save();

        var one = await ShiftFocusAsync(world, JusticeB3World.ShiftsQuery(jobTypeId: 1));
        var two = await ShiftFocusAsync(world, JusticeB3World.ShiftsQuery(jobTypeId: 2));

        one.Select(i => i.Hole.Date).Should().Equal(Dec(17), Dec(19));
        two.Select(i => i.Hole.Date).Should().Equal(Dec(18), Dec(19));
        two[0].Hole.JobTypeId.Should().Be(2);
    }

    [Fact]
    public async Task APastHole_IsNotListed_ButTodayAndThePeriodsLastDayAre()
    {
        using var world = new JusticeB3World();
        world.Basic();
        foreach (var date in new[] { Dec(1), Dec(15), Dec(16), Dec(31), new DateOnly(2027, 1, 2) })
            world.EmptyInstance(JusticeB3World.MorningType, date, instanceDesk: 10, staffing: 1);
        world.Save();

        var items = await ShiftFocusAsync(world);

        items.Select(i => i.Hole.Date).Should().Equal(Dec(16), Dec(31));
    }

    [Fact]
    public async Task TopFive_AreOrderedByDate_ThenTheLargerDeficit()
    {
        using var world = new JusticeB3World();
        world.Basic();
        foreach (var (day, staffing) in new[] { (20, 1), (20, 3), (18, 1), (19, 2), (17, 1), (21, 1), (22, 1) })
            world.EmptyInstance(JusticeB3World.MorningType, Dec(day), instanceDesk: 10, staffing: staffing);
        world.Save();

        var items = await ShiftFocusAsync(world);

        items.Should().HaveCount(5);
        items.Select(i => (i.Hole.Date, i.Hole.Deficit)).Should().Equal(
            (Dec(17), 1), (Dec(18), 1), (Dec(19), 2), (Dec(20), 3), (Dec(20), 1));
    }

    [Fact]
    public async Task FocusItem_CarriesTheResolvedTypeName_AndTheHostMolecule()
    {
        using var world = new JusticeB3World();
        world.Basic();
        world.Seed.ShiftTypes.Find(JusticeB3World.MorningType)!.NameHe = "בוקר";
        world.EmptyInstance(JusticeB3World.MorningType, Dec(17), instanceDesk: 10, staffing: 1);
        world.Hierarchy(2, MoleculeType.Workforce, "Beta M");
        world.Desk(20, "Beta desk", moleculeId: 2);
        world.ShiftType(110, "BETAMORN", 8, 16, moleculeId: 2);
        world.EmptyInstance(110, Dec(18), instanceDesk: 20, staffing: 1);
        world.Save();
        var resolver = new ShiftNameResolverDouble();

        IReadOnlyList<FocusItem> hebrew;
        using (UiCulture.Set("he-IL"))
            hebrew = await ShiftFocusAsync(world, names: resolver.Object);
        var english = await ShiftFocusAsync(world, names: resolver.Object);

        var item = hebrew.Should().ContainSingle().Subject;
        item.What.Text.Should().Be("בוקר");
        item.What.ResourceKey.Should().BeNull();
        item.MoleculeId.Should().Be(JusticeB3World.MoleculeId);
        item.Hole.Label.Should().Contain("בוקר");
        english.Single().What.Text.Should().Be("MORNING");
        resolver.Calls.Should().Contain(c => c.CompanyId == 10 && c.Culture == "he-IL", "the VIEWED desk and the UI culture");

        // The host tab's molecule wins over the query's own (the query says molecule 1): the items echo the host, so the holes
        // must be the host molecule's, never the query molecule's.
        var beta = (await ShiftFocusAsync(world, host: 2)).Should().ContainSingle().Subject;
        beta.MoleculeId.Should().Be(2, "the host molecule is echoed back for the helper");
        beta.Hole.CompanyId.Should().Be(20, "the hole is the host molecule's own, not molecule 1's");
        beta.Hole.Date.Should().Be(Dec(18));
        (await ShiftFocusAsync(world, host: 7)).Should().BeEmpty("a host molecule that does not exist has no holes");
        (await ShiftFocusAsync(world, host: null)).Should().ContainSingle().Which.Hole.CompanyId
            .Should().Be(10, "with no host, the query's own molecule scopes the list");
    }

    [Fact]
    public async Task ChoreHoles_AreDoersBelowTheirGroupAverage_EachOnTheirNextFreeDate_OnePerPerson()
    {
        using var world = new JusticeB3World();
        world.Hierarchy(1, MoleculeType.Workforce, "Golden A");
        world.JobType(1, "Alhut");
        world.Desk(10, "D10");
        world.User(1, 10, "A"); world.User(2, 10, "B"); world.User(3, 10, "C"); world.User(4, 10, "D");
        world.User(5, 10, "E not a doer", doesChores: false);
        // A: five chores (2400); B: one, on today (480); C and D: none. Average 720.
        for (var i = 1; i <= 5; i++) world.Chore(1, 10, Dec(i));
        world.Chore(2, 10, Dec(16));
        world.Chore(4, 10, Dec(16), canceled: true);   // a canceled chore does not block a day
        world.Save();
        using var db = world.NewDb();

        var items = await JusticeB3World.ChoresBuilder(db).FocusAsync(JusticeB3World.ChoresQuery(), JusticeB3World.MoleculeId, default);

        items.Select(i => i.Hole.UserId).Should().Equal(new int?[] { 3, 4, 2 }, "the most below the average first; ties by name");
        items.Select(i => i.Hole.Date).Should().Equal(new[] { Dec(16), Dec(16), Dec(17) }, "B's next free day is tomorrow");
        items.Select(i => i.What.Text).Should().Equal("C", "D", "B");
        items.Should().OnlyContain(i => i.Hole.Kind == "chore" && i.Hole.CompanyId == 10 && i.Hole.Deficit == 1 && i.MoleculeId == 1);
        items.Select(i => i.Hole.UserId).Should().OnlyHaveUniqueItems();
        items.Select(i => i.Hole.UserId).Should().NotContain(new int?[] { 1, 5 }, "A is above the average; E is not a doer");
    }
}
