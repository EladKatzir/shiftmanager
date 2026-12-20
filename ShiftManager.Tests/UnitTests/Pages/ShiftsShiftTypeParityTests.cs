using System.Globalization;
using FluentAssertions;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using ShiftManager.Data;
using ShiftManager.Models;
using ShiftManager.Models.Support;
using ShiftManager.Pages.Calendar;
using ShiftManager.Resources;
using ShiftManager.Services;
using ShiftManager.Services.Annotations;
using ShiftManager.Tests.Helpers;
using ShiftManager.ViewComponents;
using W = ShiftManager.Tests.Helpers.CalendarAnnotationWorld;

namespace ShiftManager.Tests.UnitTests.Pages;

/// <summary>
/// FND-01: the Shifts grid and the annotation anchor validator must agree on which rows a Shifts calendar (molecule,
/// job type) shows, on the calendar level ("All", Tab = null) and on every active tab.
///
/// <para>The <c>Pinned</c> theories fix the rows the page renders for the <see cref="CalendarAnnotationWorld"/>
/// fixture (By Shift rows, the By Person shift-type list and the By Person roster incl. tab cross-over rows). They
/// were written against the page's own predicates BEFORE those moved into <c>ShiftCalendarQueries</c>, so they prove
/// the move behavior-preserving.</para>
///
/// <para>The <c>TheValidator…</c> theories compare the page with <see cref="ICalendarAnchorValidator"/>: the shift
/// types it accepts as ShiftSlot anchors are exactly the By Shift rows, and the people it accepts as PersonDay anchors
/// are exactly the By Person roster, for "All" and for every active tab of every calendar of the fixture.</para>
///
/// <para>Real SQLite; the page model runs with the real <see cref="ShiftCalendarService"/> and
/// <see cref="ShiftTabService"/> over a context carrying the tenant query filters of Desk1.</para>
/// </summary>
public sealed class ShiftsShiftTypeParityTests : IDisposable
{
    private readonly CalendarAnnotationWorld _world = W.Create();
    private readonly AppDbContext _pageDb;

    public ShiftsShiftTypeParityTests()
    {
        _pageDb = _world.ContextFor(W.Desk1);
    }

    public void Dispose()
    {
        _pageDb.Dispose();
        _world.Dispose();
    }

    // ---- pinned page rows (characterization) -------------------------------------------------------------------

    public static TheoryData<int, int?, int?, int[]> PinnedShiftRows => new()
    {
        // calendar level: molecule + area overlay; job type or shared null job type
        { W.Molecule1, W.Alhut, null, new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaAlhut, W.AreaShared } },
        // Geo = {AlhutMorning} + shared null-job-type rows + HOME/HOME_PM/OFFLINE
        { W.Molecule1, W.Alhut, W.TabGeo, new[] { W.AlhutMorning, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaShared } },
        // Tacti: empty selection = every row of the calendar
        { W.Molecule1, W.Alhut, W.TabTacti, new[] { W.AlhutMorning, W.AlhutEvening, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaAlhut, W.AreaShared } },
        { W.Molecule1, W.Text, null, new[] { W.TextOnly, W.TextEvening, W.SharedTactical, W.HomeShared, W.AreaShared } },
        { W.Molecule1, W.Text, W.TabText, new[] { W.TextOnly, W.SharedTactical, W.HomeShared, W.AreaShared } },
        // Tech: only null-job-type rows (incl. the same area's null-job-type area type); on a tab the explicit
        // selection governs, HOME/OFFLINE still everywhere
        { W.Molecule6Tech, null, null, new[] { W.TechA, W.TechB, W.TechHome, W.TechOffline, W.AreaShared } },
        { W.Molecule6Tech, null, W.TabTech, new[] { W.TechA, W.TechHome, W.TechOffline } },
        { W.Molecule2, W.Alhut, null, new[] { W.M2Alhut, W.AreaAlhut, W.AreaShared } },
    };

    [Theory]
    [MemberData(nameof(PinnedShiftRows))]
    public async Task Pinned_ByShiftRows(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        var model = Model(moleculeId, jobTypeId, tab);

        await model.BuildShiftBasedCalendarAsync(moleculeId, jobTypeId);

        ShiftTypeIdsOf(model.CalendarData.Rows).Should().BeEquivalentTo(expected);
        model.ShiftTypes.Select(st => st.Id).Should().BeEquivalentTo(expected);
    }

    [Theory]
    [MemberData(nameof(PinnedShiftRows))]
    public async Task Pinned_ByPersonShiftTypeList(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        var model = Model(moleculeId, jobTypeId, tab);

        await model.BuildUserBasedCalendarAsync(moleculeId, jobTypeId);

        model.ShiftTypes.Select(st => st.Id).Should().BeEquivalentTo(expected);
    }

    public static TheoryData<int, int?, int?, int[]> PinnedRosters => new()
    {
        // GetUsersForCalendarAsync: active, not GroupUser, home desk in the molecule, the calendar's job type
        { W.Molecule1, W.Alhut, null, new[] { W.Alice, W.Bob, W.Mila, W.Noa, W.Eve, W.Frank, W.Gil, W.Hana } },
        // Geo (desks {Desk1}): Desk1's people + the cross-over row of the week: Bob (AlhutMorning); not Hana (HOME_PM shows
        // on every tab but pulls nobody onto one, L31), not Frank (AlhutEvening is not on Geo), not Gil (an area type without
        // molecule is not in the page's assignments), not Eve (her assignment is outside the week)
        { W.Molecule1, W.Alhut, W.TabGeo, new[] { W.Alice, W.Mila, W.Noa, W.Bob } },
        // Tacti: no desk selected = the whole roster
        { W.Molecule1, W.Alhut, W.TabTacti, new[] { W.Alice, W.Bob, W.Mila, W.Noa, W.Eve, W.Frank, W.Gil, W.Hana } },
        { W.Molecule1, W.Text, null, new[] { W.Carol, W.Tali } },
        { W.Molecule1, W.Text, W.TabText, new[] { W.Tali } },
        // Tech: no job-type filter
        { W.Molecule6Tech, null, null, new[] { W.Tom } },
        { W.Molecule6Tech, null, W.TabTech, new[] { W.Tom } },
    };

    [Theory]
    [MemberData(nameof(PinnedRosters))]
    public async Task Pinned_ByPersonRoster(int moleculeId, int? jobTypeId, int? tab, int[] expected)
    {
        var model = Model(moleculeId, jobTypeId, tab);

        await model.BuildUserBasedCalendarAsync(moleculeId, jobTypeId);

        UserIdsOf(model.CalendarData.Rows).Should().BeEquivalentTo(expected);
    }

    // ---- L31: a row on an always-on type shows on every tab but pulls nobody onto one -------------------------------

    private static bool DrawsChipOfType(IEnumerable<ExcelCalendarRow> rows, int userId, int shiftTypeId) => rows
        .Where(r => r.Id == $"user-{userId}")
        .SelectMany(r => r.Cells.Values)
        .SelectMany(c => c.Assignments)
        .Any(a => a.ShiftTypeId == shiftTypeId);

    [Fact]
    public async Task L31_APersonOfTheTabsDesk_StillHasTheirHomeChipOnTheTab()
    {
        _world.AddAssignment(W.HomePmAlhut, W.D.AddDays(1), W.Desk1, W.Alice);
        var model = Model(W.Molecule1, W.Alhut, W.TabGeo);

        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        UserIdsOf(model.CalendarData.Rows).Should().Contain(W.Alice);
        DrawsChipOfType(model.CalendarData.Rows, W.Alice, W.HomePmAlhut).Should().BeTrue("HOME still shows on every tab for a person who is on it");
    }

    [Fact]
    public async Task L31_AnOutsiderWithOnlyAHomeRow_IsOnTheOtherTabsAndAll_ButNotOnGeo()
    {
        // Hana (Desk2) holds HOME_PM on D and nothing else. Geo names Desk1 only, Tacti names no desk, All has everyone.
        foreach (var (tab, expected) in new (int?, bool)[] { (W.TabGeo, false), (W.TabTacti, true), (null, true) })
        {
            var model = Model(W.Molecule1, W.Alhut, tab);

            await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

            UserIdsOf(model.CalendarData.Rows).Contains(W.Hana).Should().Be(expected, "tab {0}", tab);
        }
    }

    [Fact]
    public async Task L31_AnOutsiderWhoAlsoWorksATypeOfTheTab_StaysOnTheTab_AndKeepsTheirHomeChip()
    {
        _world.AddAssignment(W.AlhutMorning, W.D.AddDays(2), W.Desk2, W.Hana);
        var model = Model(W.Molecule1, W.Alhut, W.TabGeo);

        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        UserIdsOf(model.CalendarData.Rows).Should().Contain(W.Hana, "AlhutMorning is a type Geo chooses, so it pulls her onto Geo");
        DrawsChipOfType(model.CalendarData.Rows, W.Hana, W.HomePmAlhut).Should().BeTrue("and her HOME row shows once she is on the tab");
    }

    [Theory]
    [InlineData(W.OfflineAlhut)]
    [InlineData(W.SharedTactical)]
    public async Task L31_AnOutsiderWithOnlyAnOfflineOrSharedRow_IsNotOnGeo(int alwaysOnType)
    {
        // Eve (Desk2): her only other row is 40 days away.
        _world.AddAssignment(alwaysOnType, W.D.AddDays(1), W.Desk2, W.Eve);
        var model = Model(W.Molecule1, W.Alhut, W.TabGeo);

        await model.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);

        UserIdsOf(model.CalendarData.Rows).Should().NotContain(W.Eve);
    }

    // ---- page ↔ annotation anchor validator ------------------------------------------------------------------------

    /// <summary>Every Shifts calendar of the fixture and how many levels it has (All + its ACTIVE tabs), so a lost
    /// tab cannot make the comparison pass vacuously.</summary>
    public static TheoryData<int, int?, int> Calendars => new()
    {
        { W.Molecule1, W.Alhut, 3 },        // All, Geo, Tacti (Old is inactive)
        { W.Molecule1, W.Text, 2 },         // All, TextTab
        { W.Molecule6Tech, null, 2 },       // All, TechTab
        { W.Molecule2, W.Alhut, 1 },        // All
    };

    [Theory]
    [MemberData(nameof(Calendars))]
    public async Task TheValidatorAcceptsExactlyThePageRows_OnTheCalendarLevelAndEveryActiveTab(int moleculeId,
        int? jobTypeId, int levels)
    {
        var tabs = await ActiveTabLevelsAsync(moleculeId, jobTypeId);
        tabs.Should().HaveCount(levels);
        var everyShiftType = _world.Db.ShiftTypes.Select(st => st.Id).ToList();
        using var validatorDb = _world.ContextFor(W.Desk7);
        var validator = W.Validator(validatorDb);

        foreach (var tab in tabs)
        {
            var model = Model(moleculeId, jobTypeId, tab);
            await model.BuildShiftBasedCalendarAsync(moleculeId, jobTypeId);
            var pageRows = ShiftTypeIdsOf(model.CalendarData.Rows);

            var accepted = new List<int>();
            foreach (var shiftTypeId in everyShiftType)
            {
                var anchor = new CellAnchor(CalendarRef.Shifts(moleculeId, jobTypeId, tab),
                    AnnotationAnchorKind.ShiftSlot, W.D, shiftTypeId);
                if ((await validator.ValidateAsync(anchor)).Ok)
                    accepted.Add(shiftTypeId);
            }

            pageRows.Should().NotBeEmpty();
            accepted.Should().BeEquivalentTo(pageRows, "calendar ({0}, {1}) level {2}", moleculeId, jobTypeId,
                tab?.ToString(CultureInfo.InvariantCulture) ?? "All");
        }
    }

    [Theory]
    [MemberData(nameof(Calendars))]
    public async Task TheValidatorAcceptsExactlyThePageRoster_OnTheCalendarLevelAndEveryActiveTab(int moleculeId,
        int? jobTypeId, int levels)
    {
        // The page's cross-over rows come from the viewed week (D..D+6); the validator's from D-30..D+30 (R90: every
        // view that can show the cell). The fixture holds no assignment that one window has and the other has not,
        // so on D the two rosters must be identical; the wider window itself is pinned by CalendarAnchorValidatorTests.
        var tabs = await ActiveTabLevelsAsync(moleculeId, jobTypeId);
        tabs.Should().HaveCount(levels);
        using var validatorDb = _world.ContextFor(W.Desk7);
        var validator = W.Validator(validatorDb);

        foreach (var tab in tabs)
        {
            var model = Model(moleculeId, jobTypeId, tab);
            await model.BuildUserBasedCalendarAsync(moleculeId, jobTypeId);
            var pageRoster = UserIdsOf(model.CalendarData.Rows);

            var accepted = new List<int>();
            foreach (var userId in W.AllUserIds)
            {
                var anchor = new CellAnchor(CalendarRef.Shifts(moleculeId, jobTypeId, tab),
                    AnnotationAnchorKind.PersonDay, W.D, userId);
                if ((await validator.ValidateAsync(anchor)).Ok)
                    accepted.Add(userId);
            }

            pageRoster.Should().NotBeEmpty();
            accepted.Should().BeEquivalentTo(pageRoster, "calendar ({0}, {1}) level {2}", moleculeId, jobTypeId,
                tab?.ToString(CultureInfo.InvariantCulture) ?? "All");
        }
    }

    [Fact]
    public async Task ACategoryTab_ShowsItsCategorysTypesAndTheAlwaysOnRows_AndThePageAndTheValidatorAgree()
    {
        // A tab that ticks only a category (no explicit shift types): the rows are the category's types + the rows on every tab, on the page,
        // in the By Person shift-type list, and for the note validator, which reads the same map.
        _world.Db.ShiftCategories.Add(new ShiftCategory { Id = 9100, MoleculeId = W.Molecule1, Name = "Evenings", DisplayName = "Evenings" });
        await _world.Db.SaveChangesAsync();
        (await _world.Db.ShiftTypes.FindAsync(W.AlhutEvening))!.CategoryId = 9100;
        var tab = new ShiftTab { MoleculeId = W.Molecule1, JobTypeId = W.Alhut, NameEn = "Evenings tab", NameHe = "ערבים", SortOrder = 50 };
        _world.Db.ShiftTabs.Add(tab);
        await _world.Db.SaveChangesAsync();
        _world.Db.ShiftTabCategories.Add(new ShiftTabCategory { ShiftTabId = tab.Id, ShiftCategoryId = 9100 });
        await _world.Db.SaveChangesAsync();
        var expected = new[] { W.AlhutEvening, W.SharedTactical, W.HomeShared, W.OfflineAlhut, W.HomePmAlhut, W.AreaShared };

        var byShift = Model(W.Molecule1, W.Alhut, tab.Id);
        await byShift.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);
        ShiftTypeIdsOf(byShift.CalendarData.Rows).Should().BeEquivalentTo(expected);

        var byPerson = Model(W.Molecule1, W.Alhut, tab.Id);
        await byPerson.BuildUserBasedCalendarAsync(W.Molecule1, W.Alhut);
        byPerson.ShiftTypes.Select(st => st.Id).Should().BeEquivalentTo(expected);

        using var validatorDb = _world.ContextFor(W.Desk7);
        var validator = W.Validator(validatorDb);
        var accepted = new List<int>();
        foreach (var shiftTypeId in _world.Db.ShiftTypes.Select(st => st.Id).ToList())
        {
            var anchor = new CellAnchor(CalendarRef.Shifts(W.Molecule1, W.Alhut, tab.Id), AnnotationAnchorKind.ShiftSlot, W.D, shiftTypeId);
            if ((await validator.ValidateAsync(anchor)).Ok)
                accepted.Add(shiftTypeId);
        }
        accepted.Should().BeEquivalentTo(expected, "a note on a shift row the tab draws is accepted, and on one it does not draw is refused");

        var roster = new List<int>();
        foreach (var userId in W.AllUserIds)
        {
            var anchor = new CellAnchor(CalendarRef.Shifts(W.Molecule1, W.Alhut, tab.Id), AnnotationAnchorKind.PersonDay, W.D, userId);
            if ((await validator.ValidateAsync(anchor)).Ok)
                roster.Add(userId);
        }
        UserIdsOf(byPerson.CalendarData.Rows).Should().BeEquivalentTo(roster, "the By Person roster and the validator agree on a category tab too");
    }

    [Fact]
    public async Task ATabsOwnCategory_GroupsItsRows_WithoutChangingWhichRowsTheTabShows()
    {
        var tab = new ShiftTab { MoleculeId = W.Molecule1, JobTypeId = W.Alhut, NameEn = "Own cats", NameHe = "משלי", SortOrder = 60 };
        _world.Db.ShiftTabs.Add(tab);
        await _world.Db.SaveChangesAsync();
        var svc = new ShiftTabService(_world.Db);
        (await svc.SetShiftTypesForTabAsync(tab.Id, new[] { W.AlhutMorning, W.AlhutEvening })).Should().BeTrue();
        var withoutOwn = Model(W.Molecule1, W.Alhut, tab.Id);
        await withoutOwn.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);

        (await svc.SetOwnCategoriesAsync(tab.Id, new[] { new TabOwnCategoryInput(0, "Evenings", "#112233", new[] { W.AlhutEvening }) })).Should().BeTrue();
        var withOwn = Model(W.Molecule1, W.Alhut, tab.Id);
        await withOwn.BuildShiftBasedCalendarAsync(W.Molecule1, W.Alhut);

        ShiftTypeIdsOf(withOwn.CalendarData.Rows).Should().BeEquivalentTo(ShiftTypeIdsOf(withoutOwn.CalendarData.Rows),
            "an own category groups the rows, it never adds or removes one");
        var ownId = (await svc.GetOwnCategoriesForTabAsync(tab.Id)).Single().Id;
        var groups = withOwn.CalendarData.Groups;
        groups.Should().NotBeNull();
        groups!.Select(g => g.Id).Should().Equal($"tabgroup-{ownId}", "category-other");
        withOwn.CalendarData.Rows.Single(r => r.Id == $"shift-{W.AlhutEvening}").GroupId.Should().Be($"tabgroup-{ownId}");
        withOwn.CalendarData.Rows.Where(r => r.Id != $"shift-{W.AlhutEvening}").Should().OnlyContain(r => r.GroupId == "category-other");
        groups.Single(g => g.Id == $"tabgroup-{ownId}").Name.Should().Be("Evenings");
        withoutOwn.CalendarData.Groups.Should().BeNull("no own category and no shared category in use: the flat layout, as before");

        // The note validator reads the same tab map: it accepts exactly the same shift rows with and without the grouping.
        using var validatorDb = _world.ContextFor(W.Desk7);
        var validator = W.Validator(validatorDb);
        var accepted = new List<int>();
        foreach (var shiftTypeId in _world.Db.ShiftTypes.Select(st => st.Id).ToList())
            if ((await validator.ValidateAsync(new CellAnchor(CalendarRef.Shifts(W.Molecule1, W.Alhut, tab.Id), AnnotationAnchorKind.ShiftSlot, W.D, shiftTypeId))).Ok)
                accepted.Add(shiftTypeId);
        accepted.Should().BeEquivalentTo(ShiftTypeIdsOf(withOwn.CalendarData.Rows));
    }

    private async Task<List<int?>> ActiveTabLevelsAsync(int moleculeId, int? jobTypeId)
    {
        var levels = new List<int?> { null };
        levels.AddRange((await new ShiftTabService(_world.Db).GetTabsForMoleculeAsync(moleculeId, jobTypeId))
            .Select(t => (int?)t.Id));
        return levels;
    }

    // ---- helpers -------------------------------------------------------------------------------------------------

    private ShiftsModel Model(int moleculeId, int? jobTypeId, int? tab)
    {
        var localizer = new Mock<IStringLocalizer<SharedResources>>();
        localizer.Setup(l => l[It.IsAny<string>()]).Returns<string>(k => new LocalizedString(k, k));
        var names = new Mock<ICompanyLocalizationService>();
        names.Setup(n => n.ResolveShiftTypeNameAsync(It.IsAny<ShiftType>(), It.IsAny<int>(), It.IsAny<string>()))
            .ReturnsAsync((ShiftType st, int _, string _) => st.Key);
        var textEntries = new Mock<ICalendarTextEntryService>();
        textEntries.Setup(t => t.GetForUsersAndDateRangeWithTypeAsync(It.IsAny<IEnumerable<int>>(), It.IsAny<DateOnly>(), It.IsAny<DateOnly>()))
            .ReturnsAsync(new Dictionary<(int UserId, DateOnly Date), List<(int Id, string Text, CalendarTextEntryType EntryType, int CompanyId)>>());
        var categories = new Mock<IShiftCategoryService>();
        categories.Setup(c => c.GetCategoriesForMoleculeAsync(It.IsAny<int>(), It.IsAny<bool>()))
            .ReturnsAsync(new List<ShiftCategory>());

        var model = new ShiftsModel(
            db: _pageDb,
            calendarService: new ShiftCalendarService(_pageDb, NullLogger<ShiftCalendarService>.Instance,
                Mock.Of<ICompanyCacheService>(), names.Object, Mock.Of<IAnnotationFeature>(f => f.IsEnabledAsync() == Task.FromResult(false))),
            grantService: Mock.Of<IGrantService>(),
            localizer: localizer.Object,
            companyLocalizationService: names.Object,
            tenantResolver: new W.FixedTenant(W.Desk1),
            logger: NullLogger<ShiftsModel>.Instance,
            jobTypeService: Mock.Of<IJobTypeService>(),
            traineeService: Mock.Of<ITraineeService>(),
            choreTypeService: Mock.Of<IChoreTypeService>(),
            textEntryService: textEntries.Object,
            dayNoteService: Mock.Of<ICalendarDayNoteService>(),
            justiceService: Mock.Of<IJusticeService>(),
            distributionListService: Mock.Of<IDistributionListService>(),
            categoryService: categories.Object,
            tabService: new ShiftTabService(_pageDb),
            draftService: Mock.Of<IDraftModeService>(),
            featureFlags: Mock.Of<IFeatureFlagService>());
        model.PageContext = new PageContext { HttpContext = new DefaultHttpContext() };
        model.MoleculeId = moleculeId;
        model.JobTypeId = jobTypeId;
        model.Tab = tab;
        model.ViewMode = "week";
        model.StartDate = W.D;
        model.EndDate = W.D.AddDays(6);
        return model;
    }

    private static int[] ShiftTypeIdsOf(IEnumerable<ExcelCalendarRow> rows) => IdsOf(rows, "shift-");

    private static int[] UserIdsOf(IEnumerable<ExcelCalendarRow> rows) => IdsOf(rows, "user-");

    private static int[] IdsOf(IEnumerable<ExcelCalendarRow> rows, string prefix) => rows
        .Select(r => r.Id)
        .Where(id => id.StartsWith(prefix, StringComparison.Ordinal))
        .Select(id => int.Parse(id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture))
        .Distinct()
        .ToArray();
}
